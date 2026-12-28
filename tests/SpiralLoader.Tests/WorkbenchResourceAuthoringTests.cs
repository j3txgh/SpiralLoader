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
        using var none=await Run("list-authored");Assert.Empty(none.RootElement.GetProperty("packs").EnumerateArray());
        await Reject("create-resource","my-pack","../Root.wad");
        await Reject("create-resource","my-pack","Root.txt");
        await Reject("create-resource","spiralloader","Root.wad");
        using var created=await Run("create-resource","my-pack","GameData/Root.wad");
        string folder=created.RootElement.GetProperty("folder").GetString()!;
        string assets=created.RootElement.GetProperty("assetsFolder").GetString()!;
        byte[] originalManifest=File.ReadAllBytes(Path.Combine(folder,"spiralmod.json"));
        await Reject("create-resource","my-pack","Other.wad");
        Assert.Equal(originalManifest,File.ReadAllBytes(Path.Combine(folder,"spiralmod.json")));
        string original=Path.Combine(temp.Path,"original.txt");File.WriteAllText(original,"first original revision");
        await Reject("add-original-resource","my-pack",original,"../outside.txt");
        await Reject("add-original-resource","my-pack",original,"CON.txt");
        await Reject("add-original-resource","my-pack",original,"run.exe");
        await Reject("add-original-resource","my-pack","original.txt","original.txt");
        await Reject("add-original-resource","missing",original,"original.txt");
        using var imported=await Run("add-original-resource","my-pack",original,"nested/original.txt");
        string file=Path.Combine(assets,"nested","original.txt");
        Assert.Equal("first original revision",File.ReadAllText(file));
        Assert.Equal(file,imported.RootElement.GetProperty("resourcePath").GetString());
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(original))).ToLowerInvariant(),imported.RootElement.GetProperty("sha256").GetString());
        await Reject("add-original-resource","my-pack",original,"nested/original.txt");
        await Reject("add-original-resource","my-pack",original,"Nested/other.txt");
        await Reject("add-original-resource","my-pack",original,"nested/Original.txt");
        Assert.Equal("first original revision",File.ReadAllText(file));
        using var create=await Run("create","test-profile");
        using var listing=await Run("list-authored");
        Assert.Equal("my-pack",listing.RootElement.GetProperty("packs")[0].GetProperty("id").GetString());
        await Reject("add-authored","test-profile","missing");
        using var add=await Run("add-authored","test-profile","my-pack");
        Assert.False(add.RootElement.GetProperty("current")[0].GetProperty("Enabled").GetBoolean());
        await Reject("add-authored","test-profile","my-pack");
        using var enable=await Run("enable","test-profile","my-pack");
        using var noStage=await Run("stage-diff","test-profile");Assert.False(noStage.RootElement.GetProperty("hasStage").GetBoolean());
        using var stage=await Run("stage","test-profile");
        using var same=await Run("stage-diff","test-profile");Assert.True(same.RootElement.GetProperty("matchesStage").GetBoolean());Assert.True(same.RootElement.GetProperty("sourceReady").GetBoolean());
        string first=stage.RootElement.GetProperty("revision").GetString()!;
        using var meta=await Run("read-authored","my-pack");
        Assert.Equal("0.1.0",meta.RootElement.GetProperty("version").GetString());
        await Reject("edit-authored","my-pack","invalid","Original pack","Description");
        Assert.Equal(originalManifest,File.ReadAllBytes(Path.Combine(folder,"spiralmod.json")));
        await Reject("edit-authored","my-pack","0.2.0","Original pack","Description",new string('0',64));
        using var edited=await Run("edit-authored","my-pack","0.2.0","My Original Pack","Updated original resources.",meta.RootElement.GetProperty("sha256").GetString()!);
        Assert.Equal("My Original Pack",edited.RootElement.GetProperty("name").GetString());
        using var changed=await Run("read-authored","my-pack");
        Assert.Equal("0.2.0",changed.RootElement.GetProperty("version").GetString());
        Assert.Equal("GameData/Root.wad",changed.RootElement.GetProperty("target").GetString());
        using var changedManifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"spiralmod.json")));
        Assert.Equal("my-pack",changedManifest.RootElement.GetProperty("id").GetString());
        Assert.Equal("assets",changedManifest.RootElement.GetProperty("assets")[0].GetProperty("source").GetString());
        File.WriteAllText(file,"second original revision");
        using var drift=await Run("stage-diff","test-profile");Assert.False(drift.RootElement.GetProperty("sourceReady").GetBoolean());Assert.True(drift.RootElement.GetProperty("matchesStage").GetBoolean());
        await Reject("stage","test-profile");
        using var refreshed=await Run("refresh","test-profile","my-pack");
        Assert.False(refreshed.RootElement.GetProperty("current")[0].GetProperty("Enabled").GetBoolean());
        using var disabled=await Run("stage-diff","test-profile");Assert.Equal("disabled-since-stage",disabled.RootElement.GetProperty("rows")[0].GetProperty("state").GetString());
        using var again=await Run("enable","test-profile","my-pack");
        using var changedStage=await Run("stage-diff","test-profile");Assert.Equal("changed",changedStage.RootElement.GetProperty("rows")[0].GetProperty("state").GetString());Assert.False(changedStage.RootElement.GetProperty("matchesStage").GetBoolean());
        using var second=await Run("stage","test-profile");
        Assert.NotEqual(first,second.RootElement.GetProperty("revision").GetString());
        using var preview=await Run("stage-assets","test-profile");
        using var exported=await Run("export-resources","test-profile");
        Assert.True(File.Exists(exported.RootElement.GetProperty("bundlePath").GetString()));
        Assert.Single(preview.RootElement.GetProperty("entries").EnumerateArray());
        using var restored=await Run("stage-rollback","test-profile");
        Assert.Equal(first,restored.RootElement.GetProperty("revision").GetString());
        string modDir=restored.RootElement.GetProperty("modsDirectory").GetString()!;
        Assert.Equal("first original revision",File.ReadAllText(Path.Combine(modDir,"my-pack","assets","nested","original.txt")));
        Assert.Equal("second original revision",File.ReadAllText(file));
        Assert.Equal(originalManifest,File.ReadAllBytes(Path.Combine(modDir,"my-pack","spiralmod.json")));
    }
}
