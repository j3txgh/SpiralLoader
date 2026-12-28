// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchOriginalResourceEditTests
{
    [Fact]
    public async Task ReplacementAndRestorePreserveOldStageAndVerifiedBackups()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workbench");
        string tool=typeof(WorkbenchOriginalResourceEditTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.NotEqual(0,r.ExitCode);
        }
        using var init=await Run("init");using var pack=await Run("create-resource","my-data","Original/Example.wad");
        string assets=pack.RootElement.GetProperty("assetsFolder").GetString()!;
        string old=Path.Combine(assets,"hello.txt");File.WriteAllText(old,"Original first version.");
        string next=Path.Combine(temp.Path,"second.txt");File.WriteAllText(next,"Original updated version.");
        using var p=await Run("create","demo");using var a=await Run("add-authored","demo","my-data");
        using var e=await Run("enable","demo","my-data");using var stage=await Run("stage","demo");
        string staged=Path.Combine(stage.RootElement.GetProperty("modsDirectory").GetString()!,"my-data","assets","hello.txt");
        using var list=await Run("list-authored-resources","my-data");
        string oldSha=list.RootElement.GetProperty("authoredResources")[0].GetProperty("sha256").GetString()!;
        await Reject("replace-original-resource","my-data",next,"hello.txt",new string('0',64));
        Assert.Equal("Original first version.",File.ReadAllText(old));
        using var replacement=await Run("replace-original-resource","my-data",next,"hello.txt",oldSha);
        string newSha=replacement.RootElement.GetProperty("sha256").GetString()!;
        string backup=replacement.RootElement.GetProperty("backup").GetString()!;
        Assert.Equal("Original updated version.",File.ReadAllText(old));
        Assert.Equal("Original first version.",File.ReadAllText(staged));
        Assert.Equal("Original first version.",File.ReadAllText(backup));
        using var versions=await Run("list-resource-versions","my-data","hello.txt");
        Assert.Equal(oldSha,versions.RootElement.GetProperty("versions")[0].GetProperty("sha256").GetString());
        using var drift=await Run("stage-diff","demo");Assert.False(drift.RootElement.GetProperty("sourceReady").GetBoolean());
        byte[] preserved=File.ReadAllBytes(backup);File.WriteAllText(backup,"Tampered backup.");
        await Reject("restore-original-resource","my-data","hello.txt",newSha,oldSha);
        Assert.Equal("Original updated version.",File.ReadAllText(old));File.WriteAllBytes(backup,preserved);
        using var restored=await Run("restore-original-resource","my-data","hello.txt",newSha,oldSha);
        Assert.Equal(oldSha,restored.RootElement.GetProperty("sha256").GetString());
        Assert.Equal("Original first version.",File.ReadAllText(old));Assert.Equal("Original first version.",File.ReadAllText(staged));
        using var oldStage=await Run("stage-diff","demo");Assert.True(oldStage.RootElement.GetProperty("matchesStage").GetBoolean());Assert.True(oldStage.RootElement.GetProperty("sourceReady").GetBoolean());
    }
}
