// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record ClientPackArchive(string Target, string File, ClientTextureReceipt Receipt);
    record ClientPackReceipt(int Schema, string Profile, string Revision, ClientPackArchive[] Archives);
    const string ClientPackFolder = "client-resource-pack";
    static string HashFile(string path)
    {
        using var file = File.OpenRead(SafeFile(path));
        return Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
    }
    static string PackArchiveName(string target) => "archive-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant()+".wad";
    static string[] PackTargets(ResourcePreview plan)
    {
        Require(plan.valid && plan.entries.Length > 0 && plan.entries.All(e => e.kind == "Wad"),
            "A complete client resource pack requires only conflict-free WAD contributions.");
        var targets = plan.entries.Select(e=>e.target).Distinct(StringComparer.Ordinal).OrderBy(t=>t,StringComparer.Ordinal).ToArray();
        Require(targets.Length <= 16 && targets.Distinct(StringComparer.OrdinalIgnoreCase).Count()==targets.Length
            && targets.All(t=>PathRules.IsSafeRelativePath(t)&&t.EndsWith(".wad",StringComparison.OrdinalIgnoreCase)),
            "Invalid or ambiguous archive target set.");
        return targets;
    }
    static int BuildClientPack(string workspace, string profile, string expectedRevision, string[] args,bool preflightOnly=false)
    {
        string? expectedReceipt=null;
        if(!preflightOnly&&args.Length>=5&&args[^2]=="--expected-receipt")
        {
            expectedReceipt=args[^1];
            Require(Regex.IsMatch(expectedReceipt,"^[0-9a-f]{64}$"),"Invalid projected receipt SHA.");
            args=args[..^2];
        }
        Require(args.Length is >=3 and <=48 && args.Length%3==0, "Supply target, absolute local archive and base SHA-256 for every WAD.");
        string root = SafeDir(Path.Combine(workspace,"staged",profile));
        var pointer=ReadPointer(root);
        Require(pointer!=null && pointer.Current==expectedRevision,"Stage changed; review dependencies again.");
        var plan=BuildAssetPreview(root,expectedRevision,profile);
        var targets=PackTargets(plan);
        var inputs=new Dictionary<string,(string Archive,string Sha)>(StringComparer.Ordinal);
        for(int i=0;i<args.Length;i+=3)
        {
            string target=PathRules.Normalize(args[i]), archive=args[i+1], sha=args[i+2];
            Require(targets.Contains(target,StringComparer.Ordinal)&&Path.IsPathFullyQualified(archive)
                && Path.GetFileName(archive).Equals(Path.GetFileName(target),StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(sha,"^[0-9a-f]{64}$")&&inputs.TryAdd(target,(SafeFile(archive),sha)),
                "Unknown or duplicate target, mismatched archive filename, or invalid base SHA.");
        }
        Require(inputs.Count==targets.Length,"Every staged WAD needs an explicit pinned local base archive.");
        string stage=SafeDir(Path.Combine(root,expectedRevision)), destination=Path.Combine(stage,ClientPackFolder);
        Require(!Directory.Exists(destination)&&!File.Exists(destination),"A complete pack already exists for this stage.");
        string staging=SafeDir(Path.Combine(workspace,"staged"));
        long remaining=StageLimit-StoreBytes(staging);
        Require(inputs.Values.Sum(v=>new FileInfo(v.Archive).Length)<=remaining,"Not enough stage storage for all base archives.");
        if(preflightOnly)
        {
            var projected=new List<ClientPackArchive>();
            long cap=remaining;
            foreach(string target in targets)
            {
                var (_,pinned,replacements)=PrepareClientTarget(plan,stage,profile,expectedRevision,target,true);
                var input=inputs[target];
                using var source=File.OpenRead(input.Archive);
                var directory=ReadWadDirectory(input.Archive,_=>{});
                Require(directory==pinned.directory&&directory.ambiguousNames==0,"Base archive directory differs from reviewed reference: "+target);
                var receipt=ClientTextureArchive.PreflightResources(source,input.Sha,replacements,true,remaining);
                remaining-=receipt.Bytes;
                projected.Add(new(target,PackArchiveName(target),receipt));
            }
            var manifest=new ClientPackReceipt(1,profile,expectedRevision,projected.ToArray());
            var bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Json);
            Require(bytes.Length<=1024*1024&&bytes.Length<=remaining,"Projected receipt exceeds stage storage.");
            VerifyStage(root,expectedRevision);
            Require(ReadPointer(root)?.Current==expectedRevision,"Stage changed during preflight.");
            foreach(var pair in inputs)Require(HashFile(pair.Value.Archive)==pair.Value.Sha,"Base changed during preflight: "+pair.Key);
            Require(StoreBytes(staging)==StageLimit-cap,"Stage storage changed during preflight.");
            Print(new{valid=true,profile,revision=expectedRevision,projected=true,projectedBytes=cap-remaining+bytes.Length,
                stageAvailableBytes=cap,receiptSha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),archives=projected,
                scope="Read-only projected pack hashes and exact receipt/storage size; no archive or receipt written, no installation or native acceptance."});
            return 0;
        }
        string temp=Path.Combine(stage,ClientPackFolder+"-"+Guid.NewGuid().ToString("N")+".tmp");
        Require(!Directory.Exists(temp)&&!File.Exists(temp),"Unexpected temporary pack path.");
        Directory.CreateDirectory(temp);
        var built=new List<ClientPackArchive>();
        try
        {
            foreach(string target in targets)
            {
                var (_, pinned, replacements)=PrepareClientTarget(plan,stage,profile,expectedRevision,target,true);
                var input=inputs[target];
                string name=PackArchiveName(target);
                using var source=File.OpenRead(input.Archive);
                var directory=ReadWadDirectory(input.Archive,_=>{});
                Require(directory==pinned.directory && directory.ambiguousNames==0,"Base archive directory differs from reviewed reference: "+target);
                using var output=new FileStream(Path.Combine(temp,name),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                var receipt=ClientTextureArchive.BuildResources(source,output,input.Sha,replacements,true,remaining);
                output.Flush(true);
                remaining-=receipt.Bytes;
                built.Add(new(target,name,receipt));
            }
            var manifest=new ClientPackReceipt(1,profile,expectedRevision,built.ToArray());
            var bytes=JsonSerializer.SerializeToUtf8Bytes(manifest,Json);
            Require(bytes.Length<=1024*1024 && bytes.Length<=remaining,"Pack receipt exceeds stage storage.");
            string receiptPath=Path.Combine(temp,"receipt.json");
            using(var file=new FileStream(receiptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {file.Write(bytes);file.Flush(true);}
            string receiptSha=HashFile(receiptPath);
            Require(expectedReceipt==null||receiptSha==expectedReceipt,"Built pack differs from the reviewed projected receipt.");
            CheckClientPack(plan,temp,receiptSha);
            VerifyStage(root,expectedRevision);
            Require(ReadPointer(root)?.Current==expectedRevision,"Stage changed before publication.");
            foreach(var pair in inputs)
                Require(HashFile(pair.Value.Archive)==pair.Value.Sha,"Local base changed during pack build: "+pair.Key);
            StoreBytes(staging);
            Directory.Move(temp,destination);
            Print(new{valid=true,profile,revision=expectedRevision,packPath=destination,receiptSha256=receiptSha,
                archives=built,scope="Complete local BYOD archive pack; no game installation, distribution or in-game compatibility claim."});
            return 0;
        }
        finally
        {
            if(Directory.Exists(temp))
            {
                // Only files in this invocation's uniquely created temporary directory.
                foreach(string file in Directory.EnumerateFiles(SafeDir(temp)))File.Delete(SafeFile(file));
                Directory.Delete(temp,false);
            }
        }
    }
    static void CheckClientPack(ResourcePreview plan,string folder,string expectedReceiptSha)
    {
        folder=SafeDir(folder);
        string receipt=Path.Combine(folder,"receipt.json");
        Require(Regex.IsMatch(expectedReceiptSha,"^[0-9a-f]{64}$")&&HashFile(receipt)==expectedReceiptSha,"Pack receipt SHA mismatch.");
        var doc=ReadStageJson<ClientPackReceipt>(receipt);
        var targets=PackTargets(plan);
        Require(doc.Schema==1&&doc.Profile==plan.profile&&doc.Revision==plan.revision&&doc.Archives!=null
            && doc.Archives.Select(a=>a.Target).SequenceEqual(targets),"Pack receipt target or stage mismatch.");
        var expected=new HashSet<string>(StringComparer.Ordinal){"receipt.json"};
        foreach(var archive in doc.Archives!)
        {
            Require(archive.File==PackArchiveName(archive.Target)&&expected.Add(archive.File),"Invalid pack archive name.");
            string path=SafeFile(Path.Combine(folder,archive.File));
            Require(new FileInfo(path).Length==archive.Receipt.Bytes&&HashFile(path)==archive.Receipt.OutputSha256,
                "Output archive differs from the recorded build: "+archive.Target);
            var entries=plan.entries.Where(e=>e.target==archive.Target)
                .Select(e=>ClientLocaleFile.TargetForPatch(e.entryPath)??ClientPoiFile.TargetForPatch(e.entryPath)??e.entryPath).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            Require(archive.Receipt.Changes.Select(c=>c.Entry).OrderBy(x=>x,StringComparer.Ordinal).SequenceEqual(entries),
                "Pack receipt does not cover all staged resource contributions.");
            foreach(var item in plan.entries.Where(e=>e.target==archive.Target&&e.expectedOriginalSha256!=null))
            {
                string actual=ClientLocaleFile.TargetForPatch(item.entryPath)??ClientPoiFile.TargetForPatch(item.entryPath)??item.entryPath;
                Require(archive.Receipt.Changes.Single(c=>c.Entry==actual).OriginalSha256==item.expectedOriginalSha256,
                    "Pack receipt does not match the mod's reviewed original entry hash.");
            }
        }
        Require(Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(expected)
            && !Directory.EnumerateDirectories(folder).Any(),"Unexpected files in complete client pack.");
    }
    static int VerifyClientPack(string workspace,string profile,string revision,string receiptSha)
    {
        string root=SafeDir(Path.Combine(workspace,"staged",profile));
        Require(ReadPointer(root)?.Current==revision,"Stage changed; verify only the current staged pack.");
        var plan=BuildAssetPreview(root,revision,profile);
        string folder=SafeDir(Path.Combine(root,revision,ClientPackFolder));
        CheckClientPack(plan,folder,receiptSha);
        VerifyStage(root,revision);
        Print(new{valid=true,profile,revision,packPath=folder,receiptSha256=receiptSha,
            scope="Matches reviewed pack receipt and staged contributions; no game launch or installation."});
        return 0;
    }
}
