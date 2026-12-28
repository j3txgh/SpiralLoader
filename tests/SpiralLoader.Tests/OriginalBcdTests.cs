// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Text;
using System.Text.Json;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class OriginalBcdTests
{
    const string Example="""
    {"schema":1,"shapes":[
      {"name":"floor","kind":"box","material":"OriginalStone","position":[2,3,4],"categoryFlags":1,"collisionFlags":3,"size":[10,8,1]},
      {"name":"orb","kind":"sphere","material":"OriginalGlass","position":[0,0,5],"categoryFlags":1,"collisionFlags":1,"radius":2},
      {"name":"ramp","kind":"mesh","material":"OriginalStone","position":[0,0,0],"categoryFlags":1,"collisionFlags":2,
       "vertices":[[0,0,0],[1,0,0],[0,1,0]],"triangles":[[0,1,2]]}
    ]}
    """;
    static byte[] Source(string text=Example)=>Encoding.UTF8.GetBytes(text);
    [Fact]
    public void OriginalShapesWriteKnownBinaryLayoutAndComputedNormals()
    {
        byte[] result=OriginalBcdGeometry.Build(Source());
        Assert.Equal(result,OriginalBcdGeometry.Build(Source()));
        using var stream=new MemoryStream(result);using var r=new BinaryReader(stream);
        string Str()=>Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadUInt32()));
        float[] Vec(int n)=>Enumerable.Range(0,n).Select(_=>r.ReadSingle()).ToArray();
        void Header(uint type,uint category,uint flags){Assert.Equal(type,r.ReadUInt32());Assert.Equal(category,r.ReadUInt32());Assert.Equal(flags,r.ReadUInt32());}
        void Geometry(string name,string material,float[] position,uint type)
        {
            Assert.Equal(name,Str());Assert.Equal(new float[]{1,0,0,0,1,0,0,0,1},Vec(9));Assert.Equal(position,Vec(3));
            Assert.Equal(1,r.ReadSingle());Assert.Equal(material,Str());Assert.Equal(type,r.ReadUInt32());
        }
        Assert.Equal(3u,r.ReadUInt32());
        Header(0,1,3);Geometry("floor","OriginalStone",[2,3,4],0);Assert.Equal(new float[]{10,8,1},Vec(3));
        Header(2,1,1);Geometry("orb","OriginalGlass",[0,0,5],2);Assert.Equal(2,r.ReadSingle());
        Header(6,1,2);Assert.Equal(3u,r.ReadUInt32());Assert.Equal(1u,r.ReadUInt32());
        Assert.Equal(new float[]{0,0,0,1,0,0,0,1,0},Vec(9));
        Assert.Equal(new uint[]{0,1,2},Enumerable.Range(0,3).Select(_=>r.ReadUInt32()).ToArray());Assert.Equal(new float[]{0,0,1},Vec(3));
        Geometry("ramp","OriginalStone",[0,0,0],6);Assert.Equal(stream.Length,stream.Position);
    }
    [Theory]
    [InlineData("bad-index")]
    [InlineData("duplicate-index")]
    [InlineData("degenerate")]
    [InlineData("negative-size")]
    [InlineData("bad-radius")]
    [InlineData("nonstatic-flags")]
    [InlineData("nonfinite")]
    [InlineData("duplicate-name")]
    [InlineData("unknown-field")]
    public void RejectsInvalidOrNonStaticOriginalGeometry(string bad)
    {
        string json=bad switch{
            "bad-index"=>Example.Replace("[0,1,2]","[0,1,3]"),
            "duplicate-index"=>Example.Replace("[0,1,2]","[0,1,1]"),
            "degenerate"=>Example.Replace("[0,1,0]","[2,0,0]"),
            "negative-size"=>Example.Replace("[10,8,1]","[10,-8,1]"),
            "bad-radius"=>Example.Replace("\"radius\":2","\"radius\":0"),
            "nonstatic-flags"=>Example.Replace("\"collisionFlags\":3","\"collisionFlags\":256"),
            "nonfinite"=>Example.Replace("[2,3,4]","[2,3,1e100]"),
            "duplicate-name"=>Example.Replace("\"orb\"","\"Floor\""),
            _=>Example.Replace("\"kind\":\"box\"","\"kind\":\"box\",\"extra\":true")};
        Assert.Throws<InvalidDataException>(()=>OriginalBcdGeometry.Build(Source(json)));
    }
    [Fact]
    public async Task OriginalGeometryCanBePackagedWithoutAnyBaseGameData()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),json=Path.Combine(temp.Path,"original.json");
        File.WriteAllText(json,Example);
        string tool=typeof(OriginalBcdTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        using var init=await Run("init");using var pack=await Run("create-resource","original-map","GameData/OriginalMap.wad");
        using var built=await Run("build-original-bcd","original-map",json,"Maps/OriginalMap.bcd");
        byte[] bcd=File.ReadAllBytes(built.RootElement.GetProperty("resourcePath").GetString()!);Assert.Equal(OriginalBcdGeometry.Build(Source()),bcd);
        using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","original-map");using var enable=await Run("enable","demo","original-map");
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var wad=await Run("build-wad","demo","GameData/OriginalMap.wad",revision);
        using var readback=await Run("verify-wad","demo","GameData/OriginalMap.wad",revision);
        using var file=File.OpenRead(wad.RootElement.GetProperty("archivePath").GetString()!);using var r=new BinaryReader(file);
        Assert.Equal("KIWAD",Encoding.ASCII.GetString(r.ReadBytes(5)));Assert.Equal(1u,r.ReadUInt32());Assert.Equal(1u,r.ReadUInt32());uint offset=r.ReadUInt32();
        Assert.Equal((uint)bcd.Length,r.ReadUInt32());Assert.Equal((uint)bcd.Length,r.ReadUInt32());Assert.False(r.ReadBoolean());_=r.ReadUInt32();Assert.Equal("Maps/OriginalMap.bcd\0",Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32())));
        Assert.Equal(offset,(uint)file.Position);Assert.Equal(bcd,r.ReadBytes(bcd.Length));Assert.Equal(file.Position,file.Length);
        Assert.Equal(Example,File.ReadAllText(json));
    }
}
