// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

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
        host = await ProcessRunner.RunHostAsync(temp.Path, "--mods", mods, "--profile", "workbench-demo", "--run", "addon");
        Assert.True(host.ExitCode == 0, host.Output);
    }
}
