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
        var projected=ClientTextureArchive.PreflightResources(source,Sha(wad),[new(PatchEntry,patch,Sha(patch),Sha(raw))],true);
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,patch,Sha(patch),Sha(raw))],true);
        Assert.Equal(receipt.Bytes,projected.Bytes);Assert.Equal(receipt.OutputSha256,projected.OutputSha256);Assert.Equal(receipt.Changes.ToArray(),projected.Changes.ToArray());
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

    [Fact]
    public void IndependentMarkerShardsComposeAndRejectInvalidIdentity()
    {
        var (raw,first,second)=Fixture();byte[] wad=Wad(raw,true);
        byte[] a=Patch("42"),b=Patch("99");
        string pa=ClientPoiFile.ShardPath(Entry,a),pb=ClientPoiFile.ShardPath(Entry,b);
        Assert.Equal(Entry+".patches/42.json",pa);Assert.Equal(Entry+".patches/99.json",pb);
        using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(pa,a,Sha(a),Sha(raw)),new(pb,b,Sha(b),Sha(raw))],true);
        byte[] expected=raw.ToArray();foreach(int at in new[]{first,second})
        {
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at),12.25f);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at+4),-4);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at+8),3);
        }
        Assert.Equal(expected,ReadPoi(output.ToArray()));Assert.Single(receipt.Changes);
        foreach(var replacements in new ClientResourceReplacement[][]{
            [new(pa,a,Sha(a)),new(pb,a,Sha(a))],
            [new(pa,a,Sha(a)),new(PatchEntry,b,Sha(b))],
            [new(pa,a,Sha(a),Sha(raw)),new(pb,b,Sha(b),new string('0',64))],
            [new(pa,a,Sha(a)),new(pa,a,Sha(a))]})
        {
            using var bad=new MemoryStream();
            Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(source,bad,Sha(wad),replacements,true));
            Assert.Equal(0,bad.Length);
        }
    }
    [Fact]
    public async Task SeparateMarkerModsComposeAndRespectAssetConflicts()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad");
        var (raw,first,second)=Fixture();byte[] wad=Wad(raw,true);File.WriteAllBytes(archive,wad);
        string tool=typeof(ClientPoiTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var profile=await Run("create","demo");
        foreach(var (id,goal) in new[]{("first-mark","42"),("second-mark","99"),("third-mark","42")})
        {
            string patch=Path.Combine(temp.Path,id+".json");File.WriteAllBytes(patch,Patch(goal));
            using var pack=await Run("create-resource",id,"GameData/Root.wad");
            using var add=await Run("add-client-poi-marker",id,patch,Entry);
            using var pin=await Run("pin-client-resource",id,archive,Sha(wad),add.RootElement.GetProperty("entry").GetString()!);
            using var attach=await Run("add-authored","demo",id);
            if(id!="third-mark"){using var enable=await Run("enable","demo",id);}
        }
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var preview=await Run("stage-assets","demo");Assert.Equal(2,preview.RootElement.GetProperty("entries").GetArrayLength());
        using var reference=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        using var build=await Run("build-client-pack","demo",revision,"GameData/Root.wad",archive,Sha(wad));
        var result=build.RootElement;string folder=result.GetProperty("packPath").GetString()!;
        string output=Path.Combine(folder,result.GetProperty("archives")[0].GetProperty("File").GetString()!);
        byte[] expected=raw.ToArray();foreach(int at in new[]{first,second})
        {
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at),12.25f);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at+4),-4);
            BinaryPrimitives.WriteSingleLittleEndian(expected.AsSpan(at+8),3);
        }
        Assert.Equal(expected,ReadPoi(File.ReadAllBytes(output)));
        using var verify=await Run("verify-client-pack","demo",revision,result.GetProperty("receiptSha256").GetString()!);
        using var third=await Run("enable","demo","third-mark");using var next=await Run("stage","demo");
        await Reject("stage-assets","demo");
        Assert.Equal(wad,File.ReadAllBytes(archive));
    }
}
