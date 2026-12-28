// SPDX-License-Identifier: AGPL-3.0-only
namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record StageDifference(string id,string state,bool enabled,string? profileVersion,string? stagedVersion,string? profileSha256,string? stagedSha256,string sourceStatus,string detail);
    static int CompareStage(string workspace,string profile,Profile state)
    {
        string root=Path.Combine(workspace,"staged",profile);
        StagePointer? pointer=null;StageReceipt? receipt=null;
        if(Directory.Exists(root)){
            root=SafeDir(root);pointer=ReadPointer(root);
            if(pointer!=null)receipt=VerifyStage(root,pointer.Current);
        }
        var staged=(receipt?.Packages??[]).ToDictionary(p=>p.Id,StringComparer.Ordinal);
        var current=state.Current.ToDictionary(p=>p.Id,StringComparer.Ordinal);
        var ids=staged.Keys.Concat(current.Keys).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal);
        var rows=ids.Select(id=>{
            current.TryGetValue(id,out var p);staged.TryGetValue(id,out var prior);
            string relation=p==null?"removed":!p.Enabled?(prior==null?"disabled":"disabled-since-stage"):
                prior==null?"new":p.Version==prior.Version&&p.Sha256==prior.Sha256?"unchanged":"changed";
            string sourceStatus="not-checked",detail="";
            if(p?.Enabled==true){
                try{
                    var actual=Inspect(CheckSourceFolder(workspace,p.Folder));
                    sourceStatus=actual.Id==p.Id&&actual.Version==p.Version&&actual.Sha256==p.Sha256?"reviewed":"changed";
                    if(sourceStatus=="changed")detail="Source bytes changed; review edits before staging.";
                }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException){
                    sourceStatus="unavailable";detail=e.Message;
                }
            }
            return new StageDifference(id,relation,p?.Enabled==true,p?.Version,prior?.Version,p?.Sha256,prior?.Sha256,sourceStatus,detail);
        }).ToArray();
        bool sourceReady=rows.All(r=>!r.enabled||r.sourceStatus=="reviewed");
        bool matchesStage=receipt!=null&&rows.All(r=>r.state is "unchanged" or "disabled");
        Print(new{profile,revision=pointer?.Current,hasStage=receipt!=null,matchesStage,sourceReady,changes=rows.Count(r=>r.state is not ("unchanged" or "disabled")),
            rows,scope="Read-only comparison of selected stage and reviewed profile; source check for enabled packs only. Dependency and runtime compatibility not implied."});
        return 0;
    }
}
