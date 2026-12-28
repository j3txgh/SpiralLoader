// SPDX-License-Identifier: AGPL-3.0-only
using System.Text.Json;

namespace SpiralLoader.Workbench.Desktop;

internal sealed record ResultPresentation(string Headline,string[] Rows)
{
    static string Text(JsonElement e,string key,string fallback="") => e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var value)?value.ToString():fallback;
    static int Number(JsonElement e,string key) => e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt32(out int n)?n:0;
    static long Long(JsonElement e,string key) => e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.Number&&value.TryGetInt64(out long n)?n:0;
    static string MiB(long bytes)=>$"{bytes/(1024d*1024d):0.00} MiB";
    static JsonElement[] Array(JsonElement e,string key) => e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.Array?value.EnumerateArray().ToArray():[];
    static bool Has(JsonElement e,string key)=>e.ValueKind==JsonValueKind.Object&&e.TryGetProperty(key,out _);

    public static ResultPresentation From(JsonElement result)
    {
        var entries=Array(result,"entries");
        if(Has(result,"matchesStage")){
            var rows=Array(result,"rows");
            string summary=Text(result,"hasStage")!="True"?"No staged copy yet.":Text(result,"matchesStage")=="True"?"Reviewed profile matches selected stage.":$"{Number(result,"changes")} package changes from selected stage.";
            if(Text(result,"sourceReady")!="True")summary+=" Source review required.";
            return new(summary,rows.Select(r=>$"{Text(r,"id")}: {Text(r,"state")} | {Text(r,"sourceStatus")} {Text(r,"detail")}").ToArray());
        }
        if(Has(result,"stores")){
            var stores=Array(result,"stores");
            return new("Workspace storage: "+MiB(Long(result,"totalOwnedBytes"))+" retained.",stores.Select(x=>
                $"{Text(x,"name")}: {MiB(Long(x,"bytes"))}"+(Long(x,"capBytes")>0?$" / {MiB(Long(x,"capBytes"))} cap":"")+" | "+Text(x,"files")+" files"+
                (Text(x,"overCap")=="True"?" | OVER CAP":"")).Append("No automatic deletion.").ToArray());
        }
        if(Has(result,"errors")&&Has(result,"enabled")){
            var errors=Array(result,"errors");var enabled=Array(result,"enabled");
            var rows=errors.Select(e=>e.ToString()).Concat(enabled.Select(e=>$"Enabled: {Text(e,"Id")} | {Text(e,"Version")}")).ToArray();
            return new(Text(result,"valid")=="True"?$"Plan valid: {enabled.Length} enabled packages.":$"Plan blocked: {errors.Length} validation issues.",rows);
        }
        if(result.ValueKind==JsonValueKind.Object&&result.TryGetProperty("target",out var target)&&target.ValueKind==JsonValueKind.Object&&Has(target,"BaseSha256"))
        {
            var rows=new List<string>{"Entry: "+Text(target,"Entry"),"Base SHA-256: "+Text(target,"BaseSha256")};
            string headline="Local client target metadata reviewed.";
            if(target.TryGetProperty("Layout",out var layout)&&Has(layout,"Frames"))
            {
                headline=$"Local PCM target: {Text(layout,"SampleRate")} Hz, {Text(layout,"Channels")} channel(s), {Text(layout,"Frames")} frames.";
                rows.Add("Original entry SHA-256: "+Text(target,"SoundSha256"));
            }
            else if(target.TryGetProperty("Layout",out layout))
            {
                headline=$"Local DDS target: {Text(layout,"Width")} x {Text(layout,"Height")}, {Text(layout,"Mips")} mip levels, {Text(layout,"Format")}.";
                rows.Add("Original entry SHA-256: "+Text(target,"TextureSha256"));
            }
            else if(Has(target,"Ids"))
            {
                headline=$"Local locale target: {Text(target,"EntryCount")} existing records.";
                rows.Add("Original entry SHA-256: "+Text(target,"LocaleSha256"));
                rows.AddRange(Array(target,"Ids").Select(x=>"Record ID: "+x.GetString()));
            }
            else if(Has(target,"Markers"))
            {
                headline=$"Local POI target: {Text(target,"Goals")} existing marker IDs.";
                rows.Add("Original entry SHA-256: "+Text(target,"PoiSha256"));
                rows.AddRange(Array(target,"Markers").Select(x=>$"Marker ID: {Text(x,"Id")} | zone {Text(x,"ZoneId")}"));
            }
            return new(headline,rows.ToArray());
        }
        if(Has(result,"pinned"))return new("Original entry compatibility pin recorded.",[
            "Contribution: "+Text(result,"contribution"),"Original entry SHA-256: "+Text(result,"originalSha256"),"Review edited package before staging."]);
        if(Has(result,"reviewedClientBase"))return new("Selected local client base reviewed.",[
            "Target: "+Text(result,"target"),Text(result,"localPath"),"Base SHA-256: "+Text(result,"baseSha256"),
            "Complete pack preflight is still required."]);
        if(Has(result,"projected")||Has(result,"packPath"))
        {
            var archives=Array(result,"archives");
            bool projected=Text(result,"projected")=="True";
            var rows=new List<string>{"Revision: "+Text(result,"revision"),"Receipt SHA-256: "+Text(result,"receiptSha256")};
            if(projected)rows.Add("Projected storage: "+MiB(Long(result,"projectedBytes"))+" of "+MiB(Long(result,"stageAvailableBytes"))+" available.");
            else rows.Add(Text(result,"packPath"));
            foreach(var archive in archives)
            {
                var receipt=archive.GetProperty("Receipt");
                rows.Add($"{Text(archive,"Target")} | {MiB(Long(receipt,"Bytes"))} | {Array(receipt,"Changes").Length} changed entries");
                rows.Add("Output SHA-256: "+Text(receipt,"OutputSha256"));
            }
            rows.Add(projected?"No archive copies written. Review the receipt before building.":"Local BYOD output only; no installation or game launch.");
            return new(projected?$"Client pack preflight passed for {archives.Length} archives.":archives.Length>0?$"Built and verified {archives.Length} local client archives.":"Completed client pack verified.",rows.ToArray());
        }
        if(Has(result,"referencePath")){
            var prior=result.GetProperty("reference");
            bool recorded=Has(result,"recorded");string headline=recorded?"Archive directory reference recorded.":Text(result,"valid")=="True"?"Archive directory matches recorded reference.":"Archive directory differs from recorded reference.";
            var rows=new List<string>{"Target: "+Text(result,"target"),"Reference SHA-256: "+Text(prior,"headerSha256")};
            if(Has(result,"current"))rows.Add("Current SHA-256: "+Text(result.GetProperty("current"),"headerSha256"));
            rows.Add("Archive payloads were not inspected.");
            return new(headline,rows.ToArray());
        }
        if(Has(result,"exactReplacements")) {
            int exact=Number(result,"exactReplacements"),added=Number(result,"newEntries"),blocked=entries.Length-exact-added;
            return new($"{exact} exact replacements | {added} new names | {blocked} blocked. Metadata only.",entries.Select(e=>$"{Text(e,"status")}  |  {Text(e,"entryPath")}  |  {Text(e,"modId")}").ToArray());
        }
        if(Has(result,"matched")) {
            int matched=Number(result,"matched"),offset=Number(result,"offset");
            return new($"{Text(result,"archive")} — {matched:N0} matches; {entries.Length:N0} shown from offset {offset:N0}.",entries.Select(e=>$"{Text(e,"entry")}  |  {Text(e,"storedBytes")} bytes").ToArray());
        }
        if(Has(result,"texture")){
            var texture=result.GetProperty("texture");string status=Text(texture,"headerStatus");
            string dimensions=status=="header-valid"?$"{Text(texture,"width")} x {Text(texture,"height")}; {Text(texture,"mipLevels")} mip levels":status;
            return new($"{Text(texture,"format")} original resource: {dimensions}.",["Entry: "+Text(result,"entry"),"Target: "+Text(result,"target"),"Source pack: "+Text(result,"modId"),"Bytes: "+Text(result,"bytes"),"SHA-256: "+Text(result,"sha256"),Text(texture,"detail")]);
        }
        if(Has(result,"imported"))return new("Imported data-only pack. Select a profile and add it when ready.",[Text(result,"id")+" | "+Text(result,"version"),Text(result,"folder"),"Package SHA-256: "+Text(result,"packageSha256"),"No imported pack was enabled, staged or executed."]);
        if(Has(result,"packagePath"))return new($"Portable mod ZIP verified; {Number(result,"files")} files.",[Text(result,"packagePath"),"SHA-256: "+Text(result,"sha256"),"Local export only. Review redistribution rights before sharing."]);
        if(Has(result,"archivePath"))return new($"{Number(result,"resources")} original mod resources verified in test WAD.",["Target: "+Text(result,"target"),Text(result,"archivePath"),"SHA-256: "+Text(result,"sha256"),"Original files only. Not an installed game archive."]);
        if(Has(result,"bundlePath")) return new($"{Number(result,"resources")} resources verified in offline bundle.",[Text(result,"bundlePath"),"SHA-256: "+Text(result,"sha256"),"Not installed into the game."]);
        if(Has(result,"entries")) {
            var conflicts=Array(result,"conflicts");
            var rows=conflicts.Select(e=>$"Conflict: {Text(e,"EntryPath")} — {Text(e,"FirstModId")} / {Text(e,"SecondModId")}")
                .Concat(entries.Select(e=>$"{Text(e,"target")} / {Text(e,"entryPath")}  |  {Text(e,"modId")}")).ToArray();
            return new($"{entries.Length} resource entries | {conflicts.Length} unresolved conflicts.",rows);
        }
        if(Has(result,"name")&&Has(result,"version")&&Has(result,"target"))return new(Has(result,"edited")?"Pack details saved. Review edits before staging.":"Authored pack details loaded.",[Text(result,"name")+" | "+Text(result,"version"),Text(result,"description"),"Target: "+Text(result,"target")]);
        if(Has(result,"packs")){
            var packs=Array(result,"packs");return new($"{packs.Length} authored packs found.",packs.Select(p=>$"{Text(p,"id")} | {(Text(p,"valid")=="True"?"Available":Text(p,"error"))}").ToArray());
        }
        if(Has(result,"authoredResources")){
            var resources=Array(result,"authoredResources");return new($"{resources.Length} original authored files | {MiB(Long(result,"bytes"))}.",resources.Select(e=>$"{Text(e,"entry")} | {Text(e,"bytes")} bytes | {Text(e,"sha256")}").ToArray());
        }
        if(Has(result,"versions"))return new($"{Array(result,"versions").Length} verified resource backups.",Array(result,"versions").Select(e=>Text(e,"sha256")+" | "+Text(e,"bytes")+" bytes").ToArray());
        if(Has(result,"replaced"))return new(Text(result,"restored")=="True"?"Original resource restored from verified backup.":"Original resource replaced; previous bytes backed up.",["Entry: "+Text(result,"entry"),"Previous SHA-256: "+Text(result,"previousSha256"),"Current SHA-256: "+Text(result,"sha256"),"Review edits before staging; existing stages unchanged."]);
        if(Has(result,"conversion")&&result.GetProperty("conversion").ValueKind==JsonValueKind.Object)
        {
            var converted=result.GetProperty("conversion");string headline;
            if(Has(converted,"width"))headline=$"Converted original PNG to DDS ({Text(converted,"width")} x {Text(converted,"height")}; {Text(converted,"mipLevels")} mips).";
            else if(Text(converted,"format")=="PCM16")headline=$"Converted original sound effect ({Text(converted,"SampleRate")} Hz; {Text(converted,"Frames")} frames).";
            else if(Has(converted,"localeTarget"))headline="Original locale record authored.";
            else if(Has(converted,"poiTarget"))headline="Original POI marker authored.";
            else headline="Built "+Text(converted,"format","original resource")+".";
            return new(headline,["Entry: "+Text(result,"entry"),"SHA-256: "+Text(result,"sha256"),"Original input unchanged. Review edits before staging."]);
        }
        if(Has(result,"resourcePath"))return new("Original resource added. Review edits before staging the changed pack.",["Entry: "+Text(result,"entry"),Text(result,"resourcePath"),"SHA-256: "+Text(result,"sha256"),"Existing stages and profiles are unchanged."]);
        if(Has(result,"assetsFolder"))return new("Resource pack created. Add your own files, then add and enable the package.",[Text(result,"folder"),"Assets: "+Text(result,"assetsFolder"),"Target: "+Text(result,"archive")]);
        if(Has(result,"modsDirectory")){
            int count=Has(result,"packageCount")?Number(result,"packageCount"):Array(result,"packages").Length;
            var rows=new List<string>{"Revision: "+Text(result,"revision"),Text(result,"modsDirectory")};
            if(Has(result,"stageStoreBytes"))rows.Add("Retained stage storage: "+MiB(Long(result,"stageStoreBytes")));
            rows.Add("No changes to the original game.");
            return new($"Verified staged copy: {count} packages.",rows.ToArray());
        }
        if(Has(result,"planPath"))return new("Disabled loader configuration exported.",[Text(result,"planPath"),"Explicitly review before enabling anything."]);
        if(Has(result,"current"))return new("Profile saved. Review enabled packages before staging.",Array(result,"current").Select(e=>$"{Text(e,"Id")}  |  {Text(e,"Version")}  |  {(Text(e,"Enabled")=="True"?"Enabled":"Disabled")}").ToArray());
        return new("Action complete. Technical details are available below.",[]);
    }
}
