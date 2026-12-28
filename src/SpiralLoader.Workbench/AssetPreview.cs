// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using SpiralLoader.Api;
using SpiralLoader.Api.Manifest;
using SpiralLoader.Api.Versioning;
using SpiralLoader.Runtime;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Resolution;

namespace SpiralLoader.Workbench;

record PreviewEntry(string kind,string target,string entryPath,string modId,string source,long bytes,string sha256,IReadOnlyList<string> overrides,string? expectedOriginalSha256=null);
record PreviewDiagnostic(string modId,string Code,string Message,string severity);
record ResourcePreview(int schema,string profile,string revision,bool valid,string[] loadOrder,PreviewEntry[] entries,IReadOnlyList<AssetConflict> conflicts,PreviewDiagnostic[] diagnostics,string scope);

static partial class Workbench
{
    // Preview the selected, hash-verified stage using the same dependency and
    // asset resolution as the runtime, without loading any mod assemblies.
    static ResourcePreview BuildAssetPreview(string root,string revision,string profile)
    {
        var receipt=VerifyStage(root,revision);
        string mods=SafeDir(Path.Combine(root,revision,"mods"));
        var records=receipt.Packages.Select(p=>{
            string dir=SafeDir(Path.Combine(mods,p.Id));
            return new ModRecord(dir,Path.Combine(dir,"spiralmod.json")){Manifest=Manifest(dir)};
        }).ToArray();
        var builtIns=new Dictionary<string,BuiltInMod>(StringComparer.Ordinal){
            ["spiralloader"]=new("spiralloader",SpiralLoaderInfo.ApiVersion,"Loader API"),
            ["dotnet"]=new("dotnet",SemanticVersion.Parse(Environment.Version.ToString(3)),".NET runtime")
        };
        var ordered=DependencyResolver.Resolve(records,builtIns);
        var diagnostics=records.SelectMany(r=>r.Diagnostics.Select(d=>new PreviewDiagnostic(r.Id,d.Code,d.Message,d.Severity.ToString()))).ToArray();
        Require(ordered.Count==records.Length && !records.Any(r=>r.Diagnostics.Any(d=>d.Code==DiagnosticCodes.OrderingSoftCycle)),
            "Cannot plan assets: "+string.Join("; ",diagnostics.Select(d=>d.modId+": "+d.Message)));
        foreach(var record in ordered)
        {
            foreach(var declaration in record.Manifest!.Assets)
            {
                SafeDir(Path.Combine(record.Directory,declaration.Source));
                Require(declaration.Kind!=AssetKind.Wad||declaration.Target.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"WAD target must name an archive: "+declaration.Target);
            }
        }
        var plan=AssetOverlayPlanner.Plan(ordered);
        // Detect a same-package case-folded duplicate too: the planner's deliberate
        // override semantics only apply between distinct packages.
        foreach(var record in ordered)
        {
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var decl in record.Manifest!.Assets)
            {
                string dir=SafeDir(Path.Combine(record.Directory,decl.Source));
                foreach(var file in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories))
                {
                    var relative=Path.GetRelativePath(dir,SafeFile(file)).Replace('\\','/');
                    Require(keys.Add($"{decl.Kind}:{decl.Target}:{relative}"),"Duplicate asset contribution in "+record.Id+": "+relative);
                }
            }
        }
        var pins=ordered.ToDictionary(r=>r.Id,r=>ReadClientPins(r.Directory,r.Manifest!),StringComparer.Ordinal);
        var entries=plan.Overrides.Select(o=>{
            using var file=File.OpenRead(SafeFile(o.SourceFile));
            long bytes=file.Length;
            string sha=Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
            Require(file.Length==bytes,"Asset changed during inspection.");
            return new PreviewEntry(o.Kind.ToString(),o.Target,o.EntryPath,o.ModId,
                Path.GetRelativePath(mods,o.SourceFile).Replace('\\','/'),bytes,sha,o.Overrides,pins[o.ModId].GetValueOrDefault((o.Target,o.EntryPath)));
        }).ToArray();
        VerifyStage(root,revision);
        return new ResourcePreview(1,profile,revision,!plan.HasConflicts,ordered.Select(r=>r.Id).ToArray(),entries,plan.Conflicts,diagnostics,
            "read-only staged asset preview; no mod execution, archive writes, game files, launch or compatibility claim");
    }

    static int PreviewAssets(string root,string revision,string profile) {
        var preview=BuildAssetPreview(root,revision,profile);Print(preview);return preview.valid?0:1;
    }
}
