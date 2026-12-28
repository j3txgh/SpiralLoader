// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System.Reflection;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class ClientTextureArchiveTests
{
    const string Texture = "Original/Tiles.dds";
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    static uint Crc(byte[] bytes, bool native = false)
    {
        uint crc = native ? 0u : uint.MaxValue;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 1) == 1 ? 0xedb88320u ^ (crc >> 1) : crc >> 1;
        }
        return native ? crc : ~crc;
    }
    static byte[] Dds(byte color = 11, uint width = 2, uint height = 2)
    {
        byte[] result = new byte[128 + checked((int)(width * height * 4))];
        "DDS "u8.CopyTo(result);
        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), value);
        Write(4, 124); Write(8, 0x100f); Write(12, height); Write(16, width); Write(20, width * 4);
        Write(76, 32); Write(80, 0x41); Write(88, 32); Write(92, 0xff0000);
        Write(96, 0xff00); Write(100, 0xff); Write(104, 0xff000000); Write(108, 0x1000);
        Array.Fill(result, color, 128, result.Length - 128);
        return result;
    }
    static (byte[] Wad, int TextureOffset, int TextureCrcOffset) Wad(uint version = 1, string defect = "")
    {
        byte[] texture = Dds(), other = "unrelated owned fixture"u8.ToArray();
        byte[] name = Encoding.UTF8.GetBytes(Texture + "\0");
        byte[] otherName = Encoding.UTF8.GetBytes((defect == "duplicate" ? Texture.ToUpperInvariant() : "Note.txt") + "\0");
        int start = 13 + (version == 2 ? 1 : 0) + 42 + name.Length + otherName.Length;
        using var file = new MemoryStream(); using var writer = new BinaryWriter(file);
        writer.Write("KIWAD"u8); writer.Write(version); writer.Write(2u); if (version == 2) writer.Write((byte)7);
        var crcPos = checked((int)file.Position + 13);
        void Record(byte[] bytes, byte[] n, int offset, bool packed, bool badCrc)
        {
            writer.Write((uint)offset); writer.Write((uint)bytes.Length); writer.Write((uint)bytes.Length);
            writer.Write(packed); writer.Write(badCrc ? Crc(bytes) ^ 1u : Crc(bytes));
            writer.Write(n.Length); writer.Write(n);
        }
        Record(texture, name, start, defect == "compressed", defect == "crc");
        Record(other, otherName, defect == "alias" ? start : start + texture.Length, false, false);
        writer.Write(texture); writer.Write(other);
        return (file.ToArray(), start, crcPos);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    public void MaterializesOnlyTexturePixelsAndCrcInNewLocalArchive(uint version)
    {
        var (baseWad, offset, crcOffset) = Wad(version);
        byte[] original = baseWad.ToArray(), replacement = Dds(77);
        replacement[32] = 1; // reserved header byte: retained from original instead
        using var source = new MemoryStream(baseWad, writable: false); using var output = new MemoryStream();
        var receipt = ClientTextureArchive.Build(source, output, Hash(baseWad), [new(Texture, replacement, Hash(replacement))]);
        byte[] expectedTexture = Dds(77);
        byte[] expected = baseWad.ToArray();
        expectedTexture.AsSpan(128).CopyTo(expected.AsSpan(offset + 128));
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(crcOffset), Crc(expectedTexture));
        Assert.Equal(expected, output.ToArray());
        Assert.Equal(original, baseWad);
        Assert.Equal(Hash(baseWad), receipt.BaseSha256);
        Assert.Equal(Hash(expected), receipt.OutputSha256);
        Assert.Equal((long)baseWad.Length, receipt.Bytes);
        var change = Assert.Single(receipt.Changes);
        Assert.Equal(Hash(expectedTexture), change.PatchedSha256);
        Assert.Equal(Hash(Dds()), change.OriginalSha256);
    }

    [Fact]
    public void CompressedNativeTextureIsRepointedToNewZlibMemberAndBaseBytesStayIntact()
    {
        byte[] decoded = Dds(), replacement = Dds(88);
        using var compressed = new MemoryStream();
        using (var z = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true)) z.Write(decoded);
        byte[] packed = compressed.ToArray();
        byte[] name = Encoding.UTF8.GetBytes(Texture + "\0");
        using var baseStream = new MemoryStream(); using var writer = new BinaryWriter(baseStream);
        writer.Write("KIWAD"u8); writer.Write(2u); writer.Write(1u); writer.Write((byte)0);
        int pos = (int)baseStream.Position, offset = pos + 21 + name.Length;
        writer.Write((uint)offset); writer.Write((uint)decoded.Length); writer.Write((uint)packed.Length);
        writer.Write(true); writer.Write(Crc(packed, native: true)); writer.Write(name.Length); writer.Write(name); writer.Write(packed);
        byte[] baseWad = baseStream.ToArray();
        using var source = new MemoryStream(baseWad, writable: false); using var output = new MemoryStream();
        var receipt = ClientTextureArchive.Build(source, output, Hash(baseWad), [new(Texture, replacement, Hash(replacement))]);
        byte[] result = output.ToArray();
        Assert.Equal(baseWad.Length, (int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(pos)));
        Assert.Equal(decoded.Length, (int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(pos + 4)));
        int newPackedSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(pos + 8));
        Assert.Equal(1, result[pos + 12]);
        byte[] newPacked = result.AsSpan(baseWad.Length, newPackedSize).ToArray();
        Assert.Equal(Crc(newPacked, native: true), BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(pos + 13)));
        Assert.Equal(baseWad.AsSpan(pos + 17).ToArray(), result.AsSpan(pos + 17, baseWad.Length - pos - 17).ToArray());
        using var input = new MemoryStream(newPacked); using var inflater = new ZLibStream(input, CompressionMode.Decompress);
        using var expanded = new MemoryStream(); inflater.CopyTo(expanded);
        Assert.Equal(replacement, expanded.ToArray());
        Assert.Equal(Hash(replacement), Assert.Single(receipt.Changes).PatchedSha256);
        using var tooSmall = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => ClientTextureArchive.Build(source, tooSmall, Hash(baseWad),
            [new(Texture, replacement, Hash(replacement))], baseWad.Length));
        Assert.Empty(tooSmall.ToArray());
    }

    [Theory]
    [InlineData("compressed")]
    [InlineData("alias")]
    [InlineData("crc")]
    [InlineData("duplicate")]
    [InlineData("stale")]
    [InlineData("hash")]
    [InlineData("shape")]
    [InlineData("size")]
    [InlineData("wrong-case")]
    [InlineData("new-entry")]
    [InlineData("nontexture")]
    public void RejectsUnsafeOrUnmatchedInputBeforeWriting(string defect)
    {
        var (baseWad, _, _) = Wad(defect: defect);
        byte[] replacement = defect == "shape" ? Dds(4, 4, 1) : defect == "size" ? Dds(4, 1, 1) : Dds(4);
        string name = defect switch { "wrong-case" => Texture.ToUpperInvariant(), "new-entry" => "new.dds", "nontexture" => "Note.txt", _ => Texture };
        using var source = new MemoryStream(baseWad, writable: false); using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => ClientTextureArchive.Build(source, output, defect == "stale" ? new string('0', 64) : Hash(baseWad),
            [new(name, replacement, defect == "hash" ? new string('0', 64) : Hash(replacement))]));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task MaterializesReviewedStagedTextureWithoutTouchingBaseOrInstalling()
    {
        using var temp = new TempDirectory();
        string workspace = Path.Combine(temp.Path, "workspace"), archive = Path.Combine(temp.Path, "Base.wad");
        var (baseWad, offset, crcOffset) = Wad(); File.WriteAllBytes(archive, baseWad);
        string tool = typeof(ClientTextureArchiveTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args)
        {
            var r = await ProcessRunner.RunAsync(ProcessRunner.DotNet, temp.Path, [tool, workspace, ..args]);
            Assert.True(r.ExitCode == 0, r.Output); return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args)
        {
            var r = await ProcessRunner.RunAsync(ProcessRunner.DotNet, temp.Path, [tool, workspace, ..args]);
            Assert.NotEqual(0, r.ExitCode);
        }
        using var init = await Run("init");
        using var pack = await Run("create-resource", "client-test", "GameData/Base.wad");
        string folder = pack.RootElement.GetProperty("folder").GetString()!, assets = pack.RootElement.GetProperty("assetsFolder").GetString()!;
        byte[] replacement = Dds(99); string texturePath = Path.Combine(assets, Texture);
        Directory.CreateDirectory(Path.GetDirectoryName(texturePath)!); File.WriteAllBytes(texturePath, replacement);
        using var profile = await Run("create", "demo"); using var add = await Run("add", "demo", folder);
        using var enable = await Run("enable", "demo", "client-test"); using var stage = await Run("stage", "demo");
        string revision = stage.RootElement.GetProperty("revision").GetString()!;
        await Reject("build-client-textures", "demo", "GameData/Base.wad", archive, Hash(baseWad), revision);
        using var pin = await Run("record-wad-reference", "demo", "GameData/Base.wad", archive, revision);
        await Reject("build-client-textures", "demo", "GameData/Base.wad", archive, new string('0', 64), revision);
        using var built = await Run("build-client-textures", "demo", "GameData/Base.wad", archive, Hash(baseWad), revision);
        string dest = built.RootElement.GetProperty("archivePath").GetString()!;
        Assert.StartsWith(workspace + Path.DirectorySeparatorChar, dest);
        var expected = baseWad.ToArray();
        replacement.AsSpan(128).CopyTo(expected.AsSpan(offset + 128));
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(crcOffset), Crc(replacement));
        Assert.Equal(expected, File.ReadAllBytes(dest));
        Assert.Equal(baseWad, File.ReadAllBytes(archive));
        Assert.Equal(Hash(expected), built.RootElement.GetProperty("OutputSha256").GetString());
        await Reject("build-client-textures", "demo", "GameData/Base.wad", archive, Hash(baseWad), revision);
        Assert.Equal(expected, File.ReadAllBytes(dest));
    }
}
