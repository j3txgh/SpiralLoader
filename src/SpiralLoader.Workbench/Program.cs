// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpiralLoader.Api;
using SpiralLoader.Api.Manifest;
using SpiralLoader.Api.Versioning;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

record Package(string Id, string Version, string Folder, string Sha256, bool Enabled);
record Profile(int Schema, Package[] Current, Package[][] History);

static partial class Workbench
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly Regex ID = new("^[a-z][a-z0-9_-]{1,63}$", RegexOptions.CultureInvariant);
    const string Marker = "SPIRALLOADER-MOD-WORKBENCH/1";
    const long Limit = 128L * 1024 * 1024;

    static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static string SafeDir(string path)
    {
        string full = Path.GetFullPath(path);
        for (DirectoryInfo? d = new(full); d != null; d = d.Parent)
            if (d.Exists) Require((d.Attributes & FileAttributes.ReparsePoint) == 0, "Reparse-point directories are not supported.");
        Require(Directory.Exists(full), "Directory does not exist: " + full);
        return full;
    }
    static string SafeFile(string path)
    {
        SafeDir(Path.GetDirectoryName(path)!);
        Require(File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0, "Missing or linked file: " + path);
        return path;
    }
    static string ProfilePath(string root, string name)
    {
        Require(ID.IsMatch(name), "Invalid profile id.");
        return Path.Combine(root, name + ".json");
    }
    static string Digest(string folder)
    {
        folder = SafeDir(folder);
        var files = new List<string>();
        var todo = new Stack<string>(); todo.Push(folder); int count = 0;
        while(todo.Count != 0)
        {
            string dir = SafeDir(todo.Pop());
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
            {
                var attributes = File.GetAttributes(entry);
                Require((attributes & FileAttributes.ReparsePoint) == 0, "Linked package entries are not supported.");
                if ((attributes & FileAttributes.Directory) != 0) todo.Push(entry);
                else files.Add(entry);
                Require(++count <= 1024, "Package entry limit exceeded.");
            }
        }
        long bytes = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in files.OrderBy(x => Path.GetRelativePath(folder,x),StringComparer.Ordinal))
        {
            string name = Path.GetRelativePath(folder,file).Replace('\\','/');
            using var stream = File.OpenRead(SafeFile(file));
            long length = stream.Length; bytes += length; Require(bytes <= Limit, "Package byte limit exceeded.");
            byte[] hash = SHA256.HashData(stream);
            Require(stream.Length == length, "Package changed during inspection.");
            digest.AppendData(Encoding.UTF8.GetBytes(name + "\0" + length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\0"));
            digest.AppendData(hash);
        }
        return Convert.ToHexString(digest.GetHashAndReset()).ToLowerInvariant();
    }
    static ModManifest Manifest(string folder)
    {
        string path = SafeFile(Path.Combine(SafeDir(folder), "spiralmod.json"));
        Require(new FileInfo(path).Length <= 1048576, "Manifest too large.");
        var result = ManifestParser.ParseFile(path);
        Require(result.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        return result.Manifest!;
    }
    static string CheckSourceFolder(string workspace,string folder)
    {
        folder=SafeDir(folder);
        bool Outside(string parent,string child){
            string relative=Path.GetRelativePath(parent,child);
            return relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||Path.IsPathFullyQualified(relative);
        }
        Require(Outside(folder,workspace),"Package directory must not contain the workbench workspace.");
        Require(Outside(Path.Combine(workspace,"staged"),folder),"Cannot admit a package from the staging store.");
        return folder;
    }
    static Package Inspect(string folder)
    {
        folder = SafeDir(folder); var manifest = Manifest(folder);
        return new(manifest.Id, manifest.Version.ToString(), folder, Digest(folder), false);
    }
    static Profile Read(string path)
    {
        Require(new FileInfo(SafeFile(path)).Length <= 16*1024*1024, "Profile too large.");
        var state = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path), Json) ?? throw new InvalidOperationException("Invalid profile.");
        Require(state.Schema == 1 && state.Current != null && state.History != null && state.Current.Length <= 128 && state.History.Length <= 32, "Invalid profile schema.");
        foreach (var set in state.History!.Append(state.Current!))
        {
            Require(set != null && set.Length <= 128 && set.All(p => p != null && ID.IsMatch(p.Id) && Path.IsPathFullyQualified(p.Folder) && Regex.IsMatch(p.Sha256,"^[0-9a-f]{64}$")), "Invalid package record.");
            Require(set!.Select(p=>p.Id).Distinct(StringComparer.Ordinal).Count()==set!.Length,"Duplicate profile ids.");
        }
        return state;
    }
    static void Write(string path, Profile profile)
    {
        if(File.Exists(path)) SafeFile(path);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using(var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(f,profile,Json); f.Flush(true);
        }
        File.Move(temp,path,true);
    }
    static Profile Change(Profile current, Package[] next) =>
        new(1, next, current.History.Append(current.Current).TakeLast(32).ToArray());
    static string[] Validate(Package[] packages)
    {
        var mods = new Dictionary<string,ModManifest>(StringComparer.Ordinal);
        var errors = new List<string>();
        foreach(var p in packages.Where(p=>p.Enabled))
        {
            var actual=Inspect(p.Folder);
            Require(actual.Id==p.Id && actual.Version==p.Version && actual.Sha256==p.Sha256, "Package has changed: " + p.Id + "; remove/re-add to review new bytes.");
            var m=Manifest(p.Folder); Require(p.Id is not ("spiralloader" or "imlight" or "dotnet"),"Reserved mod id."); mods.Add(p.Id,m);
            if(m.Compatibility.ImlightCommits.Count>0 || m.Compatibility.ClientRevisions.Count>0)
                errors.Add(p.Id+": build-specific pins require a verified target; headless plan cannot satisfy them.");
            Require(m.GetEntrypoints("server").Count>0 || (m.Assemblies.Count==0 && m.Entrypoints.Values.All(v=>v.Count==0) && m.Assets.Count>0),"No documented server entrypoint or data-only assets for " + p.Id);
            foreach(var asset in m.Assets) SafeDir(Path.Combine(p.Folder,asset.Source));
            foreach(var assembly in m.Assemblies)
            {
                string path=Path.GetFullPath(Path.Combine(p.Folder,assembly));
                Require(path.StartsWith(p.Folder.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal),"Assembly outside package.");
                SafeFile(path);
            }
        }
        var versions=mods.ToDictionary(x=>x.Key,x=>x.Value.Version,StringComparer.Ordinal);
        versions.TryAdd("spiralloader",SpiralLoaderInfo.ApiVersion);
        versions.TryAdd("dotnet",SemanticVersion.Parse(Environment.Version.ToString(3)));
        foreach(var m in mods.Values)
        {
            foreach(var dep in m.Depends)
                if(!versions.TryGetValue(dep.ModId,out var v) || !dep.Range.IsSatisfiedBy(v)) errors.Add(m.Id+": unsatisfied "+dep);
            foreach(var dep in m.Breaks)
                if(versions.TryGetValue(dep.ModId,out var v) && dep.Range.IsSatisfiedBy(v)) errors.Add(m.Id+": incompatible "+dep);
        }
        var done=new HashSet<string>();var active=new HashSet<string>();
        void Visit(string id)
        {
            if(done.Contains(id))return;
            if(!active.Add(id)){errors.Add("Dependency cycle: "+id);return;}
            foreach(var dep in mods[id].Depends) if(mods.ContainsKey(dep.ModId)) Visit(dep.ModId);
            active.Remove(id);done.Add(id);
        }
        foreach(var id in mods.Keys)Visit(id);
        return errors.Distinct().ToArray();
    }
    static Package RefreshPackage(string workspace,Package old) { var candidate=Inspect(CheckSourceFolder(workspace,old.Folder)); Require(candidate.Id==old.Id,"Package id changed; remove/add a new package."); return candidate; }
    static void Print(object obj)=>Console.WriteLine(JsonSerializer.Serialize(obj,Json));
    public static int Main(string[] args)
    {
        try
        {
            Require(args.Length>=2,"Usage: SpiralLoader.Workbench <workspace> init|list|workspace-status|list-authored|list-authored-resources <id>|list-resource-versions <id> <entry>|replace-original-resource <id> <source> <entry> <expected-sha>|restore-original-resource <id> <entry> <expected-sha> <backup-sha>|package-authored <id>|verify-authored-package <id>|import-authored-package <absolute-zip>|read-authored <id>|edit-authored <id> <version> <name> <description> [expected-hash]|create-resource <id> <archive>|add-original-resource <id> <absolute-file> <entry>|add-client-locale-record <id> <absolute-original-json> <locale-entry>|add-client-poi-marker <id> <absolute-original-json> <poi-entry>|pin-client-resource <id> <absolute-base-wad> <base-sha256> <contribution>|convert-original-png <id> <absolute-png> <dds-entry> [mipmaps] [bgra8|bc1|bc2|bc3]|inspect-client-poi <local-base-wad> <base-sha256> <entry> [offset]|inspect-client-locale <local-base-wad> <base-sha256> <entry> [id-filter] [offset]|inspect-client-sound <local-base-wad> <base-sha256> <entry>|build-original-poi <id> <absolute-original-json> <new-entry.poi>|build-original-bcd <id> <absolute-original-json> <new-entry.bcd>|convert-client-wav <id> <absolute-original-wav> <local-base-wad> <base-sha256> <entry> [exact|pad|trim]|inspect-client-texture <local-base-wad> <base-sha256> <entry>|convert-client-png <id> <absolute-png> <local-base-wad> <base-sha256> <entry>|inspect-wad <absolute-file> [search] [offset]|discover <folder>|create <profile>|show <profile>|add <profile> <modfolder>|add-authored <profile> <id>|enable|disable|refresh|remove <profile> <modid>|rollback <profile>|plan|stage|stage-status|stage-diff|stage-rollback|stage-config|stage-assets|export-resources|verify-resources <profile>|inspect-original <profile> <target> <entry> [expected-revision]|match-wad <profile> <target> <absolute-file>|record-wad-reference|verify-wad-reference <profile> <target> <absolute-file> [expected-revision]|build-wad|verify-wad <profile> <target> [expected-revision]|check-client-pack <profile> <revision> <target> <absolute-base> <base-sha256> [...]|build-client-pack <profile> <revision> <target> <absolute-base> <base-sha256> [...] [--expected-receipt <sha256>]|verify-client-pack <profile> <revision> <receipt-sha256>|build-client-resources <profile> <target> <local-base-wad> <base-sha256> [expected-revision]|build-client-textures <profile> <target> <local-base-wad> <base-sha256> [expected-revision]");
            string root=Path.GetFullPath(args[0]), cmd=args[1];
            if(cmd=="init")
            {
                Require(args.Length==2 && !Directory.Exists(root) && !File.Exists(root),"Init requires a new workspace directory.");
                SafeDir(Path.GetDirectoryName(root)!);Directory.CreateDirectory(root);
                File.WriteAllText(Path.Combine(root,".spiralloader-workbench"),Marker);
                Print(new{workspace=root,scope="local profile metadata only"});return 0;
            }
            SafeDir(root);Require(File.ReadAllText(SafeFile(Path.Combine(root,".spiralloader-workbench")))==Marker,"Not an SpiralLoader workbench.");
            string lockfile=Path.Combine(root,".lock");if(File.Exists(lockfile))SafeFile(lockfile);
            using var guard=new FileStream(lockfile,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            if(cmd=="list"){Require(args.Length==2,"list takes no arguments");Print(Directory.GetFiles(root,"*.json").Select(Path.GetFileNameWithoutExtension).Order().ToArray());return 0;}
            if(cmd=="list-resource-versions"){Require(args.Length==4,"Choose an authored pack and entry.");return ListResourceVersions(root,args[2],args[3]);}
            if(cmd=="replace-original-resource"){Require(args.Length==6,"Choose pack, original file, entry and current SHA.");return ReplaceOriginalResource(root,args[2],args[3],args[4],args[5],null);}
            if(cmd=="restore-original-resource"){Require(args.Length==6,"Choose pack, entry, current SHA and backup SHA.");return ReplaceOriginalResource(root,args[2],"",args[3],args[4],args[5]);}
            if(cmd=="list-authored-resources"){Require(args.Length==3,"Choose an authored pack id.");return ListAuthoredResources(root,args[2]);}
            if(cmd=="import-authored-package"){Require(args.Length==3,"Select a local data-only pack ZIP.");return ImportAuthoredPackage(root,args[2]);}
            if(cmd is "package-authored" or "verify-authored-package"){Require(args.Length==3,"Select an authored pack id.");return PackageAuthored(root,args[2],cmd=="verify-authored-package");}
            if(cmd=="read-authored"){Require(args.Length==3,"read-authored requires an authored pack id.");return ReadAuthoredMetadata(root,args[2]);}
            if(cmd=="edit-authored"){Require(args.Length is 6 or 7,"edit-authored requires a pack id, version, name and description.");return EditAuthoredMetadata(root,args[2],args[3],args[4],args[5],args.Length==7?args[6]:null);}
            if(cmd=="workspace-status"){Require(args.Length==2,"workspace-status takes no arguments.");return WorkspaceStatus(root);}
            if(cmd=="list-authored"){Require(args.Length==2,"list-authored takes no arguments.");return ListAuthoredPacks(root);}
            if(cmd=="inspect-wad"){Require(args.Length is >=3 and <=5,"inspect-wad requires a local file and optional search/page offset.");int skip=0;Require(args.Length<5||int.TryParse(args[4],out skip),"Invalid page offset.");return InspectWad(args[2],args.Length>=4?args[3]:"",skip);}
            if(cmd=="inspect-client-poi"){Require(args.Length is 5 or 6,"Choose local WAD, exact SHA and POI entry.");int skip=0;Require(args.Length==5||int.TryParse(args[5],out skip),"Invalid page offset.");return InspectClientPoi(args[2],args[3],args[4],skip);}
            if(cmd=="inspect-client-locale"){Require(args.Length is >=5 and <=7,"Select a local WAD, exact SHA-256, locale entry and optional id filter/offset.");int skip=0;Require(args.Length<7||int.TryParse(args[6],out skip),"Invalid locale page offset.");return InspectClientLocale(args[2],args[3],args[4],args.Length>=6?args[5]:"",skip);}
            if(cmd=="build-original-poi"){Require(args.Length==5,"Choose authored pack, original marker JSON and new POI entry.");return BuildOriginalPoi(root,args[2],args[3],args[4]);}
            if(cmd=="build-original-bcd"){Require(args.Length==5,"Choose authored pack, original geometry JSON and new BCD entry.");return BuildOriginalBcd(root,args[2],args[3],args[4]);}
            if(cmd=="convert-client-wav"){Require(args.Length is 7 or 8,"Select pack, original PCM WAV, local base WAD, exact SHA, entry and optional fit mode.");return ConvertClientWav(root,args[2],args[3],args[4],args[5],args[6],args.Length==8?args[7]:"exact");}
            if(cmd=="inspect-client-sound"){Require(args.Length==5,"Select a local WAD, exact SHA-256 and WAV entry.");return InspectClientSound(args[2],args[3],args[4]);}
            if(cmd=="inspect-client-texture"){Require(args.Length==5,"Select a local WAD, exact SHA-256 and DDS entry.");return InspectClientTexture(args[2],args[3],args[4]);}
            if(cmd=="convert-client-png"){Require(args.Length==7,"Select a pack, original PNG, local WAD, exact SHA-256 and DDS entry.");return ConvertClientPng(root,args[2],args[3],args[4],args[5],args[6]);}
            if(cmd=="convert-original-png"){
                Require(args.Length is >=5 and <=7,"Select a pack, original PNG, new DDS entry, optional mipmaps and format.");
                var options=args.Skip(5).ToArray();var formats=options.Where(x=>x is "bgra8" or "bc1" or "bc2" or "bc3").ToArray();
                Require(options.Distinct(StringComparer.Ordinal).Count()==options.Length&&formats.Length<=1&&options.All(x=>x is "mipmaps" or "bgra8" or "bc1" or "bc2" or "bc3"),"Invalid DDS conversion options.");
                return ConvertOriginalPng(root,args[2],args[3],args[4],options.Contains("mipmaps"),formats.SingleOrDefault()??"bgra8");
            }
            if(cmd=="pin-client-resource"){Require(args.Length==6,"Select authored pack, local base WAD, exact base SHA and contribution entry.");return PinClientResource(root,args[2],args[3],args[4],args[5]);}
            if(cmd is "add-client-locale-record" or "add-client-poi-marker"){Require(args.Length==5,"Choose pack id, original single-record JSON and exact local entry.");return AddClientRecord(root,args[2],args[3],args[4],cmd=="add-client-poi-marker");}
            if(cmd=="add-original-resource"){Require(args.Length==5,"Choose a pack id, original source and relative entry.");return AddOriginalResource(root,args[2],args[3],args[4]);}
            if(cmd=="create-resource"){Require(args.Length==4,"create-resource requires pack id and archive target.");return CreateResourcePack(root,args[2],args[3]);}
            if(cmd=="discover")
            {
                Require(args.Length==3,"discover requires a mods directory");
                var folders=Directory.GetDirectories(SafeDir(args[2])).Where(x=>File.Exists(Path.Combine(x,"spiralmod.json"))).Order();
                Print(folders.Select(Inspect).ToArray());return 0;
            }
            Require(args.Length>=3,"Profile required.");
            string path=ProfilePath(root,args[2]);
            if(cmd=="create")
            {
                Require(args.Length==3 && !File.Exists(path),"Profile already exists or invalid arguments.");
                Write(path,new(1,[],[]));Print(new{profile=args[2],created=true});return 0;
            }
            var state=Read(path);
            if(cmd is "build-wad" or "verify-wad"){Require(args.Length is 4 or 5,"WAD export requires a profile, declared target and optional expected revision.");return OriginalWad(root,args[2],args[3],cmd=="verify-wad",args.Length==5?args[4]:null);}
            if(cmd is "build-client-pack" or "check-client-pack"){Require(args.Length>=7,"Select profile, exact revision and target/base/SHA triples.");return BuildClientPack(root,args[2],args[3],args[4..],cmd=="check-client-pack");}
            if(cmd=="verify-client-pack"){Require(args.Length==5,"Select profile, exact revision and receipt SHA.");return VerifyClientPack(root,args[2],args[3],args[4]);}
            if(cmd is "build-client-textures" or "build-client-resources"){Require(args.Length is 6 or 7,"Choose staged profile, target, local base WAD, exact base SHA-256 and optional stage revision.");return BuildClientTextures(root,args[2],args[3],args[4],args[5],args.Length==7?args[6]:null,cmd=="build-client-resources");}
            if(cmd=="inspect-original"){Require(args.Length is 5 or 6,"Select a profile and exact target/entry.");return InspectOriginalResource(root,args[2],args[3],args[4],args.Length==6?args[5]:null);}
            if(cmd is "record-wad-reference" or "verify-wad-reference"){Require(args.Length is 5 or 6,"Select a profile, target and local archive.");return CheckWadReference(root,args[2],args[3],args[4],cmd=="verify-wad-reference",args.Length==6?args[5]:null);}
            if(cmd=="match-wad"){Require(args.Length==5,"match-wad requires a profile, target and local archive.");return MatchWadTargets(root,args[2],args[3],args[4]);}
            if(cmd is "stage" or "stage-status" or "stage-rollback" or "stage-config" or "stage-assets" or "export-resources" or "verify-resources"){Require(args.Length==3,"Staging takes one profile.");return StageCommand(root,args[2],cmd,state); }
            if(cmd=="stage-diff"){Require(args.Length==3,"Select one profile.");return CompareStage(root,args[2],state);}
            if(cmd=="show"){Require(args.Length==3,"show takes one profile");Print(state);return 0;}
            if(cmd=="rollback")
            {
                Require(args.Length==3 && state.History.Length>0,"Nothing to roll back.");
                Write(path,new(1,state.History[^1],state.History[..^1]));Print(new{profile=args[2],rolledBack=true});return 0;
            }
            if(cmd=="plan")
            {
                Require(args.Length==3,"plan takes one profile");
                var errors=Validate(state.Current);
                Print(new{profile=args[2],valid=errors.Length==0,errors,enabled=state.Current.Where(p=>p.Enabled),scope="headless preflight only; no mod code executed, no server installation or WGC launch; empty hostArgs means DO NOT invoke host",hostArgs=errors.Length==0 && state.Current.Any(p=>p.Enabled)?state.Current.Where(p=>p.Enabled).SelectMany(p=>new[]{"--mod",p.Folder}).ToArray():Array.Empty<string>()});return errors.Length==0?0:1;
            }
            Require(args.Length==4,"Command requires profile and mod folder or id.");
            Package[] next;
            if(cmd is "add" or "add-authored")
            {
                var p=Inspect(CheckSourceFolder(root,cmd=="add-authored"?AuthoredPackPath(root,args[3]):args[3]));Require(!state.Current.Any(x=>x.Id==p.Id)&&state.Current.Length<128,"Duplicate mod id or package limit.");
                Require(p.Id is not ("spiralloader" or "imlight" or "dotnet"),"Reserved mod id.");
                next=state.Current.Append(p).ToArray();
            }
            else
            {
                Require(state.Current.Any(x=>x.Id==args[3]),"Unknown mod.");
                next=cmd switch{
                    "enable"=>state.Current.Select(p=>p.Id==args[3]?p with{Enabled=true}:p).ToArray(),
                    "disable"=>state.Current.Select(p=>p.Id==args[3]?p with{Enabled=false}:p).ToArray(),
                    "refresh"=>state.Current.Select(p=>p.Id==args[3]?RefreshPackage(root,p):p).ToArray(),
                    "remove"=>state.Current.Where(p=>p.Id!=args[3]).ToArray(),
                    _=>throw new InvalidOperationException("Unknown command.")};
            }
            var problems=Validate(next);Require(problems.Length==0,string.Join("; ",problems));
            Write(path,Change(state,next));Print(new{profile=args[2],updated=true,current=next});return 0;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException or NotSupportedException or OverflowException)
        {Console.Error.WriteLine(e.Message);return 1;}
    }
}
