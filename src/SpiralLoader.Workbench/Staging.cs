// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using System.Text.RegularExpressions;
using SpiralLoader.Imlight;

namespace SpiralLoader.Workbench;

record StagedPackage(string Id,string Version,string Sha256);
record StageReceipt(int Schema,string Revision,StagedPackage[] Packages);
record StagePointer(int Schema,string Current,string[] History);

static partial class Workbench
{
    static readonly Regex RevisionId=new("^[0-9a-f]{32}$",RegexOptions.CultureInvariant);
    const long StageLimit=512L*1024*1024;

    static string CreateOwnedDir(string parent,string leaf)
    {
        parent=SafeDir(parent);
        string path=Path.Combine(parent,leaf);
        if(Directory.Exists(path))return SafeDir(path);
        Require(!File.Exists(path),"Owned staging path is not a directory.");
        Directory.CreateDirectory(path);return SafeDir(path);
    }
    static T ReadStageJson<T>(string path)
    {
        path=SafeFile(path);
        Require(new FileInfo(path).Length<=1024*1024,"Staging metadata is too large.");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path),Json) ?? throw new InvalidOperationException("Invalid staging metadata.");
    }
    static void WriteStageJson<T>(string path,T value)
    {
        SafeDir(Path.GetDirectoryName(path)!);
        if(File.Exists(path))SafeFile(path);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {JsonSerializer.Serialize(file,value,Json);file.Flush(true);}
            File.Move(temp,path,true);
        } finally {
            if(File.Exists(temp))File.Delete(SafeFile(temp));
        }
    }

    static void RemoveUnpublishedStage(string root,string revision)
    {
        Require(RevisionId.IsMatch(revision),"Invalid temporary staging revision.");
        root=SafeDir(root);string path=Path.Combine(root,revision);
        if(!Directory.Exists(path))return;
        string full=SafeDir(path);
        Require(Path.GetDirectoryName(full)==root&&Path.GetFileName(full)==revision,"Unexpected temporary staging path.");
        // If the pointer cannot be trusted, leave the files intact for explicit inspection.
        var pointer=ReadPointer(root);
        Require(pointer==null||pointer.Current!=revision&&!pointer.History.Contains(revision),"Refusing to remove a referenced stage.");
        var pending=new Stack<string>();pending.Push(full);
        while(pending.Count>0)foreach(string child in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop()))){
            var attr=File.GetAttributes(child);Require((attr&FileAttributes.ReparsePoint)==0,"Unexpected link in unpublished stage.");
            if((attr&FileAttributes.Directory)!=0)pending.Push(child);
        }
        Directory.Delete(full,recursive:true);
    }
    static void CopyPackage(string source,string dest,ref long total)
    {
        source=SafeDir(source);dest=SafeDir(dest);
        var pending=new Stack<(string Source,string Destination)>();pending.Push((source,dest));int count=0;long bytes=0;
        while(pending.Count>0)
        {
            var current=pending.Pop();
            foreach(var entry in Directory.EnumerateFileSystemEntries(SafeDir(current.Source)))
            {
                Require(++count<=1024,"Package entry limit exceeded.");
                var attr=File.GetAttributes(entry);
                Require((attr&FileAttributes.ReparsePoint)==0,"Linked package entries are not supported.");
                var target=Path.Combine(current.Destination,Path.GetFileName(entry));
                if((attr&FileAttributes.Directory)!=0)
                {pending.Push((entry,CreateOwnedDir(current.Destination,Path.GetFileName(entry))));continue;}
                using var input=File.OpenRead(SafeFile(entry));
                long length=input.Length; bytes+=length;total+=length;
                Require(bytes<=Limit&&total<=StageLimit,"Staging size limit exceeded.");
                using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                // Bounded copy even if an externally edited file grows during the operation.
                var buffer=new byte[65536];long remaining=length;
                while(remaining>0)
                {
                    int read=input.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));
                    Require(read>0,"Package changed during copy.");output.Write(buffer,0,read);remaining-=read;
                }
                Require(input.ReadByte()==-1&&input.Length==length,"Package changed during copy.");
                output.Flush(true);
            }
        }
    }
    static long StoreBytes(string root)
    {
        var pending=new Stack<string>();pending.Push(SafeDir(root));long bytes=0;int count=0;
        while(pending.Count>0)
            foreach(var entry in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop())))
            {
                Require(++count<=100000,"Staging store entry limit exceeded.");
                var attr=File.GetAttributes(entry);
                Require((attr&FileAttributes.ReparsePoint)==0,"Linked staging store entry.");
                if((attr&FileAttributes.Directory)!=0)pending.Push(entry);
                else {bytes+=new FileInfo(SafeFile(entry)).Length;Require(bytes<=StageLimit,"Staging store cap exceeded.");}
            }
        return bytes;
    }
    static StageReceipt VerifyStage(string root,string revision)
    {
        Require(RevisionId.IsMatch(revision),"Invalid staging revision.");
        string dir=SafeDir(Path.Combine(root,revision));
        var receipt=ReadStageJson<StageReceipt>(Path.Combine(dir,"receipt.json"));
        Require(receipt.Schema==1&&receipt.Revision==revision&&receipt.Packages!=null&&receipt.Packages.Length<=128,"Invalid staging receipt.");
        var packages=receipt.Packages!;
        Require(packages.All(p=>p!=null&&ID.IsMatch(p.Id)&&Regex.IsMatch(p.Sha256,"^[0-9a-f]{64}$"))&&packages.Select(p=>p.Id).Distinct(StringComparer.Ordinal).Count()==packages.Length,"Invalid staged package identity.");
        string mods=SafeDir(Path.Combine(dir,"mods"));
        Require(Directory.GetFiles(mods).Length==0,"Unexpected staged root files.");
        var actual=Directory.GetDirectories(mods).Select(Path.GetFileName).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        Require(actual.SequenceEqual(packages.Select(p=>p.Id).OrderBy(x=>x,StringComparer.Ordinal)),"Staged package set changed.");
        foreach(var p in packages)
        {
            var inspected=Inspect(Path.Combine(mods,p.Id));
            Require(inspected.Id==p.Id&&inspected.Version==p.Version&&inspected.Sha256==p.Sha256,"Staged package changed: "+p.Id);
        }
        return receipt;
    }
    static StagePointer? ReadPointer(string root)
    {
        string path=Path.Combine(root,"current.json");
        if(!File.Exists(path))return null;
        var p=ReadStageJson<StagePointer>(path);
        Require(p.Schema==1&&RevisionId.IsMatch(p.Current)&&p.History!=null&&p.History.Length<=32&&p.History.All(RevisionId.IsMatch),"Invalid staging pointer.");
        return p;
    }
    static int StageCommand(string workspace,string profile,string action,Profile state)
    {
        var store=CreateOwnedDir(workspace,"staged"); var root=CreateOwnedDir(store,profile);
        var pointer=ReadPointer(root);
        string pointerPath=Path.Combine(root,"current.json");
        if(action=="stage")
        {
            var errors=Validate(state.Current);Require(errors.Length==0,string.Join("; ",errors));
            if(pointer!=null) VerifyStage(root,pointer.Current);
            string revision=Guid.NewGuid().ToString("N");bool published=false;
            string newPath=Path.Combine(root,revision);
            Require(!Directory.Exists(newPath)&&!File.Exists(newPath),"Staging revision already exists.");
            try{
                string dir=CreateOwnedDir(root,revision);
                string mods=CreateOwnedDir(dir,"mods");
                var packages=new List<StagedPackage>();long existing=StoreBytes(store);long bytes=existing;
                foreach(var p in state.Current.Where(p=>p.Enabled))
                {
                    string relative=Path.GetRelativePath(p.Folder,workspace);
                    Require(relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||Path.IsPathFullyQualified(relative),"Package directory must not contain the workbench workspace.");
                    string relativeToStage=Path.GetRelativePath(store,p.Folder);
                    Require(relativeToStage==".."||relativeToStage.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||Path.IsPathFullyQualified(relativeToStage),"Cannot admit a package from the staging store.");
                    string destination=CreateOwnedDir(mods,p.Id);
                    CopyPackage(p.Folder,destination,ref bytes);
                    Require(Digest(destination)==p.Sha256&&Digest(p.Folder)==p.Sha256,"Package changed during staging: "+p.Id);
                    packages.Add(new(p.Id,p.Version,p.Sha256));
                }
                var receipt=new StageReceipt(1,revision,packages.ToArray());
                WriteStageJson(Path.Combine(dir,"receipt.json"),receipt);
                VerifyStage(root,revision);
                var history=pointer==null?Array.Empty<string>():pointer.History.Append(pointer.Current).TakeLast(32).ToArray();
                var next=new StagePointer(1,revision,history);
                long nextBytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(next,Json).Length;
                long finalBytes=StoreBytes(store);
                Require(nextBytes<=StageLimit-finalBytes,"Staging metadata would exceed the storage cap.");
                WriteStageJson(pointerPath,next);published=true;
                Print(new{profile,revision,modsDirectory=mods,packageCount=packages.Count,bytes=bytes-existing,stageStoreBytes=StoreBytes(store),scope="isolated staged copy only; no server installation or mod execution"});return 0;
            }finally{
                if(!published)RemoveUnpublishedStage(root,revision);
            }
        }
        Require(pointer!=null,"No staged profile exists.");
        if(action=="stage-rollback")
        {
            Require(pointer!.History.Length>0,"No previous staged revision.");
            string previous=pointer.History[^1];
            VerifyStage(root,previous);
            pointer=new StagePointer(1,previous,pointer.History[..^1]);
            WriteStageJson(pointerPath,pointer);
        }
        if(action=="stage-assets") return PreviewAssets(root,pointer!.Current,profile);
        if(action=="export-resources") return ExportResourceBundle(workspace,root,pointer!.Current,profile);
        if(action=="verify-resources") return VerifyResourceBundle(root,pointer!.Current,profile);
        if(action=="stage-config")
        {
            var receipt=VerifyStage(root,pointer!.Current);
            string baseDir=SafeDir(Path.Combine(root,receipt.Revision));
            // This is an isolated candidate plan only, not a server configuration rewrite.
            // Default to disabled even for nonempty packages; no automatic activation by the workbench.
            var settings=new Dictionary<string,string>(StringComparer.Ordinal) {
                ["Enabled"]="false", ["ModsDirectory"]="mods", ["DataDirectory"]="moddata",
                ["ConfigDirectory"]="config", ["Profile"]=profile, ["FailurePolicy"]="Abort",
                ["CompatibilityMode"]="Strict", ["DisabledMods"]="", ["LogLevel"]="Information",
            };
            var parsed=ImlightLoaderSettings.Parse(settings,out var warnings);
            Require(warnings.Count==0&&!parsed.Enabled&&parsed.Profile==profile&&parsed.ModsDirectory=="mods"
                &&parsed.DataDirectory=="moddata"&&parsed.ConfigDirectory=="config","Loader configuration contract changed.");
            var plan=new {
                schema=1, profile, revision=receipt.Revision, baseDirectory=baseDir, settings,
                packages=receipt.Packages, scope="isolated loader plan only; disabled; not deployed or launched"
            };
            // The output contains no account, server endpoint, installation path or credentials.
            string path=Path.Combine(baseDir,"loader-plan.json");
            WriteStageJson(path,plan);
            Print(new{planPath=path,plan});return 0;
        }
        var verified=VerifyStage(root,pointer!.Current);
        Print(new{profile,revision=pointer.Current,modsDirectory=Path.Combine(root,pointer.Current,"mods"),packages=verified.Packages,scope="verified local staged copy only; not activated"});
        return 0;
    }
}
