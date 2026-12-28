// SPDX-License-Identifier: AGPL-3.0-only
using SpiralLoader.Runtime.Manifest;
using SpiralLoader.Api.Manifest;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static int CreateResourcePack(string workspace,string id,string archive)
    {
        Require(ID.IsMatch(id)&&id is not ("spiralloader" or "imlight" or "dotnet"),"Choose a unique lowercase pack id (2-64 letters, digits, '-' or '_').");
        Require(PathRules.IsSafeRelativePath(archive)&&archive.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"Choose a relative .wad archive target, for example GameData/Root.wad.");
        // Reject platform-dependent paths rather than allowing a pack to behave differently on Windows/Linux.
        archive=PathRules.Normalize(archive);
        Require(archive.Split('/').All(s=>s.IndexOfAny(['<','>','"','|','?','*'])<0&&!s.EndsWith('.')&&!s.Any(char.IsControl)),"Archive target contains an invalid path segment.");
        string authored=CreateOwnedDir(workspace,"authored");
        string folder=Path.Combine(authored,id);
        Require(!Directory.Exists(folder)&&!File.Exists(folder),"A pack with this id already exists. Its files were not changed.");
        Directory.CreateDirectory(folder); folder=SafeDir(folder);
        CreateOwnedDir(folder,"assets");
        var manifest=new{schemaVersion=1,id,version="0.1.0",name=id,description="Original client resource pack.",
            assets=new[]{new{kind="wad",source="assets",target=archive}}};
        WriteStageJson(Path.Combine(folder,"spiralmod.json"),manifest);
        Manifest(folder);
        string guide="Add only original or appropriately licensed resources in assets/, using the entry paths within "+archive+".\n"+
            "Add this folder to a profile, enable, stage and preview resources. After editing, refresh the package's reviewed bytes before enabling again.\n"+
            "Do not copy proprietary game files. This workspace does not install mods into the game or launch the client.\n";
        File.WriteAllText(Path.Combine(folder,"HOW-TO.txt"),guide);
        Print(new{created=true,folder,assetsFolder=Path.Combine(folder,"assets"),archive,scope="authoring template only; not added, enabled or installed",next="Add original files to assets, then add the folder to a profile."});return 0;
    }
    static string[] PortableResourceParts(string entry)
    {
        Require(PathRules.IsSafeRelativePath(entry)&&entry.Length<=1024,"Choose a safe relative resource entry.");
        var parts=PathRules.Normalize(entry).Split('/');
        string[] devices=["CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"];
        Require(parts.Length<=32&&parts.All(s=>s.Length is >0 and <=255&&s.IndexOfAny(['<','>','"','|','?','*',':'])<0&&
            !s.EndsWith('.')&&!s.EndsWith(' ')&&!s.Any(char.IsControl)&&!devices.Contains(s.Split('.')[0],StringComparer.OrdinalIgnoreCase)),"Invalid or nonportable resource entry.");
        return parts;
    }
    static int AddOriginalResource(string workspace,string id,string source,string entry,object? conversion=null)
    {
        Require(ID.IsMatch(id),"Choose a workbench-created pack id.");
        Require(Path.IsPathFullyQualified(source),"Select an absolute path to your original resource file.");
        var parts=PortableResourceParts(entry);
        // Archives and executables are not original resource inputs.
        string[] rejectedExtensions=[".wad",".exe",".dll",".com",".bat",".cmd",".ps1",".msi",".sys",".scr",".lnk"];
        Require(!rejectedExtensions.Contains(Path.GetExtension(source),StringComparer.OrdinalIgnoreCase)&&
            !rejectedExtensions.Contains(Path.GetExtension(entry),StringComparer.OrdinalIgnoreCase),"Choose a resource file, not an archive, executable or launcher.");
        string authored=SafeDir(Path.Combine(workspace,"authored")),folder=SafeDir(Path.Combine(authored,id));
        var package=Inspect(folder);
        Require(package.Id==id,"Authored pack identity changed.");
        var manifest=Manifest(folder);
        Require(manifest.Assets.Count==1&&manifest.Assets[0].Kind==AssetKind.Wad&&manifest.Assets[0].Source=="assets"&&
            manifest.Assemblies.Count==0&&manifest.Entrypoints.Values.All(v=>v.Count==0),"This command accepts only locally authored data-only resource packs.");
        string assets=SafeDir(Path.Combine(folder,"assets"));
        long total=0;int count=0;
        var pending=new Stack<string>();pending.Push(folder);
        while(pending.Count!=0)foreach(string item in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop()))){
            Require(++count<=1024,"Package entry cap exceeded.");
            var attr=File.GetAttributes(item);Require((attr&FileAttributes.ReparsePoint)==0,"Linked package entries are not supported.");
            if((attr&FileAttributes.Directory)!=0)pending.Push(item);else total=checked(total+new FileInfo(SafeFile(item)).Length);
        }
        // Preflight case-folded sibling conflicts and count any newly created directories.
        string parent=assets;int needed=1;bool absentParent=false;
        foreach(string part in parts[..^1]){
            if(!absentParent){
                var existing=Directory.EnumerateFileSystemEntries(SafeDir(parent))
                    .FirstOrDefault(x=>Path.GetFileName(x).Equals(part,StringComparison.OrdinalIgnoreCase));
                if(existing!=null){
                    Require(Path.GetFileName(existing)==part&&Directory.Exists(existing),"Resource directory name conflicts with an existing entry.");
                    parent=SafeDir(existing);continue;
                }
                absentParent=true;
            }
            needed++;parent=Path.Combine(parent,part);
        }
        if(!absentParent)Require(!Directory.EnumerateFileSystemEntries(SafeDir(parent)).Any(x=>Path.GetFileName(x).Equals(parts[^1],StringComparison.OrdinalIgnoreCase)),"Resource entry already exists; existing files were not changed.");
        Require(count+needed<=1024,"Package entry cap would be exceeded.");
        string destination=Path.Combine(parent,parts[^1]);
        string temporary=Path.Combine(authored,"resource-import-"+Guid.NewGuid().ToString("N")+".tmp");
        long size;string hash;
        try{
            using(var input=File.OpenRead(SafeFile(source))){
                size=input.Length;Require(total+size<=Limit,"Package byte limit would be exceeded.");
                using var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                var data=WadPayload(input,size,output);
                Require(input.ReadByte()==-1&&input.Length==size,"Source changed while importing.");
                hash=data.sha;output.Flush(true);
            }
            using(var readback=File.OpenRead(SafeFile(temporary)))
                Require(readback.Length==size&&WadPayload(readback,size,null).sha==hash,"Imported resource verification failed.");
            Require(Inspect(folder).Sha256==package.Sha256,"Pack changed while importing; review it again.");
            parent=assets;
            foreach(string part in parts[..^1]){
                var existing=Directory.EnumerateFileSystemEntries(SafeDir(parent))
                    .FirstOrDefault(x=>Path.GetFileName(x).Equals(part,StringComparison.OrdinalIgnoreCase));
                Require(existing==null||Path.GetFileName(existing)==part&&Directory.Exists(existing),"Resource directory conflict.");
                parent=CreateOwnedDir(parent,part);
            }
            Require(!Directory.EnumerateFileSystemEntries(SafeDir(parent)).Any(x=>Path.GetFileName(x).Equals(parts[^1],StringComparison.OrdinalIgnoreCase)),"Resource entry already exists.");
            destination=Path.Combine(parent,parts[^1]);
            File.Move(temporary,destination,overwrite:false);
        } finally {
            if(File.Exists(temporary))File.Delete(SafeFile(temporary));
        }
        Print(new{added=true,id,entry=PathRules.Normalize(entry),resourcePath=destination,bytes=size,sha256=hash,conversion,
            scope="Original resource copied to authored pack only; no profile or stage changed.",next="Review edits before enabling and staging the updated pack."});
        return 0;
    }

    static string AuthoredPackPath(string workspace,string id)
    {
        Require(ID.IsMatch(id)&&id is not ("spiralloader" or "imlight" or "dotnet"),"Choose a valid authored pack id.");
        string folder=SafeDir(Path.Combine(SafeDir(Path.Combine(workspace,"authored")),id));
        var manifest=Manifest(folder);
        Require(manifest.Id==id,"Authored pack identity changed.");
        Require(manifest.Assets.Count==1&&manifest.Assets[0].Kind==AssetKind.Wad&&manifest.Assets[0].Source=="assets"&&
            manifest.Assemblies.Count==0&&manifest.Entrypoints.Values.All(v=>v.Count==0),"This is not a workbench-authored data-only resource pack.");
        SafeDir(Path.Combine(folder,"assets"));
        return folder;
    }

    static int ListAuthoredPacks(string workspace)
    {
        string authored=Path.Combine(workspace,"authored");
        if(!Directory.Exists(authored)){Print(new{packs=Array.Empty<object>(),scope="Authored pack inventory only; no profile or stage changes."});return 0;}
        string[] folders=Directory.EnumerateDirectories(SafeDir(authored)).Take(1025).ToArray();
        Require(folders.Length<=1024,"Authored pack inventory exceeds directory cap.");
        var packs=folders.OrderBy(x=>x,StringComparer.Ordinal).Select(folder=>{
            string id=Path.GetFileName(folder);
            try {
                var manifest=Manifest(AuthoredPackPath(workspace,id));
                return new{id,folder,version=manifest.Version.ToString(),valid=true,error=""};
            } catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException){
                return new{id,folder,version="",valid=false,error=e.Message};
            }
        }).ToArray();
        Print(new{packs,scope="Authored manifest inventory only; package bytes are verified on admission."});return 0;
    }
    static int ReadAuthoredMetadata(string workspace,string id)
    {
        var folder=AuthoredPackPath(workspace,id);
        byte[] bytes=File.ReadAllBytes(SafeFile(Path.Combine(folder,"spiralmod.json")));
        var parsed=ManifestParser.Parse(System.Text.Encoding.UTF8.GetString(bytes));Require(parsed.Succeeded,"Authored manifest changed.");var m=parsed.Manifest!;
        Print(new{id=m.Id,name=m.Name,description=m.Description,version=m.Version.ToString(),target=m.Assets[0].Target,folder,sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            scope="Local authored manifest metadata; no stage or profile changed."});return 0;
    }

    static int EditAuthoredMetadata(string workspace,string id,string version,string name,string description,string? expectedHash)
    {
        string folder=AuthoredPackPath(workspace,id);
        Require(name.Trim().Length is >0 and <=128&&!name.Any(char.IsControl),"Display name must be 1-128 printable characters.");
        Require(description.Length<=2048&&!description.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r' or '\t')),"Description exceeds metadata limits.");
        Require(SpiralLoader.Api.Versioning.SemanticVersion.TryParse(version,out var parsed)&&version==parsed.ToString(),"Enter a valid semantic version (for example 0.2.0).");
        string path=SafeFile(Path.Combine(folder,"spiralmod.json"));
        byte[] original=File.ReadAllBytes(path);
        Require(expectedHash==null||expectedHash==Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant(),"Manifest changed since loading; reopen it first.");
        var node=JsonNode.Parse(original,documentOptions:new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip,MaxDepth=32}) as JsonObject;
        Require(node!=null,"Invalid authored manifest.");
        node!["name"]=name.Trim();node["description"]=description;node["version"]=version;
        byte[] updated=JsonSerializer.SerializeToUtf8Bytes(node,Json);
        Require(updated.Length<=1048576,"Manifest exceeds size limit.");
        var validation=ManifestParser.Parse(System.Text.Encoding.UTF8.GetString(updated));
        Require(validation.Succeeded&&validation.Manifest!.Id==id,"Updated metadata did not validate.");
        string temporary=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"metadata-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(updated);output.Flush(true);}
            Require(File.ReadAllBytes(SafeFile(temporary)).AsSpan().SequenceEqual(updated),"Metadata write verification failed.");
            Require(File.ReadAllBytes(SafeFile(path)).AsSpan().SequenceEqual(original),"Manifest changed; reopen before saving.");
            File.Move(temporary,path,overwrite:true);
        } finally {
            if(File.Exists(temporary))File.Delete(SafeFile(temporary));
        }
        var m=Manifest(folder);Require(m.Name==name.Trim()&&m.Version.ToString()==version&&m.Description==description,"Saved manifest did not match metadata.");
        Print(new{edited=true,id,name=m.Name,description=m.Description,version=m.Version.ToString(),target=m.Assets[0].Target,folder,
            sha256=Convert.ToHexString(SHA256.HashData(updated)).ToLowerInvariant(),scope="Authored manifest only; existing staged copies and profiles unchanged.",next="Review edits before enabling this revision."});return 0;
    }
}
