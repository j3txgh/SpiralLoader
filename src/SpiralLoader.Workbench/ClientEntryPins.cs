// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;
using System.Text.RegularExpressions;
using SpiralLoader.Api.Manifest;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    const string ClientPinFile="client-target-pins.json";
    record ClientEntryPin(string archive,string contribution,string originalSha256);
    record ClientEntryPins(int schema,ClientEntryPin[] entries);

    static string? SupportedClientTarget(string contribution)
        => ClientLocaleFile.TargetForPatch(contribution) ?? ClientPoiFile.TargetForPatch(contribution) ??
           (contribution.EndsWith(".dds",StringComparison.OrdinalIgnoreCase)||contribution.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)?contribution:null);

    static Dictionary<(string Archive,string Contribution),string> ReadClientPins(string folder,ModManifest manifest)
    {
        folder=SafeDir(folder);
        var candidates=Directory.EnumerateFileSystemEntries(folder).Where(p=>Path.GetFileName(p).Equals(ClientPinFile,StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(candidates.Length<=1&&(candidates.Length==0||Path.GetFileName(candidates[0])==ClientPinFile),"Ambiguous client target pin filename.");
        string path=Path.Combine(folder,ClientPinFile);
        var pins=new Dictionary<(string,string),string>();
        Require(!Directory.Exists(path),"Client target pins must be a file.");
        if(!File.Exists(path))return pins;
        path=SafeFile(path);
        Require(new FileInfo(path).Length is >0 and <=1024*1024,"Client target pin metadata exceeds bounds.");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(path),new JsonDocumentOptions{MaxDepth=8});
        void Fields(JsonElement value,params string[] wanted)
        {
            Require(value.ValueKind==JsonValueKind.Object,"Expected client pin object.");
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var prop in value.EnumerateObject())Require(names.Add(prop.Name)&&wanted.Contains(prop.Name,StringComparer.Ordinal),"Unknown or duplicate client pin field.");
            Require(names.SetEquals(wanted),"Missing client pin field.");
        }
        Fields(doc.RootElement,"schema","entries");
        var schema=doc.RootElement.GetProperty("schema");
        Require(schema.ValueKind==JsonValueKind.Number&&schema.TryGetInt32(out int version)&&version==1,"Unsupported client pin schema.");
        var list=doc.RootElement.GetProperty("entries");
        Require(list.ValueKind==JsonValueKind.Array&&list.GetArrayLength() is >0 and <=128,"Expected up to 128 client target pins.");
        var folded=new HashSet<(string,string)>();
        foreach(var p in list.EnumerateArray())
        {
            Fields(p,"archive","contribution","originalSha256");
            Require(p.EnumerateObject().All(x=>x.Value.ValueKind==JsonValueKind.String),"Client pin fields must be strings.");
            string archive=p.GetProperty("archive").GetString()!,entry=p.GetProperty("contribution").GetString()!,hash=p.GetProperty("originalSha256").GetString()!;
            PortableResourceParts(entry);
            Require(PathRules.IsSafeRelativePath(archive)&&archive==PathRules.Normalize(archive)&&archive.EndsWith(".wad",StringComparison.OrdinalIgnoreCase)
                &&entry==PathRules.Normalize(entry)&&SupportedClientTarget(entry)!=null&&Regex.IsMatch(hash,"^[0-9a-f]{64}$"),"Invalid client target pin.");
            var declarations=manifest.Assets.Where(d=>d.Kind==AssetKind.Wad&&d.Target==archive).ToArray();
            int found=0;
            foreach(var d in declarations)
            {
                string dir=SafeDir(Path.Combine(folder,d.Source));
                // Resolve exact case on all hosts; a hash pin cannot silently bind a differently named file.
                string current=dir;
                foreach(string part in entry.Split('/'))
                {
                    var matches=Directory.Exists(current)?Directory.EnumerateFileSystemEntries(SafeDir(current))
                        .Where(x=>Path.GetFileName(x)==part).Take(2).ToArray():[];
                    if(matches.Length!=1){current="";break;}
                    current=matches[0];
                }
                if(current!=""&&File.Exists(current)){SafeFile(current);found++;}
            }
            Require(found==1&&folded.Add((archive.ToUpperInvariant(),entry.ToUpperInvariant()))&&pins.TryAdd((archive,entry),hash),
                "Client pin must name one unique declared resource contribution.");
        }
        return pins;
    }

    static int PinClientResource(string workspace,string id,string archive,string baseSha,string contribution)
    {
        string folder=AuthoredPackPath(workspace,id);
        var manifest=Manifest(folder);
        string targetArchive=manifest.Assets[0].Target;
        contribution=string.Join('/',PortableResourceParts(contribution));
        string? entry=SupportedClientTarget(contribution);
        Require(entry!=null&&Path.IsPathFullyQualified(archive)&&Path.GetFileName(archive).Equals(Path.GetFileName(targetArchive),StringComparison.OrdinalIgnoreCase),
            "Choose an existing supported contribution and explicit matching local base WAD.");
        var pins=ReadClientPins(folder,manifest);
        Require(pins.Count<128&&!pins.ContainsKey((targetArchive,contribution)),"A pin already exists or the pack pin limit is reached.");
        string resource=Path.Combine(SafeDir(Path.Combine(folder,"assets")),contribution);
        SafeFile(resource);
        // Verify path case now too, rather than writing metadata that cannot be used.
        string current=Path.Combine(folder,"assets");
        foreach(string part in contribution.Split('/'))
        {
            var exact=Directory.EnumerateFileSystemEntries(SafeDir(current)).SingleOrDefault(x=>Path.GetFileName(x)==part);
            Require(exact!=null,"Contribution path must match exact case.");
            current=exact!;
        }
        SafeFile(current);
        var oldDigest=Inspect(folder).Sha256;
        using var source=File.OpenRead(SafeFile(archive));
        string hash=entry!.EndsWith(".dds",StringComparison.OrdinalIgnoreCase)?ClientTextureArchive.Inspect(source,baseSha,entry).TextureSha256:
            entry.EndsWith(".wav",StringComparison.OrdinalIgnoreCase)?ClientTextureArchive.InspectSound(source,baseSha,entry).SoundSha256:
            entry.EndsWith(".poi",StringComparison.Ordinal)?ClientTextureArchive.InspectPoi(source,baseSha,entry,0).PoiSha256:
            ClientTextureArchive.InspectLocale(source,baseSha,entry,"",0).LocaleSha256;
        Require(Inspect(folder).Sha256==oldDigest,"Authored pack changed during review.");
        pins.Add((targetArchive,contribution),hash);
        var value=new ClientEntryPins(1,pins.OrderBy(p=>p.Key.Archive,StringComparer.Ordinal).ThenBy(p=>p.Key.Contribution,StringComparer.Ordinal)
            .Select(p=>new ClientEntryPin(p.Key.Archive,p.Key.Contribution,p.Value)).ToArray());
        string file=Path.Combine(folder,ClientPinFile);
        var files=AuthoredFiles(folder,requireResources:false);
        long metadata=JsonSerializer.SerializeToUtf8Bytes(value,Json).Length;
        Require(files.Where(f=>f.name!=ClientPinFile).Sum(f=>f.bytes)+metadata<=Limit
            &&metadata<=1024*1024&&(File.Exists(file)||Directory.EnumerateFileSystemEntries(folder,"*",SearchOption.AllDirectories).Count()<1024),"Client pin storage cap would be exceeded.");
        WriteStageJson(file,value);
        Require(ReadClientPins(folder,manifest).TryGetValue((targetArchive,contribution),out var saved)&&saved==hash,"Client pin readback failed.");
        Print(new{pinned=true,id,archive=targetArchive,contribution,entry,originalSha256=hash,
            scope="Original entry SHA metadata only. Refresh and re-enable the reviewed authored pack before staging."});
        return 0;
    }
}
