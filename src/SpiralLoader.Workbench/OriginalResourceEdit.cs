// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static string EntryToken(string entry)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry))).ToLowerInvariant();
    static bool IsHash(string value)=>value.Length==64&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    static (long bytes,string sha) VerifyOriginalCopy(string path,long? expectedBytes=null,string? expectedHash=null)
    {
        using var stream=File.OpenRead(SafeFile(path));
        long bytes=stream.Length;Require(bytes<=Limit&&(expectedBytes==null||bytes==expectedBytes),"Original resource size mismatch.");
        string sha=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        Require(expectedHash==null||sha==expectedHash,"Original resource hash mismatch.");
        return(bytes,sha);
    }
    static (long bytes,string sha) CopyOriginalFile(string source,string destination,long limit,string? expectedHash=null)
    {
        long bytes;string sha;
        using(var input=File.OpenRead(SafeFile(source))){
            bytes=input.Length;Require(bytes<=limit,"Original resource size exceeds available limit.");
            using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            var data=WadPayload(input,bytes,output);sha=data.sha;
            Require(input.ReadByte()==-1&&input.Length==bytes&&(expectedHash==null||sha==expectedHash),"Original resource changed during copying.");
            output.Flush(true);
        }
        VerifyOriginalCopy(destination,bytes,sha);return(bytes,sha);
    }
    static string BackupRoot(string workspace,string id,string entry,bool create)
    {
        string root=Path.Combine(workspace,"authoring-backups");
        string token=EntryToken(entry);
        if(!create)return Path.Combine(root,id,token);
        root=CreateOwnedDir(workspace,"authoring-backups");
        string pack=CreateOwnedDir(root,id);return CreateOwnedDir(pack,token);
    }
    static int ListResourceVersions(string workspace,string id,string entry)
    {
        string folder=AuthoredPackPath(workspace,id);
        entry=string.Join('/',PortableResourceParts(entry));
        Require(AuthoredFiles(folder,false).Any(x=>x.name=="assets/"+entry),"Select an existing original entry.");
        string backups=BackupRoot(workspace,id,entry,false);
        var versions=new List<object>();
        if(Directory.Exists(backups)){
            foreach(var path in Directory.EnumerateFileSystemEntries(SafeDir(backups)).OrderBy(x=>x,StringComparer.Ordinal)){
                Require(versions.Count<1024,"Original resource backup entry cap exceeded.");
                string name=Path.GetFileName(path);
                Require(name.EndsWith(".bin",StringComparison.Ordinal)&&IsHash(name[..^4]),"Unexpected backup entry.");
                var verified=VerifyOriginalCopy(path,null,name[..^4]);versions.Add(new{sha256=verified.sha,bytes=verified.bytes});
            }
        }
        Print(new{id,entry,versions,scope="Verified local authored-resource backups; no resource, stage or profile changed."});return 0;
    }
    static int ReplaceOriginalResource(string workspace,string id,string source,string entry,string expectedCurrentHash,string? restoreHash)
    {
        Require(IsHash(expectedCurrentHash),"Select the exact reviewed current resource SHA-256.");
        string folder=AuthoredPackPath(workspace,id);var before=Inspect(folder);
        entry=string.Join('/',PortableResourceParts(entry));
        var entries=AuthoredFiles(folder,false);
        var old=entries.SingleOrDefault(x=>x.name=="assets/"+entry);
        Require(old!=null&&old.sha256==expectedCurrentHash,"Original resource changed or is missing; refresh file inventory.");
        if(restoreHash!=null){
            Require(IsHash(restoreHash),"Select an exact verified backup hash.");
            source=Path.Combine(SafeDir(BackupRoot(workspace,id,entry,false)),restoreHash+".bin");
            VerifyOriginalCopy(source,null,restoreHash);
        }else{
            Require(Path.IsPathFullyQualified(source),"Select an absolute original replacement file path.");
            string[] banned=[".wad",".exe",".dll",".com",".bat",".cmd",".ps1",".msi",".sys",".scr",".lnk"];
            Require(!banned.Contains(Path.GetExtension(source),StringComparer.OrdinalIgnoreCase),"Select an original data file, not an archive or executable.");
        }
        string authored=SafeDir(Path.Combine(workspace,"authored"));
        string temporary=Path.Combine(authored,"resource-edit-"+Guid.NewGuid().ToString("N")+".tmp");
        string? backupTemp=null;
        try{
            long limit=Limit-(entries.Sum(e=>e.bytes)-old!.bytes);
            var replacement=CopyOriginalFile(source,temporary,limit,restoreHash);
            Require(replacement.sha!=old.sha256,"The selected replacement is identical to the current resource.");
            Require(Inspect(folder).Sha256==before.Sha256,"Authored pack changed during replacement.");
            string backupDir=BackupRoot(workspace,id,entry,true),backup=Path.Combine(backupDir,old.sha256+".bin");
            if(File.Exists(backup))VerifyOriginalCopy(backup,old.bytes,old.sha256);
            else{
                Require(old.bytes<=StageLimit-StoreBytes(SafeDir(Path.Combine(workspace,"authoring-backups"))),"Authoring backup storage cap would be exceeded.");
                backupTemp=Path.Combine(backupDir,Guid.NewGuid().ToString("N")+".tmp");
                CopyOriginalFile(old.path,backupTemp,old.bytes,old.sha256);
                File.Move(backupTemp,backup,overwrite:false);
                VerifyOriginalCopy(backup,old.bytes,old.sha256);
            }
            Require(Inspect(folder).Sha256==before.Sha256,"Authored pack changed after backup; replacement not applied.");
            VerifyOriginalCopy(old.path,old.bytes,old.sha256);
            File.Move(temporary,old.path,overwrite:true);
            VerifyOriginalCopy(old.path,replacement.bytes,replacement.sha);
            Print(new{replaced=true,restored=restoreHash!=null,id,entry,resourcePath=old.path,previousSha256=old.sha256,sha256=replacement.sha,bytes=replacement.bytes,backup,
                scope="Original authored resource only. Previous bytes preserved; profile and selected stage unchanged.",next="Review edits before enabling and staging the new revision."});
            return 0;
        }finally{
            if(File.Exists(temporary))File.Delete(SafeFile(temporary));
            if(backupTemp!=null&&File.Exists(backupTemp))File.Delete(SafeFile(backupTemp));
        }
    }
}
