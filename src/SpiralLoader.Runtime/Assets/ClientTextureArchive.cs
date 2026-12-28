// SPDX-License-Identifier: AGPL-3.0-only
// Offline, data-only local client texture and PCM sound materialization. KIWAD directory layout
// is described by BSD-3-Clause Imcodec at 58022ba25c36a9be6132c6f044b6dc9ba7220f0f.
// Never modifies the base archive, loads a game process, or distributes game data.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text;

namespace SpiralLoader.Runtime.Assets;

internal record ClientTextureReplacement(string Entry, byte[] Dds, string Sha256);
internal record ClientResourceReplacement(string Entry, byte[] Data, string Sha256, string? ExpectedOriginalSha256 = null);
internal record ClientTextureChange(string Entry, long Offset, long Bytes, string OriginalSha256, string PatchedSha256);
internal record ClientTextureReceipt(string BaseSha256, string OutputSha256, long Bytes, IReadOnlyList<ClientTextureChange> Changes);
internal sealed record ClientTextureLayout(uint Width, uint Height, uint Mips, uint Pitch, uint Flags, uint FourCc, uint Bits,
    uint Red, uint Green, uint Blue, uint Alpha)
{
    public string Format => (Flags & 4) == 0 ? (Red == 0xff ? "rgba8" : "bgra8") : FourCc switch
    {
        0x31545844 => "bc1", 0x33545844 => "bc2", 0x35545844 => "bc3", _ => throw new InvalidDataException("Unknown texture format.")
    };
}
internal sealed record ClientTextureTarget(string Entry, string BaseSha256, string TextureSha256, int DecodedBytes,
    bool Compressed, ClientTextureLayout Layout);

internal static class ClientTextureArchive
{
    const int HeaderLimit = 64 * 1024 * 1024;
    const long ArchiveLimit = 512L * 1024 * 1024;
    const int TextureLimit = 16 * 1024 * 1024;
    const int TotalTextureLimit = 64 * 1024 * 1024;
    const int DdsHeaderSize = 128;
    static readonly UTF8Encoding Utf8 = new(false, true);
    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint value = (uint)i;
        for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xedb88320u ^ (value >> 1) : value >> 1;
        return value;
    }).ToArray();

    sealed record DirectoryEntry(string Name, long Position, long Offset, int Stored, int Size, bool Compressed, uint Crc);
    sealed record Patch(long Offset, byte[] Bytes);
    static void Need(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
    static string Sha(Stream stream)
    {
        stream.Position = 0;
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static bool ValidSha(string hash) => hash.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static uint Crc(ReadOnlySpan<byte> data, bool native = false)
    {
        uint v = native ? 0u : uint.MaxValue;
        foreach (byte b in data) v = CrcTable[(v ^ b) & 255] ^ (v >> 8);
        return native ? v : ~v;
    }
    static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    // Require one ordinary two-dimensional legacy DDS, with a complete known
    // mip chain. The original 128-byte header stays intact in the output.
    static ClientTextureLayout Shape(byte[] bytes)
    {
        Need(bytes.Length is >= DdsHeaderSize and <= TextureLimit && bytes.AsSpan(0, 4).SequenceEqual("DDS "u8)
            && U32(bytes, 4) == 124 && U32(bytes, 76) == 32, "Expected a bounded legacy DDS.");
        uint width = U32(bytes, 16), height = U32(bytes, 12), mips = Math.Max(1, U32(bytes, 28));
        uint pitch = U32(bytes, 20), flags = U32(bytes, 80), four = U32(bytes, 84), bits = U32(bytes, 88);
        Need(width is > 0 and <= 4096 && height is > 0 and <= 4096 && mips <= 13
            && U32(bytes, 24) <= 1 && U32(bytes, 112) == 0, "Unsupported DDS dimensions, volume or cubemap.");
        uint red = U32(bytes, 92), green = U32(bytes, 96), blue = U32(bytes, 100), alpha = U32(bytes, 104);
        int blockBytes = (flags & 4) != 0 ? four switch { 0x31545844 => 8, 0x33545844 or 0x35545844 => 16, _ => -1 } : 0;
        Need(blockBytes >= 0, "Only legacy BC1/BC2/BC3 and 32-bit color textures are supported.");
        if (blockBytes == 0)
        {
            Need((flags & 0x40) != 0 && four == 0 && bits == 32 && pitch == width * 4
                && ((red == 0xff0000 && green == 0xff00 && blue == 0xff) || (red == 0xff && green == 0xff00 && blue == 0xff0000))
                && (alpha == 0 || alpha == 0xff000000), "Unsupported 32-bit DDS layout.");
        }
        long size = DdsHeaderSize;
        uint w = width, h = height;
        for (uint level = 0; level < mips; level++)
        {
            size += blockBytes == 0 ? (long)w * h * 4 : (long)((w + 3) / 4) * ((h + 3) / 4) * blockBytes;
            if (level + 1 < mips) Need(w > 1 || h > 1, "DDS has too many mip levels.");
            w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
        }
        Need(size == bytes.Length, "DDS mip chain is incomplete or has trailing data.");
        return new(width, height, mips, pitch, flags, four, bits, red, green, blue, alpha);
    }

    static List<DirectoryEntry> Directory(Stream source)
    {
        source.Position = 0;
        using var reader = new BinaryReader(source, Utf8, leaveOpen: true);
        Need(reader.ReadBytes(5).AsSpan().SequenceEqual("KIWAD"u8), "Not a KIWAD.");
        uint version = reader.ReadUInt32(), count = reader.ReadUInt32();
        Need(version is 1 or 2 && count <= 1_000_000, "Unsupported directory version or entry count.");
        if (version == 2) reader.ReadByte();
        var entries = new List<DirectoryEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long firstData = source.Length;
        for (int i = 0; i < count; i++)
        {
            long pos = source.Position;
            Need(pos + 21 <= Math.Min(source.Length, HeaderLimit), "Directory exceeds bounds.");
            uint offset = reader.ReadUInt32(), size = reader.ReadUInt32(), packed = reader.ReadUInt32();
            byte compressed = reader.ReadByte();
            uint crc = reader.ReadUInt32(); int len = reader.ReadInt32();
            Need(compressed <= 1 && len is > 0 and <= 4096 && source.Position + len <= Math.Min(source.Length, HeaderLimit),
                "Invalid directory metadata.");
            byte[] raw = reader.ReadBytes(len);
            Need(raw.Length == len && raw[^1] == 0, "Invalid directory name terminator.");
            string name = Utf8.GetString(raw.AsSpan(0, raw.Length - 1)).Replace('\\', '/');
            Need(name.Length > 0 && !name.Any(char.IsControl) && names.Add(name), "Ambiguous or invalid directory name.");
            long stored = compressed == 1 ? packed : size;
            Need(offset <= source.Length && stored <= source.Length - offset && size <= int.MaxValue && stored <= int.MaxValue,
                "Archive entry outside bounded file.");
            if (stored != 0) firstData = Math.Min(firstData, offset);
            entries.Add(new(name, pos, offset, (int)stored, (int)size, compressed == 1, crc));
        }
        Need(source.Position <= firstData, "Directory overlaps payload.");
        return entries;
    }

    static byte[] ReadAt(Stream source, long offset, int length)
    {
        var bytes = new byte[length]; source.Position = offset; source.ReadExactly(bytes); return bytes;
    }
    static void CompareUnchanged(Stream source, Stream output, long offset, long length)
    {
        byte[] a = new byte[65536], b = new byte[65536];
        source.Position = output.Position = offset;
        while (length > 0)
        {
            int n = (int)Math.Min(length, a.Length);
            source.ReadExactly(a.AsSpan(0, n)); output.ReadExactly(b.AsSpan(0, n));
            Need(a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n)), "Unexpected modified archive bytes.");
            length -= n;
        }
    }

    static byte[] Inflate(byte[] stored, int size)
    {
        Need(size is > 0 and <= TextureLimit, "Decoded resource exceeds bounds.");
        using var input = new MemoryStream(stored, writable: false);
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        byte[] decoded = new byte[size]; z.ReadExactly(decoded);
        Need(z.ReadByte() == -1, "Compressed texture expands beyond its declared size.");
        return decoded;
    }
    static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data);
        return output.ToArray();
    }

    // Verify only the selected original resource's directory entry and CRC. No slots
    // are extracted to disk or returned to callers. The target name is exact.
    static (byte[] Original, bool NativeCrc) ReadTarget(Stream source, List<DirectoryEntry> entries, DirectoryEntry entry)
    {
        Need(entry.Size is > 0 and <= TextureLimit && entry.Stored is > 0 and <= TextureLimit + 65536,
            "Target must be a bounded resource entry.");
        Need(entry.Compressed || entry.Size == entry.Stored, "Uncompressed entry size mismatch.");
        Need(!entries.Any(other => !ReferenceEquals(other, entry) && other.Stored > 0 &&
            other.Offset < entry.Offset + entry.Stored && entry.Offset < other.Offset + other.Stored),
            "Target aliases or overlaps another archive entry.");
        byte[] stored = ReadAt(source, entry.Offset, entry.Stored);
        // Standard CRC32 (synthetic archives) and raw register CRC32 (client).
        bool standard = Crc(stored) == entry.Crc, native = Crc(stored, native: true) == entry.Crc;
        Need(standard != native, "Stored resource CRC mode is invalid or ambiguous.");
        return (entry.Compressed ? Inflate(stored, entry.Size) : stored, native);
    }

    internal static ClientTextureTarget Inspect(Stream source, string expectedBaseSha, string name)
    {
        Need(source.CanRead && source.CanSeek && source.Length is > 0 and <= ArchiveLimit &&
            ValidSha(expectedBaseSha) && Sha(source) == expectedBaseSha, "Base archive identity or size mismatch.");
        name = name.Replace('\\', '/');
        Need(name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && Manifest.PathRules.IsSafeRelativePath(name),
            "Choose an exact existing DDS entry.");
        var entries = Directory(source);
        var entry = entries.SingleOrDefault(e => e.Name == name);
        Need(entry != null, "Texture must already exist with the exact same archive name.");
        var (original, _) = ReadTarget(source, entries, entry!);
        var layout = Shape(original);
        Need(Sha(source) == expectedBaseSha, "Base archive changed during inspection.");
        return new(name, expectedBaseSha, Sha(original), original.Length, entry!.Compressed, layout);
    }

    internal static ClientSoundTarget InspectSound(Stream source, string expectedBaseSha, string name)
    {
        Need(source.CanRead && source.CanSeek && source.Length is > 0 and <= ArchiveLimit &&
            ValidSha(expectedBaseSha) && Sha(source) == expectedBaseSha, "Base archive identity or size mismatch.");
        name = name.Replace('\\', '/');
        Need(name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && Manifest.PathRules.IsSafeRelativePath(name),
            "Choose an exact existing WAV entry.");
        var entries = Directory(source);
        var entry = entries.SingleOrDefault(e => e.Name == name);
        Need(entry != null, "Sound must already exist with the exact same archive name.");
        var (original, _) = ReadTarget(source, entries, entry!);
        var layout = ClientPcmWave.Parse(original);
        Need(Sha(source) == expectedBaseSha, "Base archive changed during inspection.");
        return new(name, expectedBaseSha, Sha(original), entry!.Compressed, layout);
    }

    internal static ClientLocaleTarget InspectLocale(Stream source, string expectedBaseSha, string name, string filter, int offset)
    {
        Need(source.CanRead && source.CanSeek && source.Length is > 0 and <= ArchiveLimit &&
            ValidSha(expectedBaseSha) && Sha(source) == expectedBaseSha, "Base archive identity or size mismatch.");
        name = name.Replace('\\', '/');
        Need(ClientLocaleFile.IsLocalePath(name), "Choose an exact existing English locale entry.");
        var entries = Directory(source);var entry=entries.SingleOrDefault(e=>e.Name==name);
        Need(entry!=null,"Locale entry must already exist with exact archive name.");
        var (original,_)=ReadTarget(source,entries,entry!);
        var page=ClientLocaleFile.Parse(original,name).Describe(filter,offset);
        Need(Sha(source)==expectedBaseSha,"Base archive changed during inspection.");
        return new(name,expectedBaseSha,Sha(original),entry!.Compressed,page.Name,page.BigEndian,page.Total,page.Matched,page.Ids,page.Next);
    }

    internal static ClientPoiTarget InspectPoi(Stream source,string expectedBaseSha,string name,int offset)
    {
        Need(source.CanRead&&source.CanSeek&&source.Length is >0 and <=ArchiveLimit&&ValidSha(expectedBaseSha)&&Sha(source)==expectedBaseSha,"Base archive identity or size mismatch.");
        name=name.Replace('\\','/');
        Need(name.EndsWith(".poi",StringComparison.Ordinal)&&Manifest.PathRules.IsSafeRelativePath(name),"Choose an exact existing POI entry.");
        var entries=Directory(source);var entry=entries.SingleOrDefault(e=>e.Name==name);
        Need(entry!=null,"POI entry must already exist with exact archive name.");
        var (raw,_)=ReadTarget(source,entries,entry!);
        var page=ClientPoiFile.Parse(raw).Describe(offset);
        Need(Sha(source)==expectedBaseSha,"Base archive changed during inspection.");
        return new(name,expectedBaseSha,Sha(raw),entry!.Compressed,page.Zones,page.Goals,page.Markers,page.Next);
    }

    internal static void VerifyLayout(byte[] authored, ClientTextureTarget target)
    {
        Need(authored.Length == target.DecodedBytes && Shape(authored) == target.Layout,
            "Authored texture does not match the reviewed target layout.");
    }

    // Streams must refer to distinct files: source is opened read-only by the
    // caller, output is a newly created empty local artifact. Validation
    // precedes writing. Uncompressed resources keep their existing offsets;
    // compressed replacements append a zlib member and update only that entry's
    // metadata, retaining the original member and every other byte locally.
    internal static ClientTextureReceipt Build(Stream source, Stream output, string expectedBaseSha,
        IReadOnlyList<ClientTextureReplacement> replacements, long maxOutputBytes = ArchiveLimit)
        => BuildResources(source, output, expectedBaseSha, replacements.Select(x => new ClientResourceReplacement(x.Entry, x.Dds, x.Sha256)).ToArray(), false, maxOutputBytes);

    internal static ClientTextureReceipt BuildResources(Stream source, Stream output, string expectedBaseSha,
        IReadOnlyList<ClientResourceReplacement> replacements, bool allowExtendedResources, long maxOutputBytes = ArchiveLimit)
    {
        Need(!ReferenceEquals(source, output) && source.CanRead && source.CanSeek && output.CanRead
            && output.CanWrite && output.CanSeek && output.Length == 0, "Expected distinct source and new output streams.");
        var prepared=PrepareResources(source,expectedBaseSha,replacements,allowExtendedResources,maxOutputBytes);
        long outputLength=prepared.OutputLength;
        var patches=prepared.Patches;
        var changes=prepared.Changes;
        source.Position = output.Position = 0; source.CopyTo(output);
        foreach (var patch in patches) { output.Position = patch.Offset; output.Write(patch.Bytes); }
        output.Flush();
        Need(output.Length == outputLength, "Patched archive length mismatch.");
        long cursor = 0;
        foreach (var patch in patches.OrderBy(p => p.Offset))
        {
            Need(patch.Offset >= cursor && patch.Bytes.LongLength <= outputLength - patch.Offset, "Patches overlap or exceed bounds.");
            if (cursor < source.Length) CompareUnchanged(source, output, cursor, Math.Min(patch.Offset, source.Length) - cursor);
            else Need(patch.Offset == cursor, "Appended patches contain a gap.");
            Need(ReadAt(output, patch.Offset, patch.Bytes.Length).AsSpan().SequenceEqual(patch.Bytes), "Patch verification failed.");
            cursor = patch.Offset + patch.Bytes.LongLength;
        }
        if (cursor < source.Length) CompareUnchanged(source, output, cursor, source.Length - cursor);
        else Need(cursor == outputLength, "Unexpected appended data.");
        Need(Sha(source) == expectedBaseSha, "Base archive changed during materialization.");
        return new(expectedBaseSha,Sha(output),output.Length,changes);
    }

    sealed record PreparedResources(long OutputLength,IReadOnlyList<Patch> Patches,IReadOnlyList<ClientTextureChange> Changes);

    static PreparedResources PrepareResources(Stream source,string expectedBaseSha,IReadOnlyList<ClientResourceReplacement> replacements,
        bool allowExtendedResources,long maxOutputBytes)
    {
        Need(source.CanRead&&source.CanSeek,"Expected readable seekable original source.");
        Need(source.Length is > 0 and <= ArchiveLimit && ValidSha(expectedBaseSha) && Sha(source) == expectedBaseSha,
            "Base archive identity or size mismatch.");
        Need(replacements.Count is > 0 and <= 128 && replacements.Sum(r => (long)r.Data.Length) <= TotalTextureLimit,
            "Resource replacement count or size exceeds bounds.");
        // Validate every staged contribution before grouping one-record shards.
        // Legacy whole-file JSON patches and shards cannot mix for the same target.
        var contributions=new List<ClientResourceReplacement>();
        var shards=new Dictionary<string,List<(string Path,byte[] Patch,string? Pin)>>(StringComparer.Ordinal);
        foreach(var replacement in replacements)
        {
            Need(ValidSha(replacement.Sha256)&&Sha(replacement.Data)==replacement.Sha256,"Replacement hash mismatch.");
            Need(replacement.ExpectedOriginalSha256==null||ValidSha(replacement.ExpectedOriginalSha256),"Invalid expected original entry SHA.");
            var name=replacement.Entry.Replace('\\','/');
            string? target=allowExtendedResources?(ClientLocaleFile.ShardTarget(name)??ClientPoiFile.ShardTarget(name)):null;
            if(target==null)contributions.Add(replacement);
            else
            {
                if(!shards.TryGetValue(target,out var list))shards.Add(target,list=[]);
                list.Add((name,replacement.Data,replacement.ExpectedOriginalSha256));
            }
        }
        foreach(var (target,list) in shards)
        {
            string? Actual(string path)=>ClientLocaleFile.TargetForPatch(path)??ClientPoiFile.TargetForPatch(path);
            Need(!contributions.Any(r=>Actual(r.Entry.Replace('\\','/'))?.Equals(target,StringComparison.OrdinalIgnoreCase)==true),
                "Do not mix aggregate client patches and individual record shards for the same entry.");
            var pins=list.Select(r=>r.Pin).Where(p=>p!=null).Distinct(StringComparer.Ordinal).ToArray();
            Need(pins.Length<=1,"Client record mods require different original entry hashes.");
            var records=list.Select(r=>(r.Path,r.Patch));
            byte[] patch=target.EndsWith(".poi",StringComparison.Ordinal)?ClientPoiFile.MergeShards(records,target):ClientLocaleFile.MergeShards(records,target);
            contributions.Add(new(target+".patch.json",patch,Sha(patch),pins.SingleOrDefault()));
        }
        var entries = Directory(source);
        var byName = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<ClientTextureChange>(); var patches = new List<Patch>();
        long outputLength = source.Length;
        foreach (var replacement in contributions)
        {
            string name = replacement.Entry.Replace('\\', '/');
            bool wave = allowExtendedResources && name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
            bool locale=allowExtendedResources&&name.EndsWith(".lang.patch.json",StringComparison.Ordinal);
            string? poiTarget=allowExtendedResources?ClientPoiFile.TargetForPatch(name):null;
            bool poi=poiTarget!=null;
            if(poi)name=poiTarget!;
            if(locale)name=name[..^".patch.json".Length];
            Need(!locale||ClientLocaleFile.IsLocalePath(name),"Locale patches must target an existing Locale/English/*.lang entry.");
            Need((name.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) || wave || locale || poi) && seen.Add(name)
                && Manifest.PathRules.IsSafeRelativePath(name), "Only unique, safe DDS or explicitly enabled PCM WAV, English locale and POI marker patches can be replaced.");
            Need(ValidSha(replacement.Sha256) && Sha(replacement.Data) == replacement.Sha256, "Replacement hash mismatch.");
            Need(byName.TryGetValue(name, out var entry), "Resource must already exist with the exact same archive name.");
            var (original, native) = ReadTarget(source, entries, entry!);
            string prior = Sha(original);
            Need(replacement.ExpectedOriginalSha256==null||prior==replacement.ExpectedOriginalSha256, "Original entry hash differs from the reviewed mod target: "+name);
            int payloadOffset, payloadLength;
            if (wave)
            {
                var target = ClientPcmWave.Parse(original); var author = ClientPcmWave.Parse(replacement.Data);
                Need(target.Channels == author.Channels && target.SampleRate == author.SampleRate && target.Frames == author.Frames,
                    "PCM target channels, sample rate and frame count must match exactly.");
                payloadOffset = target.DataOffset; payloadLength = target.DataBytes;
                replacement.Data.AsSpan(author.DataOffset, author.DataBytes).CopyTo(original.AsSpan(payloadOffset, payloadLength));
            }
            else if(poi)
            {
                original=ClientPoiFile.Parse(original).Apply(replacement.Data);
                payloadOffset=0;payloadLength=original.Length;
            }
            else if(locale)
            {
                original=ClientLocaleFile.Parse(original,name).Apply(replacement.Data);
                payloadOffset=0;payloadLength=original.Length;
            }
            else
            {
                Need(original.Length == replacement.Data.Length && Shape(original) == Shape(replacement.Data), "Base texture layout mismatch.");
                payloadOffset = DdsHeaderSize; payloadLength = original.Length - DdsHeaderSize;
                replacement.Data.AsSpan(payloadOffset, payloadLength).CopyTo(original.AsSpan(payloadOffset, payloadLength));
            }
            if (entry!.Compressed || original.Length!=entry.Size)
            {
                byte[] packed = entry.Compressed?Deflate(original):original;
                if(entry.Compressed)Need(Inflate(packed, original.Length).AsSpan().SequenceEqual(original), "Compressed replacement readback failed.");
                long dest = outputLength; outputLength = checked(outputLength + packed.LongLength);
                Need(outputLength <= ArchiveLimit && outputLength <= maxOutputBytes, "Materialized archive exceeds storage limit.");
                byte[] metadata = new byte[17];
                BinaryPrimitives.WriteUInt32LittleEndian(metadata, checked((uint)dest));
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(4), (uint)original.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(8), (uint)packed.Length);
                metadata[12] = entry.Compressed?(byte)1:(byte)0;
                BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(13), Crc(packed, native));
                patches.Add(new(entry.Position, metadata));
                patches.Add(new(dest, packed));
                changes.Add(new(name, dest, original.Length, prior, Sha(original)));
            }
            else
            {
                byte[] crc = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(crc, Crc(original, native));
                patches.Add(new(entry.Position + 13, crc));
                patches.Add(new(entry.Offset + payloadOffset, original.AsSpan(payloadOffset, payloadLength).ToArray()));
                changes.Add(new(name, entry.Offset, original.Length, prior, Sha(original)));
            }
        }
        Need(outputLength <= maxOutputBytes, "Materialized archive exceeds storage limit.");
        var ordered=patches.OrderBy(p=>p.Offset).ToArray();
        long cursor=0;
        foreach(var patch in ordered)
        {
            Need(patch.Offset>=cursor&&patch.Offset<=outputLength&&patch.Bytes.LongLength<=outputLength-patch.Offset,"Patches overlap or exceed bounds.");
            Need(cursor<source.Length?patch.Offset<=source.Length:patch.Offset==cursor,"Appended patches contain a gap.");
            cursor=patch.Offset+patch.Bytes.LongLength;
        }
        Need(cursor<source.Length?outputLength==source.Length:cursor==outputLength,"Unexpected appended data.");
        return new(outputLength,ordered,changes.AsReadOnly());
    }

    // Preflight walks the exact same admitted patch plan and hashes the
    // projected complete output without ever writing an archive copy.
    internal static ClientTextureReceipt PreflightResources(Stream source,string expectedBaseSha,IReadOnlyList<ClientResourceReplacement> replacements,
        bool allowExtendedResources,long maxOutputBytes=ArchiveLimit)
    {
        var prepared=PrepareResources(source,expectedBaseSha,replacements,allowExtendedResources,maxOutputBytes);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[65536];long cursor=0;
        void HashRange(long start,long end)
        {
            Need(start<=end&&end<=source.Length,"Invalid projected original byte range.");
            source.Position=start;
            long left=end-start;
            while(left>0)
            {
                int size=source.Read(buffer,0,(int)Math.Min(buffer.Length,left));
                Need(size>0,"Base archive changed during preflight.");
                hash.AppendData(buffer.AsSpan(0,size));left-=size;
            }
        }
        foreach(var patch in prepared.Patches)
        {
            if(cursor<source.Length)HashRange(cursor,Math.Min(patch.Offset,source.Length));
            hash.AppendData(patch.Bytes);cursor=patch.Offset+patch.Bytes.LongLength;
        }
        if(cursor<source.Length)HashRange(cursor,source.Length);
        string outputSha=Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        Need(Sha(source)==expectedBaseSha,"Base archive changed during preflight.");
        return new(expectedBaseSha,outputSha,prepared.OutputLength,prepared.Changes);
    }
}
