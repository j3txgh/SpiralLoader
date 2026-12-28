// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;
using SpiralLoader.Imlight;
using SpiralLoader.Runtime;
using SpiralLoader.Api.Commands;
using SpiralLoader.Api.Events;

namespace SpiralLoader.Tests;

public sealed class WorkbenchIntegrationTests
{
    [Fact]
    public async Task ProfileStagesTrustedExamplesAndRollsBack()
    {
        using var temp = new TempDirectory();
        var workspace = Path.Combine(temp.Path, "workbench");
        var tool = typeof(WorkbenchIntegrationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(x => x.Key == "WorkbenchPath").Value!;
        async Task<JsonDocument> Work(params string[] args)
        {
            var result = await ProcessRunner.RunAsync(ProcessRunner.DotNet, temp.Path, [tool, workspace, ..args]);
            Assert.True(result.ExitCode == 0, result.Output);
            return JsonDocument.Parse(result.Output);
        }
        async Task Reject(params string[] args)
        {
            var result = await ProcessRunner.RunAsync(ProcessRunner.DotNet, temp.Path, [tool, workspace, ..args]);
            Assert.NotEqual(0, result.ExitCode);
        }

        using var init = await Work("init");
        using var create = await Work("create", "first-mod");
        using var addBase = await Work("add", "first-mod", Path.Combine(BuildPaths.ExampleModsDirectory, "hello-spiral"));
        using var addAddon = await Work("add", "first-mod", Path.Combine(BuildPaths.ExampleModsDirectory, "hello-spiral-addon"));
        var profilePath = Path.Combine(workspace, "first-mod.json");
        byte[] before = File.ReadAllBytes(profilePath);
        await Reject("enable", "first-mod", "hello-spiral-addon");
        Assert.Equal(before, File.ReadAllBytes(profilePath));
        using var enableBase = await Work("enable", "first-mod", "hello-spiral");
        using var enableAddon = await Work("enable", "first-mod", "hello-spiral-addon");
        using var first = await Work("stage", "first-mod");
        string revision = first.RootElement.GetProperty("revision").GetString()!;
        string mods = first.RootElement.GetProperty("modsDirectory").GetString()!;
        using var loaderPlan = await Work("stage-config", "first-mod");
        var plan = loaderPlan.RootElement.GetProperty("plan");
        Assert.Equal(revision, plan.GetProperty("revision").GetString());
        string dir = plan.GetProperty("baseDirectory").GetString()!;
        Assert.Equal(Path.GetDirectoryName(mods), dir);
        var settings = plan.GetProperty("settings").Deserialize<Dictionary<string,string>>()!;
        Assert.Equal("false",settings["Enabled"]);
        ModHost? StartAdapter() => ImlightModLoader.Start(new ImlightLoaderOptions {
            BaseDirectory=dir, Settings=settings, IntegrationApiVersion="1.0.0", RegisterProcessExit=false,
            Log=(_,_,_,_)=>{}, DeclareRegistries=host=>host.AddRegistry(CommonRegistries.Commands,ModCommandRouter.Validate),
        });
        Assert.Null(StartAdapter());
        // Explicit opt-in only inside this isolated test, to prove that the real adapter
        // consumes the exported configuration. The workbench never launches a mod.
        settings["Enabled"]="true";
        var adapter=StartAdapter();
        Assert.NotNull(adapter);
        try {
            adapter.Events.Publish(new ServerStartedEvent(ImlightModLoader.HostName));
            Assert.True(adapter.IsLoaded("hello-spiral"));
            Assert.True(adapter.IsLoaded("hello-spiral-addon"));
            var router=new ModCommandRouter(adapter.Registries.Get(CommonRegistries.Commands).Entries,adapter.Logger);
            Assert.True(router.TryExecute("addon","workbench-test",callerIsOperator:true,out var reply));
            Assert.Contains("Hello, addon user! Welcome to the Spiral.",reply);
        } finally {
            adapter.Shutdown();
        }
        settings["Enabled"]="false";
        Assert.Null(StartAdapter());
        var host = await ProcessRunner.RunHostAsync(temp.Path, "--mods", mods, "--profile", "workbench-demo", "--run", "addon");
        Assert.True(host.ExitCode == 0, host.Output);
        Assert.Contains("Hello, addon user! Welcome to the Spiral.", host.Output);

        before = File.ReadAllBytes(profilePath);
        await Reject("disable", "first-mod", "hello-spiral");
        Assert.Equal(before, File.ReadAllBytes(profilePath));
        using var disableAddon = await Work("disable", "first-mod", "hello-spiral-addon");
        using var disableBase = await Work("disable", "first-mod", "hello-spiral");
        using var empty = await Work("stage", "first-mod");
        Assert.Equal(0, empty.RootElement.GetProperty("packageCount").GetInt32());
        using var rollback = await Work("stage-rollback", "first-mod");
        Assert.Equal(revision, rollback.RootElement.GetProperty("revision").GetString());
        Assert.Equal(mods, rollback.RootElement.GetProperty("modsDirectory").GetString());
        using var restoredPlan = await Work("stage-config", "first-mod");
        Assert.Equal(revision, restoredPlan.RootElement.GetProperty("plan").GetProperty("revision").GetString());
        host = await ProcessRunner.RunHostAsync(temp.Path, "--mods", mods, "--profile", "workbench-demo", "--run", "addon");
        Assert.True(host.ExitCode == 0, host.Output);
    }
    [Fact]
    public async Task FailedStageLeavesNoOrphanAndPreservesCurrentRevision()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workbench");
        string tool=typeof(WorkbenchIntegrationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){
            var result=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(result.ExitCode==0,result.Output);return JsonDocument.Parse(result.Output);
        }
        using var init=await Run("init");using var pack=await Run("create-resource","my-data","Original/Example.wad");
        string assets=pack.RootElement.GetProperty("assetsFolder").GetString()!;
        File.WriteAllText(Path.Combine(assets,"original.txt"),"My original resource.");
        using var p1=await Run("create","source-profile");using var a1=await Run("add-authored","source-profile","my-data");
        using var e1=await Run("enable","source-profile","my-data");using var s1=await Run("stage","source-profile");
        string sourceMods=s1.RootElement.GetProperty("modsDirectory").GetString()!;
        using var p2=await Run("create","second-profile");using var a2=await Run("add-authored","second-profile","my-data");
        using var e2=await Run("enable","second-profile","my-data");using var s2=await Run("stage","second-profile");
        string root=Path.Combine(workspace,"staged","second-profile");
        string pointer=Path.Combine(root,"current.json");
        byte[] before=File.ReadAllBytes(pointer);
        string[] directories=Directory.GetDirectories(root).Order().ToArray();
        using var remove=await Run("remove","second-profile","my-data");
        var blocked=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"add","second-profile",Path.Combine(sourceMods,"my-data")]);
        Assert.NotEqual(0,blocked.ExitCode);
        Assert.Contains("Cannot admit a package from the staging store",blocked.Output);
        using var authored=await Run("add-authored","second-profile","my-data");
        using var enable=await Run("enable","second-profile","my-data");
        // Simulate an existing profile produced before the admission guard; the previous stage stays intact.
        string profileFile=Path.Combine(workspace,"second-profile.json");
        var legacy=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profileFile))!;
        legacy["Current"]![0]!["Folder"]=Path.Combine(sourceMods,"my-data");
        File.WriteAllText(profileFile,legacy.ToJsonString());
        var failed=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"stage","second-profile"]);
        Assert.NotEqual(0,failed.ExitCode);
        Assert.Contains("Cannot admit a package from the staging store",failed.Output);
        Assert.Equal(before,File.ReadAllBytes(pointer));
        Assert.Equal(directories,Directory.GetDirectories(root).Order().ToArray());
        using var intact=await Run("stage-status","second-profile");
        Assert.Equal(s2.RootElement.GetProperty("revision").GetString(),intact.RootElement.GetProperty("revision").GetString());
        using var intactSource=await Run("stage-status","source-profile");
        Assert.Equal(s1.RootElement.GetProperty("revision").GetString(),intactSource.RootElement.GetProperty("revision").GetString());
    }

}
