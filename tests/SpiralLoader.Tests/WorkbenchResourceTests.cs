// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchResourceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreviewVerifiedDataOnlyPackagesWithoutExecutingModCode(bool ordered)
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workspace");
        string tool=typeof(WorkbenchResourceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(int exit,params string[] args)
        {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.Equal(exit,r.ExitCode);
            return JsonDocument.Parse(r.Output);
        }
        string Package(string id,string content,bool after)
        {
            string folder=Path.Combine(temp.Path,id);
            Directory.CreateDirectory(Path.Combine(folder,"assets","GUI"));
            File.WriteAllText(Path.Combine(folder,"assets","GUI","Panel.txt"),content);
            File.WriteAllText(Path.Combine(folder,"spiralmod.json"),JsonSerializer.Serialize(new{
                schemaVersion=1,id,version="1.0.0",loadAfter=after?new[]{"base-ui"}:Array.Empty<string>(),
                assets=new[]{new{kind="wad",source="assets",target="GameData/Root.wad"}}
            }));
            return folder;
        }
        string baseFolder=Package("base-ui","base",false);
        string overlayFolder=Package("overlay-ui","original mod resource",ordered);
        using var init=await Run(0,"init");
        using var create=await Run(0,"create","preview");
        // Add the later package first; dependency resolution, not insertion order,
        // determines the same winner that the real loader would choose.
        using var addOverlay=await Run(0,"add","preview",overlayFolder);
        using var addBase=await Run(0,"add","preview",baseFolder);
        using var enableOverlay=await Run(0,"enable","preview","overlay-ui");
        using var enableBase=await Run(0,"enable","preview","base-ui");
        using var staged=await Run(0,"stage","preview");
        string stage=staged.RootElement.GetProperty("modsDirectory").GetString()!;
        using var plan=await Run(ordered?0:1,"stage-assets","preview");
        var result=plan.RootElement;
        Assert.Equal(ordered,result.GetProperty("valid").GetBoolean());
        Assert.Equal(staged.RootElement.GetProperty("revision").GetString(),result.GetProperty("revision").GetString());
        var entry=Assert.Single(result.GetProperty("entries").EnumerateArray());
        Assert.Equal("overlay-ui",entry.GetProperty("modId").GetString());
        Assert.Equal("GUI/Panel.txt",entry.GetProperty("entryPath").GetString());
        Assert.Equal("overlay-ui/assets/GUI/Panel.txt",entry.GetProperty("source").GetString());
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(overlayFolder,"assets","GUI","Panel.txt")))).ToLowerInvariant(),entry.GetProperty("sha256").GetString());
        Assert.Equal(ordered?0:1,result.GetProperty("conflicts").GetArrayLength());
        if(ordered) {
            using var exported=await Run(0,"export-resources","preview");
            string bundle=exported.RootElement.GetProperty("bundlePath").GetString()!;
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(bundle))).ToLowerInvariant(),exported.RootElement.GetProperty("sha256").GetString());
            using(var zip=ZipFile.OpenRead(bundle)) {
                Assert.Equal(2,zip.Entries.Count);
                using var manifest=JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
                var map=Assert.Single(manifest.RootElement.GetProperty("resources").EnumerateArray());
                Assert.Equal("GUI/Panel.txt",map.GetProperty("resource").GetProperty("entryPath").GetString());
                using var reader=new StreamReader(zip.GetEntry(map.GetProperty("blob").GetString()!)!.Open());
                Assert.Equal("original mod resource",reader.ReadToEnd());
            }
            var same=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"export-resources","preview"]);
            Assert.NotEqual(0,same.ExitCode);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(bundle))).ToLowerInvariant(),exported.RootElement.GetProperty("sha256").GetString());
            using var verified=await Run(0,"verify-resources","preview");
            Assert.True(verified.RootElement.GetProperty("valid").GetBoolean());
            Assert.Equal(exported.RootElement.GetProperty("sha256").GetString(),verified.RootElement.GetProperty("sha256").GetString());
            byte[] untouched=File.ReadAllBytes(bundle);
            foreach(string defect in new[]{"payload","extra","missing","manifest","invalid-zip"}) {
                File.WriteAllBytes(bundle,untouched);
                if(defect=="invalid-zip") File.WriteAllBytes(bundle,[1,2,3]);
                else using(var zip=ZipFile.Open(bundle,ZipArchiveMode.Update)) {
                    if(defect=="extra") {using var w=zip.CreateEntry("extra.txt").Open();w.WriteByte(0);}
                    else if(defect=="missing") zip.GetEntry("payload/000000")!.Delete();
                    else {using var stream=zip.GetEntry(defect=="payload"?"payload/000000":"manifest.json")!.Open();stream.WriteByte(0);}
                }
                var rejected=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"verify-resources","preview"]);
                Assert.NotEqual(0,rejected.ExitCode); Assert.DoesNotContain("Unhandled exception",rejected.Output);
            }
            File.WriteAllBytes(bundle,untouched);
            using var recovered=await Run(0,"verify-resources","preview");
            Assert.True(recovered.RootElement.GetProperty("valid").GetBoolean());
        } else {
            var blocked=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"export-resources","preview"]);
            Assert.NotEqual(0,blocked.ExitCode);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(stage)!,"client-resources.zip")));
        }
        File.WriteAllText(Path.Combine(stage,"overlay-ui","assets","GUI","Panel.txt"),"changed");
        var bad=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"stage-assets","preview"]);
        Assert.NotEqual(0,bad.ExitCode);
        Assert.Contains("Staged package changed",bad.Output);
    }
    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("invalid-target")]
    public async Task InvalidResourceDeclarationsFailClosed(string variant)
    {
        using var temp=new TempDirectory();
        string tool=typeof(WorkbenchResourceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        string workspace=Path.Combine(temp.Path,"workspace"), package=Path.Combine(temp.Path,"mod");
        Directory.CreateDirectory(Path.Combine(package,"assets"));
        File.WriteAllText(Path.Combine(package,"assets","note.txt"),"original text");
        var declaration=new{kind="wad",source=variant=="missing"?"missing":"assets",target=variant=="invalid-target"?"NotAnArchive":"Root.wad"};
        File.WriteAllText(Path.Combine(package,"spiralmod.json"),JsonSerializer.Serialize(new{
            schemaVersion=1,id="test-resource",version="1.0.0",assets=variant=="duplicate"?new[]{declaration,declaration}:new[]{declaration}
        }));
        async Task Run(int code,params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==code,r.Output);
        }
        await Run(0,"init"); await Run(0,"create","preview"); await Run(0,"add","preview",package);
        await Run(variant=="missing"?1:0,"enable","preview","test-resource");
        if(variant!="missing") { await Run(0,"stage","preview"); await Run(1,"stage-assets","preview"); }
    }
}