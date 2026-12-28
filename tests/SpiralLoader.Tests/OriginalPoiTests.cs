// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text;
using System.Text.Json;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class OriginalPoiTests
{
    const string Example="""
    {"schema":1,"zones":["Original north","Original south Δ"],"markers":[
      {"id":"42","zone":0,"templateId":"1001","position":[1,2,3]},
      {"id":"18446744073709551615","zone":1,"templateId":"1002","position":[4,5,6]}
    ]}
    """;
    static byte[] Json(string text=Example)=>Encoding.UTF8.GetBytes(text);
    [Fact]
    public void ProducesOriginalPassiveMarkersWithEmptyNonMarkerSections()
    {
        byte[] bytes=OriginalPoiFile.Build(Json());Assert.Equal(bytes,OriginalPoiFile.Build(Json()));
        var info=ClientPoiFile.Parse(bytes).Describe(0);
        Assert.Equal(2,info.Zones);Assert.Equal(2,info.Goals);
        Assert.Equal(new[]{new ClientPoiMarker("42",0),new ClientPoiMarker("18446744073709551615",1)},info.Markers);
        using var stream=new MemoryStream(bytes);using var r=new BinaryReader(stream);
        string Str()=>Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadUInt32()));
        Assert.Equal(2u,r.ReadUInt32());Assert.Equal("Original north",Str());Assert.Equal("Original south Δ",Str());Assert.Equal(2u,r.ReadUInt32());
        void Marker(ulong id,ushort zone,ulong template,float[] position)
        {
            Assert.Equal(id,r.ReadUInt64());Assert.True(r.ReadBoolean());Assert.Equal(zone,r.ReadUInt16());Assert.Equal(template,r.ReadUInt64());
            Assert.Equal(position,Enumerable.Range(0,3).Select(_=>r.ReadSingle()).ToArray());Assert.False(r.ReadBoolean());Assert.False(r.ReadBoolean());
        }
        Marker(42,0,1001,[1,2,3]);Marker(ulong.MaxValue,1,1002,[4,5,6]);
        Assert.Equal(new uint[]{0,0,0,0},Enumerable.Range(0,4).Select(_=>r.ReadUInt32()).ToArray());Assert.Equal(stream.Length,stream.Position);
    }
    [Theory]
    [InlineData("duplicate-zone")]
    [InlineData("duplicate-marker")]
    [InlineData("invalid-zone")]
    [InlineData("zero-template")]
    [InlineData("invalid-id")]
    [InlineData("nonfinite")]
    [InlineData("teleporter")]
    [InlineData("interaction")]
    public void RejectsInvalidOrUnsupportedOriginalData(string bad)
    {
        string json=bad switch{
            "duplicate-zone"=>Example.Replace("Original south Δ","original NORTH"),
            "duplicate-marker"=>Example.Replace("18446744073709551615","42"),
            "invalid-zone"=>Example.Replace("\"zone\":1","\"zone\":2"),
            "zero-template"=>Example.Replace("\"1001\"","\"0\""),
            "invalid-id"=>Example.Replace("\"42\"","\"0042\""),
            "nonfinite"=>Example.Replace("[4,5,6]","[4,5,1e100]"),
            "teleporter"=>Example.Replace("\"schema\":1","\"schema\":1,\"teleporters\":[]"),
            _=>Example.Replace("\"zone\":0","\"zone\":0,\"interactable\":true")};
        Assert.Throws<InvalidDataException>(()=>OriginalPoiFile.Build(Json(json)));
    }
    [Fact]
    public async Task OriginalPoiAuthoringProducesIndependentOriginalOnlyWad()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),source=Path.Combine(temp.Path,"markers.json");
        File.WriteAllText(source,Example);
        string tool=typeof(OriginalPoiTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        using var init=await Run("init");using var pack=await Run("create-resource","original-zone","GameData/OriginalZone.wad");
        using var poi=await Run("build-original-poi","original-zone",source,"Maps/OriginalZone.poi");
        byte[] original=File.ReadAllBytes(poi.RootElement.GetProperty("resourcePath").GetString()!);
        Assert.Equal(OriginalPoiFile.Build(Json()),original);
        using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","original-zone");using var enable=await Run("enable","demo","original-zone");
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var wad=await Run("build-wad","demo","GameData/OriginalZone.wad",revision);
        using var verify=await Run("verify-wad","demo","GameData/OriginalZone.wad",revision);
        using var file=File.OpenRead(wad.RootElement.GetProperty("archivePath").GetString()!);using var reader=new BinaryReader(file);
        Assert.Equal("KIWAD",Encoding.ASCII.GetString(reader.ReadBytes(5)));Assert.Equal(1u,reader.ReadUInt32());Assert.Equal(1u,reader.ReadUInt32());
        uint offset=reader.ReadUInt32();file.Position=offset;Assert.Equal(original,reader.ReadBytes(original.Length));Assert.Equal(file.Length,file.Position);
        Assert.Equal(Example,File.ReadAllText(source));
    }
}
