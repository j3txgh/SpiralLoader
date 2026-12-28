// SPDX-License-Identifier: AGPL-3.0-only
using System.IO.Compression;
using System.Security.Cryptography;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record AuthoredFile(string name,string path,long bytes,string sha256);

    static AuthoredFile[] AuthoredFiles(string folder)
    {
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
            Require(resource||name is "spiralmod.json" or "HOW-TO.txt" or "LICENSE" or "LICENSE.txt" or "README.md","Unexpected authored file; only pack metadata and original assets may be exported.");
            Require(!resource||!banned.Contains(Path.GetExtension(name),StringComparer.OrdinalIgnoreCase),"Archives and executable files are not accepted as authored resources.");
            using var input=File.OpenRead(SafeFile(item));
            long size=input.Length;total=checked(total+size);Require(total<=Limit,"Authored package size cap exceeded.");
            string sha=Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
            Require(input.Length==size,"Authored file changed while inspecting.");
            entries.Add(new(name,item,size,sha));
        }
        Require(entries.Any(e=>e.name=="spiralmod.json")&&entries.Any(e=>e.name.StartsWith("assets/",StringComparison.Ordinal)),"Add original resources before packaging.");
        return entries.OrderBy(e=>e.name,StringComparer.Ordinal).ToArray();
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
}
