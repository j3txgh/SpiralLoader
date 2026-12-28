// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class ClientPoiTests
{
    const string Entry="Maps/OriginalFixture.poi",PatchEntry=Entry+".patch.json";
    static string Sha(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    static byte[] Patch(string id="42")=>JsonSerializer.SerializeToUtf8Bytes(new{schema=1,markers=new[]{new{id,position=new[]{12.25f,-4f,3f}}}});
    static (byte[] Data,int First,int Second) Fixture()
    {
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
        void Str(string s){var data=Encoding.UTF8.GetBytes(s);w.Write((uint)data.Length);w.Write(data);}
        void Vector(float x,float y,float z){w.Write(x);w.Write(y);w.Write(z);}
        w.Write(2u);Str("Original zone A");Str("Original zone B");
        w.Write(2u);
        w.Write(42ul);w.Write(false);w.Write((ushort)0);w.Write(1001ul);int first=(int)stream.Position;Vector(1,2,3);w.Write(true);w.Write(false);
        w.Write(99ul);w.Write(true);w.Write((ushort)1);w.Write(1002ul);int second=(int)stream.Position;Vector(4,5,6);w.Write(false);w.Write(true);
        w.Write(1u);w.Write(0u);w.Write(2u);w.Write(1001ul);w.Write(1002ul);
        w.Write(1u);w.Write(0u);w.Write(1u);Str("Original zone B");Vector(70,80,90);
        w.Write(1u);w.Write(42ul);w.Write(2u);w.Write(123u);w.Write(456u);
        w.Write(2u);w.Write(0u);Str("Original mob A");w.Write(0u);Str("Original mob B");
        return(stream.ToArray(),first,second);
    }
    static byte[] Wad(byte[] raw,bool packed)
    {
        byte[] data=raw;if(packed){using var p=new MemoryStream();using(var z=new ZLibStream(p,CompressionLevel.Optimal,true))z.Write(raw);data=p.ToArray();}
        uint crc=uint.MaxValue;foreach(byte b in data){crc^=b;for(int i=0;i<8;i++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}crc=~crc;
        byte[] name=Encoding.UTF8.GetBytes(Entry+"\0");int start=14+21+name.Length;
        using var file=new MemoryStream();using var w=new BinaryWriter(file);
        w.Write("KIWAD"u8);w.Write(2u);w.Write(1u);w.Write((byte)0);
        w.Write((uint)start);w.Write((uint)raw.Length);w.Write((uint)data.Length);w.Write(packed);w.Write(crc);w.Write(name.Length);w.Write(name);w.Write(data);
        return file.ToArray();
    }
    static byte[] ReadPoi(byte[] wad)
    {
        int offset=(int)BinaryPrimitives.ReadUInt32LittleEndian(wad.AsSpan(14)),length=(int)BinaryPrimitives.ReadUInt32LittleEndian(wad.AsSpan(22));
        byte[] data=wad.AsSpan(offset,length).ToArray();if(wad[26]==0)return data;
        using var input=new MemoryStream(data);using var z=new ZLibStream(input,CompressionMode.Decompress);using var output=new MemoryStream();z.CopyTo(output);return output.ToArray();
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PatchesOnlyExistingMarkerCoordinatesAndRetainsAllOtherSections(bool packed)
    {
        var (raw,first,second)=Fixture();
        byte[] expected=raw.ToArray();
        BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(first),12.25f);
        BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(first+4),-4);
        BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(first+8),3);
        byte[] wad=Wad(raw,packed),before=wad.ToArray(),patch=Patch();
        using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        var meta=ClientTextureArchive.InspectPoi(source,Sha(wad),Entry,0);
        Assert.Equal(2,meta.Zones);Assert.Equal(2,meta.Goals);
        Assert.Equal(new[]{new ClientPoiMarker("42",0),new ClientPoiMarker("99",1)},meta.Markers);
        Assert.Equal(Sha(raw),meta.PoiSha256);
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,patch,Sha(patch),Sha(raw))],true);
        Assert.Equal(expected,ReadPoi(output.ToArray()));Assert.Equal(before,wad);
        Assert.Equal(raw.AsSpan(second).ToArray(),expected.AsSpan(second).ToArray());
        Assert.Equal(Sha(expected),Assert.Single(receipt.Changes).PatchedSha256);
    }
    [Theory]
    [InlineData("unknown-id")]
    [InlineData("duplicate-id")]
    [InlineData("teleport-field")]
    [InlineData("bad-position")]
    [InlineData("truncated")]
    [InlineData("trailing")]
    [InlineData("bad-count")]
    [InlineData("disabled")]
    public void RejectsMalformedOrUnsupportedPoiBeforeOutput(string problem)
    {
        byte[] raw=Fixture().Data;
        byte[] patch=problem switch{
            "unknown-id"=>Patch("999"),
            "duplicate-id"=>"{\"schema\":1,\"markers\":[{\"id\":\"42\",\"position\":[1,2,3]},{\"id\":\"42\",\"position\":[3,4,5]}]}"u8.ToArray(),
            "teleport-field"=>"{\"schema\":1,\"markers\":[{\"id\":\"42\",\"position\":[1,2,3],\"teleport\":true}]}"u8.ToArray(),
            "bad-position"=>"{\"schema\":1,\"markers\":[{\"id\":\"42\",\"position\":[1,2,1e80]}]}"u8.ToArray(),_=>Patch()};
        if(problem=="truncated")raw=raw[..^1];if(problem=="trailing")raw=[..raw,0];if(problem=="bad-count")BinaryPrimitives.WriteUInt32LittleEndian(raw,uint.MaxValue);
        byte[] wad=Wad(raw,true);using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,patch,Sha(patch))],problem!="disabled"));
        Assert.Equal(0,output.Length);
    }

    [Fact]
    public async Task ActualClientPackDeliversOriginalPoiMarkerPatch()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad"),patch=Path.Combine(temp.Path,"original-markers.json");
        var (raw,first,_)=Fixture();byte[] wad=Wad(raw,true);File.WriteAllBytes(archive,wad);File.WriteAllBytes(patch,Patch());
        string tool=typeof(ClientPoiTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        using var init=await Run("init");using var pack=await Run("create-resource","marker-art","GameData/Root.wad");
        using var info=await Run("inspect-client-poi",archive,Sha(wad),Entry);
        Assert.Equal("42",info.RootElement.GetProperty("target").GetProperty("Markers")[0].GetProperty("Id").GetString());
        Assert.DoesNotContain("Original zone A",info.RootElement.GetRawText());
        using var add=await Run("add-original-resource","marker-art",patch,PatchEntry);
        using var pin=await Run("pin-client-resource","marker-art",archive,Sha(wad),PatchEntry);
        using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","marker-art");using var enable=await Run("enable","demo","marker-art");
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var match=await Run("match-wad","demo","GameData/Root.wad",archive);Assert.Equal(1,match.RootElement.GetProperty("exactReplacements").GetInt32());
        using var reference=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        using var built=await Run("build-client-pack","demo",revision,"GameData/Root.wad",archive,Sha(wad));
        var result=built.RootElement;string folder=result.GetProperty("packPath").GetString()!,sha=result.GetProperty("receiptSha256").GetString()!;
        string output=Path.Combine(folder,result.GetProperty("archives")[0].GetProperty("File").GetString()!);
        byte[] expected=raw.ToArray();BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(first),12.25f);BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(first+4),-4);
        Assert.Equal(expected,ReadPoi(File.ReadAllBytes(output)));Assert.Equal(wad,File.ReadAllBytes(archive));
        using var verified=await Run("verify-client-pack","demo",revision,sha);
    }
}
