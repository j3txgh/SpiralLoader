// SPDX-License-Identifier: AGPL-3.0-only
using SpiralLoader.Runtime.Manifest;
using SpiralLoader.Runtime.Assets;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static int MatchWadTargets(string workspace,string profile,string target,string archive)
    {
        Require(PathRules.IsSafeRelativePath(target)&&target.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"Select a declared relative WAD target.");
        target=PathRules.Normalize(target);
        Require(Path.GetFileName(archive).Equals(Path.GetFileName(target),StringComparison.OrdinalIgnoreCase),"Selected archive filename does not match the declared target.");
        string root=SafeDir(Path.Combine(workspace,"staged",profile));
        var pointer=ReadPointer(root);Require(pointer!=null,"Stage a profile first.");
        string revision=pointer!.Current;
        var plan=BuildAssetPreview(root,revision,profile);Require(plan.valid,"Resolve resource conflicts before checking targets.");
        var selected=plan.entries.Where(e=>e.kind=="Wad"&&e.target.Equals(target,StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(selected.Length>0,"No staged resources declare this archive target.");
        string Actual(PreviewEntry e)=>ClientLocaleFile.TargetForPatch(PathRules.Normalize(e.entryPath))??ClientPoiFile.TargetForPatch(PathRules.Normalize(e.entryPath))??PathRules.Normalize(e.entryPath);
        var byPath=selected.Select(Actual).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(e=>e,_=>new List<string>(2),StringComparer.OrdinalIgnoreCase);
        var info=ReadWadDirectory(archive,meta=>{
            string name=PathRules.Normalize(meta.entry);
            if(byPath.TryGetValue(name,out var list)&&list.Count<2)list.Add(name);
        });
        var entries=selected.Select(e=>{
            string path=Actual(e);var matches=byPath[path];
            string status=matches.Count switch{0=>"new-entry",1=>matches[0]==path?"exact-replacement":"case-mismatch",_=>"ambiguous"};
            return new{e.entryPath,e.modId,e.sha256,status,matchedNames=matches};
        }).ToArray();
        VerifyStage(root,revision);
        bool valid=entries.All(e=>e.status is "new-entry" or "exact-replacement");
        Print(new{schema=1,profile,revision,target,archive=info,valid,exactReplacements=entries.Count(e=>e.status=="exact-replacement"),
            newEntries=entries.Count(e=>e.status=="new-entry"),entries,scope="metadata-only comparison to selected local archive; new entries are not proven client-compatible; no payload or installation validation"});
        return valid?0:1;
    }
}
