// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static int BuildClientTextures(string workspace, string profile, string target, string archive,
        string baseSha, string? expectedRevision, bool allowExtendedResources = false)
    {
        Require(PathRules.IsSafeRelativePath(target) && target.EndsWith(".wad", StringComparison.OrdinalIgnoreCase),
            "Select a staged WAD target.");
        target = PathRules.Normalize(target);
        Require(Path.IsPathFullyQualified(archive) &&
            Path.GetFileName(archive).Equals(Path.GetFileName(target), StringComparison.OrdinalIgnoreCase),
            "Select an explicit local BYOD archive matching the target filename.");
        string root = SafeDir(Path.Combine(workspace, "staged", profile));
        var pointer = ReadPointer(root);
        Require(pointer != null, "Stage the profile first.");
        string revision = pointer!.Current;
        Require(expectedRevision == null || revision == expectedRevision, "Stage changed; review dependencies again.");
        var plan = BuildAssetPreview(root, revision, profile);
        Require(plan.valid, "Resolve staged conflicts first.");
        string stage = SafeDir(Path.Combine(root, revision));
        var (token, pinned, replacements) = PrepareClientTarget(plan, stage, profile, revision, target, allowExtendedResources);
        using var original = File.OpenRead(SafeFile(archive));
        var directory = ReadWadDirectory(archive, _ => { });
        Require(pinned.directory == directory && directory.ambiguousNames == 0, "Base directory differs from reviewed reference.");
        string prefix = allowExtendedResources ? "client-resources-" : "client-textures-";
        string destination = Path.Combine(stage, prefix + token + ".wad");
        Require(!File.Exists(destination) && !Directory.Exists(destination), "Materialized client archive already exists; use a fresh stage.");
        long headroom = StageLimit - StoreBytes(SafeDir(Path.Combine(workspace, "staged")));
        Require(original.Length <= headroom,
            "Not enough bounded stage storage for a local BYOD archive copy.");
        string temp = Path.Combine(stage, prefix + Guid.NewGuid().ToString("N") + ".tmp");
        ClientTextureReceipt receipt;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                receipt = ClientTextureArchive.BuildResources(original, output, baseSha, replacements, allowExtendedResources, headroom);
                output.Flush(true);
            }
            VerifyStage(root, revision);
            StoreBytes(SafeDir(Path.Combine(workspace, "staged")));
            File.Move(temp, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(SafeFile(temp));
        }
        Print(new { valid = true, profile, revision, target, archivePath = destination,
            receipt.Bytes, receipt.BaseSha256, receipt.OutputSha256, receipt.Changes,
            scope = allowExtendedResources ? "Local BYOD texture/sound/locale/marker-modified client archive, unchanged bytes and CRC verified; contains user-local base data. Do not redistribute. No installation or in-game claim." :
                "Local BYOD texture-replaced client archive, unchanged bytes and CRC verified; contains user-local base data. Do not redistribute. No installation or in-game claim." });
        return 0;
    }
    static (string Token, WadReference Reference, ClientResourceReplacement[] Replacements) PrepareClientTarget(
        ResourcePreview plan, string stage, string profile, string revision, string target, bool allowExtendedResources)
    {
        var entries = plan.entries.Where(e => e.kind == "Wad" && e.target == target).ToArray();
        Require(entries.Length is > 0 and <= 128 && entries.All(e =>
            (e.entryPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && e.bytes >= 128 ||
             allowExtendedResources && e.entryPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && e.bytes >= 44 ||
             allowExtendedResources && (ClientLocaleFile.TargetForPatch(e.entryPath)!=null||ClientPoiFile.TargetForPatch(e.entryPath)!=null) && e.bytes is >0 and <=1024*1024)
            && e.bytes <= 16 * 1024 * 1024) && entries.Sum(e => e.bytes) <= 64L * 1024 * 1024,
            allowExtendedResources ? "Client materialization admits only bounded DDS, PCM WAV, English locale and POI marker patches." :
            "Client materialization admits only bounded DDS replacements; other resource kinds are not materialized.");
        string mods = SafeDir(Path.Combine(stage, "mods"));
        string token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant();
        string referencePath = Path.Combine(stage, "wad-reference-" + token + ".json");
        var pinned = ReadStageJson<WadReference>(referencePath);
        Require(pinned.schema == 1 && pinned.profile == profile && pinned.revision == revision && pinned.target == target
            && pinned.directory != null, "Expected a matching recorded WAD reference.");
        var replacements = entries.Select(e =>
        {
            Require(PathRules.IsSafeRelativePath(e.source), "Invalid staged source path.");
            string file = SafeFile(Path.Combine(mods, e.source));
            Require(new FileInfo(file).Length == e.bytes, "Staged resource size changed.");
            return new ClientResourceReplacement(PathRules.Normalize(e.entryPath), File.ReadAllBytes(file), e.sha256,e.expectedOriginalSha256);
        }).ToArray();
        return (token, pinned, replacements);
    }

    static int AddClientRecord(string workspace,string id,string source,string target,bool poi)
    {
        AuthoredPackPath(workspace,id);
        Require(Path.IsPathFullyQualified(source),"Choose an absolute path to original record patch JSON.");
        PortableResourceParts(target);
        using var input=File.OpenRead(SafeFile(source));
        Require(input.Length is >0 and <=1024*1024,"Expected bounded original record patch JSON.");
        byte[] patch=new byte[(int)input.Length];
        input.ReadExactly(patch);
        Require(input.ReadByte()==-1,"Record source changed during read.");
        string entry=poi?ClientPoiFile.ShardPath(PathRules.Normalize(target),patch):ClientLocaleFile.ShardPath(PathRules.Normalize(target),patch);
        string temp=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"client-record-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(patch);file.Flush(true);}
            object metadata=poi?new{poiTarget=target,recordCount=1}:new{localeTarget=target,recordCount=1};
            return AddOriginalResource(workspace,id,temp,entry,metadata);
        }
        finally{if(File.Exists(temp))File.Delete(SafeFile(temp));}
    }

    static int ConvertClientWav(string workspace,string id,string originalWav,string archive,string baseSha,string entry,string mode)
    {
        var manifest=Manifest(AuthoredPackPath(workspace,id));
        Require(Path.IsPathFullyQualified(archive)&&Path.GetFileName(archive).Equals(Path.GetFileName(PathRules.Normalize(manifest.Assets[0].Target)),StringComparison.OrdinalIgnoreCase),
            "The explicitly selected local WAD must match the authored pack target.");
        PortableResourceParts(entry);
        Require(Path.IsPathFullyQualified(originalWav)&&Path.GetExtension(originalWav).Equals(".wav",StringComparison.OrdinalIgnoreCase),
            "Choose an absolute path to an original PCM WAV sound effect.");
        using var local=File.OpenRead(SafeFile(archive));
        var target=ClientTextureArchive.InspectSound(local,baseSha,PathRules.Normalize(entry));
        using var input=File.OpenRead(SafeFile(originalWav));
        Require(input.Length is >=44 and <=16*1024*1024,"Original PCM WAV exceeds bounds.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);Require(input.ReadByte()==-1,"Original WAV changed during read.");
        byte[] output=ClientPcmWave.Fit(bytes,target.Layout,mode);
        string temp=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"original-wave-"+Guid.NewGuid().ToString("N")+".wav");
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(output);file.Flush(true);}
            return AddOriginalResource(workspace,id,temp,entry,new{format="PCM16",target.Layout.Channels,target.Layout.SampleRate,target.Layout.Frames,mode,
                originalSha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),target.BaseSha256,target.SoundSha256});
        }
        finally{if(File.Exists(temp))File.Delete(SafeFile(temp));}
    }

    static int BuildOriginalPoi(string workspace,string id,string originalJson,string entry)
    {
        AuthoredPackPath(workspace,id);PortableResourceParts(entry);
        Require(entry.EndsWith(".poi",StringComparison.Ordinal)&&Path.IsPathFullyQualified(originalJson),"Choose original local marker JSON and a new POI resource path.");
        using var input=File.OpenRead(SafeFile(originalJson));
        Require(input.Length is >0 and <=8*1024*1024,"Original POI source exceeds bounds.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);Require(input.ReadByte()==-1,"Original source changed while reading.");
        byte[] poi=OriginalPoiFile.Build(bytes);
        string temp=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"original-poi-"+Guid.NewGuid().ToString("N")+".poi");
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(poi);output.Flush(true);}
            return AddOriginalResource(workspace,id,temp,entry,new{format="original POI zone markers",sourceSha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                scope="New passive original marker data only; no new goals or actual client/server behavior claimed."});
        }
        finally{if(File.Exists(temp))File.Delete(SafeFile(temp));}
    }

    static int BuildOriginalBcd(string workspace,string id,string originalJson,string entry)
    {
        AuthoredPackPath(workspace,id);PortableResourceParts(entry);
        Require(entry.EndsWith(".bcd",StringComparison.Ordinal)&&Path.IsPathFullyQualified(originalJson),"Choose original local geometry JSON and a new BCD resource path.");
        using var input=File.OpenRead(SafeFile(originalJson));
        Require(input.Length is >0 and <=8*1024*1024,"Original BCD source exceeds bounds.");
        byte[] bytes=new byte[(int)input.Length];input.ReadExactly(bytes);Require(input.ReadByte()==-1,"Original source changed while reading.");
        var bcd=OriginalBcdGeometry.Build(bytes);
        string temp=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"original-geometry-"+Guid.NewGuid().ToString("N")+".bcd");
        try
        {
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(bcd);output.Flush(true);}
            return AddOriginalResource(workspace,id,temp,entry,new{format="original BCD static geometry",sourceSha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                scope="New original geometry asset only; not a patch to any existing client collision data."});
        }
        finally{if(File.Exists(temp))File.Delete(SafeFile(temp));}
    }

    static int InspectClientPoi(string archive,string baseSha,string entry,int offset)
    {
        Require(Path.IsPathFullyQualified(archive)&&Path.GetExtension(archive).Equals(".wad",StringComparison.OrdinalIgnoreCase),"Choose an absolute local BYOD WAD.");
        PortableResourceParts(entry);
        using var stream=File.OpenRead(SafeFile(archive));
        var target=ClientTextureArchive.InspectPoi(stream,baseSha,PathRules.Normalize(entry),offset);
        Print(new{target,scope="Verified POI layout and existing marker IDs/zone IDs only; no teleport or game state changes."});
        return 0;
    }

    static int InspectClientSound(string archive,string baseSha,string entry)
    {
        Require(Path.IsPathFullyQualified(archive)&&Path.GetExtension(archive).Equals(".wad",StringComparison.OrdinalIgnoreCase),"Choose an absolute local BYOD WAD.");
        PortableResourceParts(entry);
        using var stream=File.OpenRead(SafeFile(archive));
        var target=ClientTextureArchive.InspectSound(stream,baseSha,PathRules.Normalize(entry));
        Print(new{target,scope="Verified local PCM16 WAV layout metadata only; no original samples extracted or exported."});
        return 0;
    }
    static int InspectClientLocale(string archive,string baseSha,string entry,string filter,int offset)
    {
        Require(Path.IsPathFullyQualified(archive)&&Path.GetExtension(archive).Equals(".wad",StringComparison.OrdinalIgnoreCase),"Choose an absolute local BYOD WAD.");
        PortableResourceParts(entry);
        using var stream=File.OpenRead(SafeFile(archive));
        var target=ClientTextureArchive.InspectLocale(stream,baseSha,PathRules.Normalize(entry),filter,offset);
        Print(new{target,scope="Verified local locale metadata and exact record IDs only; no original text extracted or exported."});
        return 0;
    }
}
