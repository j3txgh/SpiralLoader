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
    static int ExportResourceBundle(string workspace,string root,string revision,string profile)
    {
        var plan=BuildAssetPreview(root,revision,profile);
        Require(plan.valid,"Resource conflicts must be resolved before export.");
        var client=plan.entries.Where(e=>e.kind=="Wad").ToArray();
        Require(client.Length>0&&client.Length<=10_000,"Export requires between 1 and 10,000 client resources.");
        var entries=client.Select((e,i)=>new BundleResource($"payload/{i:D6}",e)).ToArray();
        var manifest=new ResourceBundleManifest(1,profile,revision,entries,plan.entries.Length-client.Length,
            "Original mod-contributed files only; offline resource bundle, not a client archive or installer.");
        byte[] manifestBytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Json);
        Require(manifestBytes.Length<=16*1024*1024,"Resource manifest too large.");
        string stage=SafeDir(Path.Combine(root,revision)), mods=SafeDir(Path.Combine(stage,"mods"));
        string destination=Path.Combine(stage,"client-resources.zip");
        Require(!File.Exists(destination)&&!Directory.Exists(destination),"This stage already has an export. Create a new stage to export a new revision.");
        long available=StageLimit-StoreBytes(SafeDir(Path.Combine(workspace,"staged")));
        long planned=checked(client.Sum(e=>e.bytes)+manifestBytes.Length+(long)entries.Length*256+1024);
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
            using(var zip=ZipFile.OpenRead(temporary)) {
                Require(zip.Entries.Count==entries.Length+1,"Bundle entry count mismatch.");
                using(var input=zip.GetEntry("manifest.json")!.Open()) {
                    byte[] actual=new byte[manifestBytes.Length];input.ReadExactly(actual);
                    Require(actual.AsSpan().SequenceEqual(manifestBytes)&&input.ReadByte()==-1,"Bundle manifest mismatch.");
                }
                foreach(var item in entries) {
                    var entry=zip.GetEntry(item.blob)??throw new InvalidOperationException("Bundle entry missing.");
                    Require(entry.Length==item.resource.bytes,"Bundle byte length mismatch.");
                    using var input=entry.Open();
                    Require(Convert.ToHexString(SHA256.HashData(input)).Equals(item.resource.sha256,StringComparison.OrdinalIgnoreCase),"Bundle payload hash mismatch.");
                }
            }
            VerifyStage(root,revision);
            StoreBytes(SafeDir(Path.Combine(workspace,"staged")));
            long length; string sha;
            using(var file=File.OpenRead(SafeFile(temporary))) { length=file.Length;sha=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant(); }
            File.Move(temporary,destination,overwrite:false);
            Print(new{bundlePath=destination,profile,revision,resources=entries.Length,excludedServerResources=manifest.excludedServerResources,bytes=length,sha256=sha,
                scope=manifest.scope});return 0;
        } finally {
            // Only our unique, workbench-owned temporary file; never touch original pack or selected stage files.
            if(File.Exists(temporary)) File.Delete(SafeFile(temporary));
        }
    }
}
