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

    [Fact]
    public void MeridianMendIsAnOriginalCardLinkedToAnUnGrantedGearPiece()
    {
        var repo = typeof(OriginalContentPackTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "RepoRoot").Value!;
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(repo, "examples", "MeridianMend", "MeridianMend.ahziael")));
        var root = document.RootElement;
        Assert.Equal("Ahziael customs", root.GetProperty("Format").GetString());
        Assert.Equal(1, root.GetProperty("FormatVersion").GetInt32());
        var items = root.GetProperty("Items").EnumerateArray().ToArray();
        Assert.Equal(2, items.Length);
        var cardItem = Assert.Single(items, i => i.GetProperty("Kind").GetString() == "customcard");
        var gearItem = Assert.Single(items, i => i.GetProperty("Kind").GetString() == "customgear");
        var card = cardItem.GetProperty("Data");
        var gear = gearItem.GetProperty("Data");
        Assert.Equal("9150501", cardItem.GetProperty("Key").GetString());
        Assert.Equal("9150502", gearItem.GetProperty("Key").GetString());
        Assert.Equal(9150501, card.GetProperty("Id").GetInt32());
        Assert.Equal(9150502, gear.GetProperty("Id").GetInt32());
        Assert.Equal(74836240, card.GetProperty("ShownAs").GetInt32());
        Assert.Equal("Life", card.GetProperty("School").GetString());
        Assert.Equal(2, card.GetProperty("Pips").GetInt32());
        Assert.Equal(90, card.GetProperty("Accuracy").GetInt32());
        var effect = Assert.Single(card.GetProperty("Effects").EnumerateArray());
        Assert.Equal("Heal", effect.GetProperty("Type").GetString());
        Assert.Equal(160, effect.GetProperty("Amount").GetInt32());
        Assert.Equal("Self", effect.GetProperty("Target").GetString());
        Assert.Equal("Amulet", gear.GetProperty("Slot").GetString());
        Assert.Equal(0, gear.GetProperty("Stats").GetArrayLength());
        Assert.Equal(0, gear.GetProperty("Spells").GetArrayLength());
        Assert.Equal(card.GetProperty("Id").GetInt32(), Assert.Single(gear.GetProperty("Cards").EnumerateArray()).GetInt32());
    }
}
