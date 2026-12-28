// SPDX-License-Identifier: AGPL-3.0-only
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

record BundleResource(string blob,PreviewEntry resource);
record ResourceBundleManifest(int schema,string profile,string revision,BundleResource[] resources,int excludedServerResources,string scope);

static partial class Workbench
{
    static ResourceBundleManifest BuildResourceBundleManifest(string root,string revision,string profile)
    {
        var plan=BuildAssetPreview(root,revision,profile);
        Require(plan.valid,"Resource conflicts must be resolved before export or verification.");
        var client=plan.entries.Where(e=>e.kind=="Wad").ToArray();
        Require(client.Length>0&&client.Length<=10_000,"Export requires between 1 and 10,000 client resources.");
        var entries=client.Select((e,i)=>new BundleResource($"payload/{i:D6}",e)).ToArray();
        return new ResourceBundleManifest(1,profile,revision,entries,plan.entries.Length-client.Length,
            "Original mod-contributed files only; offline resource bundle, not a client archive or installer.");
    }
    static byte[] ResourceManifestBytes(ResourceBundleManifest manifest) {
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Json);
        Require(bytes.Length<=16*1024*1024,"Resource manifest too large.");return bytes;
    }
    static long ResourceBundleLimit(ResourceBundleManifest manifest,byte[] bytes)
        => checked(manifest.resources.Sum(e=>e.resource.bytes)+bytes.Length+(long)manifest.resources.Length*256+1024);

    static (long bytes,string sha256) VerifyBundleFile(string path,ResourceBundleManifest manifest,byte[] manifestBytes)
    {
        using var file=File.OpenRead(SafeFile(path));
        Require(file.Length<=ResourceBundleLimit(manifest,manifestBytes)&&file.Length<=StageLimit,"Bundle exceeds expected size.");
        using(var zip=new ZipArchive(file,ZipArchiveMode.Read,leaveOpen:true)) {
            Require(zip.Entries.Count==manifest.resources.Length+1,"Bundle entry count mismatch.");
            var header=zip.GetEntry("manifest.json")??throw new InvalidOperationException("Bundle manifest missing.");
            Require(header.Length==manifestBytes.Length,"Bundle manifest length mismatch.");
            using(var input=header.Open()) {
                byte[] actual=new byte[manifestBytes.Length];input.ReadExactly(actual);
                Require(actual.AsSpan().SequenceEqual(manifestBytes)&&input.ReadByte()==-1,"Bundle manifest mismatch.");
            }
            foreach(var item in manifest.resources) {
                var entry=zip.GetEntry(item.blob)??throw new InvalidOperationException("Bundle entry missing.");
                Require(entry.Length==item.resource.bytes,"Bundle byte length mismatch.");
                using var input=entry.Open();using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[65536];long remaining=item.resource.bytes;
                while(remaining>0) {
                    int read=input.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
                    Require(read>0,"Bundle payload is truncated.");hash.AppendData(buffer.AsSpan(0,read));remaining-=read;
                }
                Require(input.ReadByte()==-1&&Convert.ToHexString(hash.GetHashAndReset()).Equals(item.resource.sha256,StringComparison.OrdinalIgnoreCase),"Bundle payload hash mismatch.");
            }
        }
        file.Position=0;return(file.Length,Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant());
    }
    static int VerifyResourceBundle(string root,string revision,string profile) {
        var manifest=BuildResourceBundleManifest(root,revision,profile);byte[] bytes=ResourceManifestBytes(manifest);
        string path=Path.Combine(SafeDir(Path.Combine(root,revision)),"client-resources.zip");
        var result=VerifyBundleFile(path,manifest,bytes);VerifyStage(root,revision);
        Print(new{valid=true,bundlePath=path,profile,revision,resources=manifest.resources.Length,result.bytes,result.sha256,scope="Verified offline bundle against selected stage; not installed."});return 0;
    }

    static int ExportResourceBundle(string workspace,string root,string revision,string profile)
    {
        var manifest=BuildResourceBundleManifest(root,revision,profile);var entries=manifest.resources;
        byte[] manifestBytes=ResourceManifestBytes(manifest);
        string stage=SafeDir(Path.Combine(root,revision)), mods=SafeDir(Path.Combine(stage,"mods"));
        string destination=Path.Combine(stage,"client-resources.zip");
        Require(!File.Exists(destination)&&!Directory.Exists(destination),"This stage already has an export. Create a new stage to export a new revision.");
        long available=StageLimit-StoreBytes(SafeDir(Path.Combine(workspace,"staged")));
        long planned=ResourceBundleLimit(manifest,manifestBytes);
        Require(planned<=available,"Not enough space within the workbench staging cap for this export.");
        string temporary=Path.Combine(stage,"resource-export-"+Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create)) {
                using(var output=zip.CreateEntry("manifest.json",CompressionLevel.NoCompression).Open()) output.Write(manifestBytes);
                foreach(var item in entries) {
                    var resource=item.resource;
                    Require(PathRules.IsSafeRelativePath(resource.source),"Invalid staged resource path.");
                    using var input=File.OpenRead(SafeFile(Path.Combine(mods,resource.source)));
                    Require(input.Length==resource.bytes,"Resource size changed.");
                    using var output=zip.CreateEntry(item.blob,CompressionLevel.NoCompression).Open();
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] buffer=new byte[65536];long remaining=resource.bytes;
                    while(remaining>0) {
                        int read=input.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
                        Require(read>0,"Resource truncated during export.");
                        hash.AppendData(buffer.AsSpan(0,read));output.Write(buffer,0,read);remaining-=read;
                    }
                    Require(input.ReadByte()==-1&&Convert.ToHexString(hash.GetHashAndReset()).Equals(resource.sha256,StringComparison.OrdinalIgnoreCase),"Resource changed during export.");
                }
            }
            var (length,sha)=VerifyBundleFile(temporary,manifest,manifestBytes);
            VerifyStage(root,revision);
            StoreBytes(SafeDir(Path.Combine(workspace,"staged")));
            File.Move(temporary,destination,overwrite:false);
            Print(new{bundlePath=destination,profile,revision,resources=entries.Length,excludedServerResources=manifest.excludedServerResources,bytes=length,sha256=sha,
                scope=manifest.scope});return 0;
        } finally {
            // Only our unique, workbench-owned temporary file; never touch original pack or selected stage files.
            if(File.Exists(temporary)) File.Delete(SafeFile(temporary));
        }
    }
}
