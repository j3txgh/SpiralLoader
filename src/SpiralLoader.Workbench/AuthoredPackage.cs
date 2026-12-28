// SPDX-License-Identifier: AGPL-3.0-only
using System.IO.Compression;
using System.Security.Cryptography;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record AuthoredFile(string name,string path,long bytes,string sha256);

    static AuthoredFile[] AuthoredFiles(string folder,bool requireResources=true)
    {
        ReadClientPins(folder,Manifest(folder));
        var entries=new List<AuthoredFile>();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending=new Stack<string>();pending.Push(folder);
        int count=0;long total=0;
        string[] banned=[".wad",".exe",".dll",".com",".bat",".cmd",".ps1",".msi",".sys",".scr",".lnk"];
        while(pending.Count>0)foreach(var item in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop()))){
            Require(++count<=1024,"Package entry limit exceeded.");
            string name=Path.GetRelativePath(folder,item).Replace('\\','/');
            PortableResourceParts(name);Require(names.Add(name),"Ambiguous authored path.");
            var attr=File.GetAttributes(item);Require((attr&FileAttributes.ReparsePoint)==0,"Linked authored entries are not supported.");
            if((attr&FileAttributes.Directory)!=0){
                Require(name=="assets"||name.StartsWith("assets/",StringComparison.Ordinal),"Only the data assets directory may be packaged.");
                pending.Push(item);continue;
            }
            bool resource=name.StartsWith("assets/",StringComparison.Ordinal);
            Require(resource||name is "spiralmod.json" or "HOW-TO.txt" or "LICENSE" or "LICENSE.txt" or "README.md" or ClientPinFile,"Unexpected authored file; only pack metadata and original assets may be exported.");
            Require(!resource||!banned.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase),"Archives and executable files are not accepted as authored resources.");
            using var input=File.OpenRead(SafeFile(item));
            long size=input.Length;total=checked(total+size);Require(total<=Limit,"Authored package size cap exceeded.");
            string sha=Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
            Require(input.Length==size,"Authored file changed while inspecting.");
            entries.Add(new(name,item,size,sha));
        }
        Require(entries.Any(e=>e.name=="spiralmod.json")&&(!requireResources||entries.Any(e=>e.name.StartsWith("assets/",StringComparison.Ordinal))),"Add original resources before packaging.");
        return entries.OrderBy(e=>e.name,StringComparer.Ordinal).ToArray();
    }

    static int ListAuthoredResources(string workspace,string id)
    {
        string folder=AuthoredPackPath(workspace,id);var pack=Inspect(folder);
        var assets=AuthoredFiles(folder,requireResources:false).Where(e=>e.name.StartsWith("assets/",StringComparison.Ordinal))
            .Select(e=>new{entry=e.name[7..],e.bytes,e.sha256}).ToArray();
        Require(Inspect(folder).Sha256==pack.Sha256,"Authored pack changed during inspection.");
        Print(new{id,version=pack.Version,folder,packageSha256=pack.Sha256,authoredResources=assets,bytes=assets.Sum(a=>a.bytes),
            scope="Original authored resource inventory only; profile, stage and game unchanged."});return 0;
    }

    static (long bytes,string sha256) VerifyAuthoredZip(string path,AuthoredFile[] entries)
    {
        using var stream=File.OpenRead(SafeFile(path));
        long ceiling=checked(entries.Sum(e=>e.bytes)+entries.Sum(e=>2L*System.Text.Encoding.UTF8.GetByteCount(e.name)+256)+1024);
        Require(stream.Length<=ceiling&&stream.Length<=StageLimit,"Package archive exceeds expected physical size.");
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Read,leaveOpen:true)){
            Require(zip.Entries.Count==entries.Length,"Authored package archive entry count mismatch.");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var entry in zip.Entries)Require(seen.Add(entry.FullName),"Duplicate archive entry.");
            foreach(var item in entries){
                var archiveEntry=zip.GetEntry(item.name)??throw new InvalidOperationException("Missing authored archive entry.");
                Require(archiveEntry.Length==item.bytes,"Authored archive entry length mismatch.");
                using var input=archiveEntry.Open();var data=WadPayload(input,item.bytes,null);
                Require(input.ReadByte()==-1&&data.sha==item.sha256,"Authored archive entry hash mismatch.");
            }
        }
        stream.Position=0;return(stream.Length,Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
    }

    static int PackageAuthored(string workspace,string id,bool verifyOnly)
    {
        string folder=AuthoredPackPath(workspace,id);var pack=Inspect(folder);
        var entries=AuthoredFiles(folder);
        Require(Inspect(folder).Sha256==pack.Sha256,"Authored pack changed while inspecting.");
        string store=verifyOnly?SafeDir(Path.Combine(workspace,"authored-exports")):CreateOwnedDir(workspace,"authored-exports");
        string path=Path.Combine(store,id+"-"+pack.Sha256+".zip");
        (long bytes,string sha256) receipt;
        if(verifyOnly)receipt=VerifyAuthoredZip(path,entries);
        else{
            Require(!File.Exists(path)&&!Directory.Exists(path),"This exact authored package already has an export; verify it instead.");
            long estimated=checked(entries.Sum(e=>e.bytes)+entries.Sum(e=>2L*System.Text.Encoding.UTF8.GetByteCount(e.name)+256)+1024);
            Require(estimated<=StageLimit-StoreBytes(store),"Authored export storage cap would be exceeded.");
            string temp=Path.Combine(store,"authored-export-"+Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var zip=new ZipArchive(stream,ZipArchiveMode.Create)){
                    foreach(var item in entries){
                        using var input=File.OpenRead(SafeFile(item.path));Require(input.Length==item.bytes,"Authored source size changed.");
                        var archiveEntry=zip.CreateEntry(item.name,CompressionLevel.NoCompression);
                        archiveEntry.LastWriteTime=new DateTimeOffset(1980,1,1,0,0,0,TimeSpan.Zero);
                        using var output=archiveEntry.Open();var data=WadPayload(input,item.bytes,output);
                        Require(input.ReadByte()==-1&&data.sha==item.sha256,"Authored source changed during packaging.");
                    }
                }
                receipt=VerifyAuthoredZip(temp,entries);
                Require(Inspect(folder).Sha256==pack.Sha256,"Authored pack changed during export.");
                StoreBytes(store);File.Move(temp,path,overwrite:false);
            }finally{
                if(File.Exists(temp))File.Delete(SafeFile(temp));
            }
        }
        Require(Inspect(folder).Sha256==pack.Sha256,"Authored pack changed during verification.");
        Print(new{valid=true,id,pack.Version,packageSha256=pack.Sha256,packagePath=path,files=entries.Length,receipt.bytes,receipt.sha256,
            scope="Local authored data-only package ZIP. No game installation or automatic sharing; include only files you are entitled to redistribute."});
        return 0;
    }
    static int ImportAuthoredPackage(string workspace,string source)
    {
        Require(Path.IsPathFullyQualified(source)&&Path.GetExtension(source).Equals(".zip",StringComparison.OrdinalIgnoreCase),"Select an absolute path to a local data-only mod ZIP.");
        string store=CreateOwnedDir(workspace,"authored");
        using var input=File.OpenRead(SafeFile(source));
        Require(input.Length<=Limit+4*1024*1024,"Portable package exceeds physical limit.");
        using var zip=new ZipArchive(input,ZipArchiveMode.Read,leaveOpen:true);
        Require(zip.Entries.Count is >0 and <=1024,"Portable package entry count is invalid.");
        var paths=new Dictionary<string,(string spelling,bool directory)>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<ZipArchiveEntry>();long total=0;
        foreach(var file in zip.Entries){
            string name=file.FullName;
            Require(name==PathRules.Normalize(name),"Portable package paths must use forward slashes.");
            string[] parts=PortableResourceParts(name);
            bool data=name.StartsWith("assets/",StringComparison.Ordinal);
            Require(data||name is "spiralmod.json" or "HOW-TO.txt" or "LICENSE" or "LICENSE.txt" or "README.md" or ClientPinFile,"Unexpected package entry.");
            string[] banned=[".wad",".exe",".dll",".com",".bat",".cmd",".ps1",".msi",".sys",".scr",".lnk"];
            Require(!data||!banned.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase),"Executable or archive resource entry is not supported.");
            int mode=(file.ExternalAttributes>>16)&0xf000;
            Require((mode==0||mode==0x8000)&&(file.ExternalAttributes&((int)FileAttributes.Directory|(int)FileAttributes.ReparsePoint))==0,
                "Linked, special or directory ZIP entries are unsupported.");
            for(int i=1;i<=parts.Length;i++){
                string prefix=string.Join('/',parts.Take(i));bool directory=i<parts.Length;
                if(paths.TryGetValue(prefix,out var prior))
                    Require(directory&&prior.directory&&prior.spelling==prefix,"Duplicate, ambiguous or conflicting portable package paths.");
                else paths.Add(prefix,(prefix,directory));
            }
            Require(paths.Count<=1024,"Portable package path cap exceeded.");
            total=checked(total+file.Length);Require(total<=Limit,"Portable package uncompressed size cap exceeded.");
            entries.Add(file);
        }
        // No archive payload is written until the entire directory and the manifest have been validated.
        var manifestEntry=zip.GetEntry("spiralmod.json")??throw new InvalidOperationException("Portable package manifest is missing.");
        Require(manifestEntry.Length is >0 and <=1048576&&entries.Any(e=>e.FullName.StartsWith("assets/",StringComparison.Ordinal)),"Portable package must contain manifest and original assets.");
        byte[] manifestBytes=new byte[(int)manifestEntry.Length];
        using(var manifestStream=manifestEntry.Open()){
            manifestStream.ReadExactly(manifestBytes);Require(manifestStream.ReadByte()==-1,"Manifest length mismatch.");
        }
        var parsed=ManifestParser.Parse(System.Text.Encoding.UTF8.GetString(manifestBytes));
        Require(parsed.Succeeded,"Portable package manifest is invalid.");
        var m=parsed.Manifest!;
        Require(ID.IsMatch(m.Id)&&m.Id is not ("spiralloader" or "imlight" or "dotnet")&&m.Assets.Count==1&&
            m.Assets[0].Kind==SpiralLoader.Api.Manifest.AssetKind.Wad&&m.Assets[0].Source=="assets"&&m.Assemblies.Count==0&&
            m.Entrypoints.Values.All(v=>v.Count==0),"Only original data-only resource packs may be imported.");
        string destination=Path.Combine(store,m.Id);
        Require(!Directory.EnumerateFileSystemEntries(store).Any(x=>Path.GetFileName(x).Equals(m.Id,StringComparison.OrdinalIgnoreCase)),"An authored pack with this id already exists.");
        string temporary=Path.Combine(store,".import-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);temporary=SafeDir(temporary);
        try{
            foreach(var item in entries.OrderBy(e=>e.FullName,StringComparer.Ordinal)){
                string[] parts=PortableResourceParts(item.FullName);string parent=temporary;
                foreach(string segment in parts[..^1])parent=CreateOwnedDir(parent,segment);
                string file=Path.Combine(parent,parts[^1]);
                string sha;
                using(var fileInput=item.Open())
                using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                    var data=WadPayload(fileInput,item.Length,output);Require(fileInput.ReadByte()==-1,"ZIP entry length mismatch.");
                    sha=data.sha;output.Flush(true);
                }
                using(var readback=File.OpenRead(SafeFile(file)))
                    Require(readback.Length==item.Length&&WadPayload(readback,item.Length,null).sha==sha,"Imported resource verification failed.");
            }
            Require(File.ReadAllBytes(SafeFile(Path.Combine(temporary,"spiralmod.json"))).AsSpan().SequenceEqual(manifestBytes),"Imported manifest changed.");
            var inspected=Inspect(temporary);Require(inspected.Id==m.Id,"Imported package identity mismatch.");
            var authored=AuthoredFiles(temporary);Require(authored.Length==entries.Count,"Imported package file set mismatch.");
            Require(!Directory.EnumerateFileSystemEntries(store).Any(x=>Path.GetFileName(x).Equals(m.Id,StringComparison.OrdinalIgnoreCase)),"Destination appeared while importing.");
            Directory.Move(temporary,destination);
            Require(Inspect(destination).Sha256==inspected.Sha256,"Imported package readback mismatch.");
            Print(new{imported=true,id=m.Id,folder=destination,version=m.Version.ToString(),files=authored.Length,packageSha256=inspected.Sha256,
                scope="Imported local data-only authored pack; not enabled, staged, installed or executed."});return 0;
        }finally{
            if(Directory.Exists(temporary)){
                // Only remove our unique import directory if it is still plain and entirely within the owned store.
                string full=SafeDir(temporary);
                Require(Path.GetDirectoryName(full)==store&&Path.GetFileName(full).StartsWith(".import-",StringComparison.Ordinal),"Unexpected temporary import directory.");
                var pending=new Stack<string>();pending.Push(full);
                while(pending.Count>0)foreach(string child in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop()))){
                    var attr=File.GetAttributes(child);Require((attr&FileAttributes.ReparsePoint)==0,"Unexpected link in temporary import directory.");
                    if((attr&FileAttributes.Directory)!=0)pending.Push(child);
                }
                Directory.Delete(full,recursive:true);
            }
        }
    }

}
