// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text.Json;

namespace SpiralLoader.Tests;

public sealed class OriginalContentPackTests
{
    [Fact]
    public void FirstPartyBattleVariantIsExplicitlyDisabledAndSelfContained()
    {
        var repo=typeof(OriginalContentPackTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="RepoRoot").Value!;
        using var document=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repo,"examples","SpiralObservatoryTrial","SpiralObservatoryTrial.ahziael")));
        var root=document.RootElement;
        Assert.Equal("Ahziael customs",root.GetProperty("Format").GetString());
        Assert.Equal(1,root.GetProperty("FormatVersion").GetInt32());
        var item=Assert.Single(root.GetProperty("Items").EnumerateArray());
        Assert.Equal("area",item.GetProperty("Kind").GetString());
        var data=item.GetProperty("Data");
        Assert.False(data.GetProperty("Enabled").GetBoolean());
        string zone=data.GetProperty("Zone").GetString()!,variant=data.GetProperty("Variant").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(variant));
        Assert.Equal(zone.Replace('/','-')+"@"+variant,item.GetProperty("Key").GetString());
        var encounter=Assert.Single(data.GetProperty("Encounters").EnumerateArray());
        Assert.Equal(2,encounter.GetProperty("MinionCount").GetInt32());
        Assert.Equal(2,encounter.GetProperty("Minions").GetArrayLength());
        Assert.False(encounter.GetProperty("Reinforcements").GetBoolean());
        Assert.Single(data.GetProperty("Objects").EnumerateArray());
        Assert.All(encounter.GetProperty("Minions").EnumerateArray(),m=>Assert.Contains(m.GetInt32(),data.GetProperty("Remove").EnumerateArray().Select(v=>v.GetInt32())));
    }
}