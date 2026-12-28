// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchDesktopIntegrationTests
{
    [Fact]
    public async Task DesktopButtonsUseBundledWorkbenchAndRenderHeadlessly()
    {
        using var temp=new TempDirectory();
        string desktop=typeof(WorkbenchDesktopIntegrationTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="DesktopWorkbenchPath").Value!;
        string package=Path.Combine(BuildPaths.ExampleModsDirectory,"hello-spiral");
        string screenshot=Path.Combine(temp.Path,"workbench.png");
        string archive=Path.Combine(temp.Path,"original.wad");WorkbenchWadTests.WriteFixture(archive);
        var result=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,
            desktop,"--headless-workflow",Path.Combine(temp.Path,"workspace"),package,"--wide","--archive",archive,"--capture",screenshot);
        Assert.True(result.ExitCode==0,result.Output);
        Assert.Contains("actual bundled CLI, stage plan, disable and rollback passed headlessly",result.Output);
        Assert.True(new FileInfo(screenshot).Length>1024);
    }
}
