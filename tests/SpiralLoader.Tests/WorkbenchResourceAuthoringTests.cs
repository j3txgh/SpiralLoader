// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchResourceAuthoringTests
{
    [Fact]
    public async Task AuthorEditReviewStageAndRestoreOriginalResourcePack()
    {
        using var temp=new TempDirectory();
        string tool=typeof(WorkbenchResourceAuthoringTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        string workspace=Path.Combine(temp.Path,"workspace");
        async Task<JsonDocument> Run(params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.NotEqual(0,r.ExitCode);
        }
        using var init=await Run("init");
        await Reject("create-resource","my-pack","../Root.wad");
        await Reject("create-resource","my-pack","Root.txt");
        await Reject("create-resource","spiralloader","Root.wad");
        using var created=await Run("create-resource","my-pack","GameData/Root.wad");
        string folder=created.RootElement.GetProperty("folder").GetString()!;
        string assets=created.RootElement.GetProperty("assetsFolder").GetString()!;
        byte[] originalManifest=File.ReadAllBytes(Path.Combine(folder,"spiralmod.json"));
        await Reject("create-resource","my-pack","Other.wad");
        Assert.Equal(originalManifest,File.ReadAllBytes(Path.Combine(folder,"spiralmod.json")));
        string file=Path.Combine(assets,"original.txt");File.WriteAllText(file,"first original revision");
        using var create=await Run("create","test-profile");
        using var add=await Run("add","test-profile",folder);
        using var enable=await Run("enable","test-profile","my-pack");
        using var stage=await Run("stage","test-profile");
        string first=stage.RootElement.GetProperty("revision").GetString()!;
        File.WriteAllText(file,"second original revision");
        await Reject("stage","test-profile");
        using var refreshed=await Run("refresh","test-profile","my-pack");
        Assert.False(refreshed.RootElement.GetProperty("current")[0].GetProperty("Enabled").GetBoolean());
        using var again=await Run("enable","test-profile","my-pack");
        using var second=await Run("stage","test-profile");
        Assert.NotEqual(first,second.RootElement.GetProperty("revision").GetString());
        using var preview=await Run("stage-assets","test-profile");
        using var exported=await Run("export-resources","test-profile");
        Assert.True(File.Exists(exported.RootElement.GetProperty("bundlePath").GetString()));
        Assert.Single(preview.RootElement.GetProperty("entries").EnumerateArray());
        using var restored=await Run("stage-rollback","test-profile");
        Assert.Equal(first,restored.RootElement.GetProperty("revision").GetString());
        string modDir=restored.RootElement.GetProperty("modsDirectory").GetString()!;
        Assert.Equal("first original revision",File.ReadAllText(Path.Combine(modDir,"my-pack","assets","original.txt")));
        Assert.Equal("second original revision",File.ReadAllText(file));
    }
}
