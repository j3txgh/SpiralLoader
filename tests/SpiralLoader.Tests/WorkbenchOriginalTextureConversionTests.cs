// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;
using SpiralLoader.Workbench.Desktop;

namespace SpiralLoader.Tests;

public sealed class WorkbenchOriginalTextureConversionTests
{
    static (byte[] png,byte[] expected) FilteredRgba()
    {
        const int width=2,height=5,bpp=4,stride=width*bpp;
        var raw=Enumerable.Range(0,stride*height).Select(i=>(byte)((i*29+17)&255)).ToArray();
        var filtered=new byte[(stride+1)*height];
        static int Paeth(int a,int b,int c){
            int p=a+b-c,pa=Math.Abs(p-a),pb=Math.Abs(p-b),pc=Math.Abs(p-c);
            return pa<=pb&&pa<=pc?a:pb<=pc?b:c;
        }
        for(int y=0;y<height;y++){
            filtered[y*(stride+1)]=(byte)y;
            for(int x=0;x<stride;x++){
                int a=x>=bpp?raw[y*stride+x-bpp]:0,b=y>0?raw[(y-1)*stride+x]:0,c=y>0&&x>=bpp?raw[(y-1)*stride+x-bpp]:0;
                int predictor=y switch{0=>0,1=>a,2=>b,3=>(a+b)/2,_=>Paeth(a,b,c)};
                filtered[y*(stride+1)+1+x]=unchecked((byte)(raw[y*stride+x]-predictor));
            }
        }
        using var png=new MemoryStream();
        png.Write(new byte[]{137,80,78,71,13,10,26,10});
        void Chunk(ReadOnlySpan<byte> name,byte[] data){
            Span<byte> n=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(n,(uint)data.Length);png.Write(n);png.Write(name);png.Write(data);
            uint crc=uint.MaxValue;foreach(byte value in name.ToArray().Concat(data)){crc^=value;for(int i=0;i<8;i++)crc=(crc&1)==0?crc>>1:(crc>>1)^0xedb88320u;}
            BinaryPrimitives.WriteUInt32BigEndian(n,~crc);png.Write(n);
        }
        byte[] header=new byte[13];BinaryPrimitives.WriteUInt32BigEndian(header,width);BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4),height);header[8]=8;header[9]=6;
        Chunk("IHDR"u8,header);
        using var compressed=new MemoryStream();using(var z=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))z.Write(filtered);
        byte[] payload=compressed.ToArray();Chunk("IDAT"u8,payload[..(payload.Length/2)]);Chunk("IDAT"u8,payload[(payload.Length/2)..]);Chunk("IEND"u8,[]);
        byte[] expected=(byte[])raw.Clone();for(int i=0;i<expected.Length;i+=4)(expected[i],expected[i+2])=(expected[i+2],expected[i]);
        return(png.ToArray(),expected);
    }

    [Fact]
    public async Task ConvertOwnPngFiltersToDdsWithExactPixelsAndNoOverwrite()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workbench");
        string tool=typeof(WorkbenchOriginalTextureConversionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var initial=await Run("init");using var pack=await Run("create-resource","my-art","Original/Art.wad");
        var fixture=FilteredRgba();string source=Path.Combine(temp.Path,"my-original.png");File.WriteAllBytes(source,fixture.png);
        string broken=Path.Combine(temp.Path,"broken.png");byte[] corrupted=(byte[])fixture.png.Clone();corrupted[29]^=1;File.WriteAllBytes(broken,corrupted);
        await Reject("convert-original-png","my-art",broken,"bad.dds");
        await Reject("convert-original-png","my-art",source,"../outside.dds");
        await Reject("convert-original-png","my-art",source,"unexpected.png");
        using var convert=await Run("convert-original-png","my-art",source,"textures/new.dds");
        string output=convert.RootElement.GetProperty("resourcePath").GetString()!;
        byte[] dds=File.ReadAllBytes(output);
        Assert.Equal(fixture.expected,OriginalDdsPixels.Decode(dds,2,5));
        Assert.Equal(fixture.png,File.ReadAllBytes(source));
        await Reject("convert-original-png","my-art",source,"textures/new.dds");
        Assert.Equal(dds,File.ReadAllBytes(output));
        string tiny=Path.Combine(temp.Path,"tiny.png");File.WriteAllBytes(tiny,WorkbenchOriginalResourceInfoTests.MakePng());
        using var mip=await Run("convert-original-png","my-art",tiny,"textures/mips.dds","mipmaps");
        Assert.Equal(2,mip.RootElement.GetProperty("conversion").GetProperty("mipLevels").GetInt32());
        byte[] mipFile=File.ReadAllBytes(mip.RootElement.GetProperty("resourcePath").GetString()!);
        Assert.Equal(140,mipFile.Length);Assert.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(mipFile.AsSpan(28)));
        Assert.Equal(new byte[]{35,65,120,255},mipFile[136..]);
        using var inventory=await Run("list-authored-resources","my-art");
        Assert.Equal(2,inventory.RootElement.GetProperty("authoredResources").GetArrayLength());
        using var profiles=await Run("list");Assert.Empty(profiles.RootElement.EnumerateArray());
    }

    [Theory]
    [InlineData("bc1", 8, "DXT1", 0)]
    [InlineData("bc2", 16, "DXT3", 8)]
    [InlineData("bc3", 16, "DXT5", 19)]
    public async Task OriginalCompressedArtHasCompleteMipsAndDecodes(string format,int blockBytes,string fourCc,int alphaError)
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workbench");
        string tool=typeof(WorkbenchOriginalTextureConversionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args)
        {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        using var initial=await Run("init"); using var pack=await Run("create-resource","my-art","Root.wad");
        var fixture=FilteredRgba();
        string source=Path.Combine(temp.Path,"original.png");
        File.WriteAllBytes(source,fixture.png);
        var invalid=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"convert-original-png","my-art",source,"bad.dds","bc1","bc3"]);
        Assert.NotEqual(0,invalid.ExitCode);
        using var first=await Run("convert-original-png","my-art",source,"textures/a.dds",format,"mipmaps");
        using var second=await Run("convert-original-png","my-art",source,"textures/b.dds","mipmaps",format);
        byte[] encoded=File.ReadAllBytes(first.RootElement.GetProperty("resourcePath").GetString()!);
        Assert.Equal(encoded,File.ReadAllBytes(second.RootElement.GetProperty("resourcePath").GetString()!));
        Assert.Equal(128+4*blockBytes,encoded.Length); // 2x5, 1x2, 1x1
        Assert.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(28)));
        Assert.Equal(4u,BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(80)));
        Assert.Equal(fourCc,System.Text.Encoding.ASCII.GetString(encoded,84,4));
        byte[] pixels=OriginalDdsPixels.Decode(encoded,2,5);
        for(int i=0;i<pixels.Length;i+=4)
        {
            int expected=format=="bc1"?(fixture.expected[i+3]>=128?255:0):fixture.expected[i+3];
            Assert.InRange(Math.Abs(expected-pixels[i+3]),0,alphaError);
        }
        Assert.Equal(fixture.png,File.ReadAllBytes(source));
        // Every small mip has the exact block count; decode independently after isolating it.
        int pos=128+2*blockBytes;
        foreach(int h in new[]{2,1})
        {
            byte[] mip = new byte[128+blockBytes];
            encoded.AsSpan(0,128).CopyTo(mip);
            BinaryPrimitives.WriteUInt32LittleEndian(mip.AsSpan(12),(uint)h);
            BinaryPrimitives.WriteUInt32LittleEndian(mip.AsSpan(16),1);
            encoded.AsSpan(pos,blockBytes).CopyTo(mip.AsSpan(128));
            Assert.Equal(h*4,OriginalDdsPixels.Decode(mip,1,h).Length);
            pos+=blockBytes;
        }
        Assert.Equal(encoded.Length,pos);
        // Deliver the CLI-authored texture through the actual client archive pipeline.
        byte[] original = (byte[])encoded.Clone();
        Array.Clear(original,128,original.Length-128);
        using var originalPacked=new MemoryStream();
        using(var z=new ZLibStream(originalPacked,CompressionLevel.Optimal,true))z.Write(original);
        byte[] compressed=originalPacked.ToArray(), name=System.Text.Encoding.UTF8.GetBytes("textures/a.dds\0");
        uint crc=0;
        foreach(byte v in compressed){crc^=v;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}
        using var wad=new MemoryStream();using(var writer=new BinaryWriter(wad,System.Text.Encoding.UTF8,true))
        {
            writer.Write("KIWAD"u8);writer.Write(2u);writer.Write(1u);writer.Write((byte)0);
            writer.Write((uint)(14+21+name.Length));writer.Write((uint)original.Length);writer.Write((uint)compressed.Length);
            writer.Write(true);writer.Write(crc);writer.Write(name.Length);writer.Write(name);writer.Write(compressed);
        }
        byte[] baseBytes=wad.ToArray();
        string Hash(byte[] b)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
        using var baseStream=new MemoryStream(baseBytes,false);using var output=new MemoryStream();
        var receipt=SpiralLoader.Runtime.Assets.ClientTextureArchive.Build(baseStream,output,Hash(baseBytes),
            [new("textures/a.dds",encoded,Hash(encoded))]);
        byte[] delivered=output.ToArray();
        int start=(int)BinaryPrimitives.ReadUInt32LittleEndian(delivered.AsSpan(14));
        int size=(int)BinaryPrimitives.ReadUInt32LittleEndian(delivered.AsSpan(22));
        using var packedStream=new MemoryStream(delivered,start,size);using var inflated=new ZLibStream(packedStream,CompressionMode.Decompress);
        using var actual=new MemoryStream();inflated.CopyTo(actual);
        Assert.Equal(encoded,actual.ToArray());
        Assert.Equal(baseBytes,wad.ToArray());
        Assert.Equal(Hash(encoded),Assert.Single(receipt.Changes).PatchedSha256);
    }

    static byte[] TargetDds(string format, bool noAlpha=false)
    {
        bool bc=format.StartsWith("bc",StringComparison.Ordinal);
        int blockBytes=format=="bc1"?8:16;
        byte[] dds=new byte[128+(bc?3*blockBytes:48)]; // Partial chain: 2x5 and 1x2.
        "DDS "u8.CopyTo(dds);
        void Set(int at,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(at),value);
        Set(4,124);Set(8,bc?0xa1007u:0x2100fu);Set(12,5);Set(16,2);Set(20,bc?(uint)(2*blockBytes):8);Set(28,2);
        Set(76,32);Set(80,bc?4u:noAlpha?0x40u:0x41u);Set(108,0x401008);
        if(bc)Set(84,format switch{"bc1"=>0x31545844u,"bc2"=>0x33545844u,_=>0x35545844u});
        else{Set(88,32);Set(92,format=="rgba8"?0xffu:0xff0000u);Set(96,0xff00);Set(100,format=="rgba8"?0xff0000u:0xffu);Set(104,noAlpha?0u:0xff000000u);}
        return dds;
    }

    static byte[] TextureWad(byte[] dds,string entry="gui/target.dds")
    {
        using var packed=new MemoryStream();using(var z=new ZLibStream(packed,CompressionLevel.Optimal,true))z.Write(dds);
        byte[] compressed=packed.ToArray(),name=System.Text.Encoding.UTF8.GetBytes(entry+"\0");
        uint crc=0;foreach(byte v in compressed){crc^=v;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}
        using var wad=new MemoryStream();using(var w=new BinaryWriter(wad,System.Text.Encoding.UTF8,true)){
            w.Write("KIWAD"u8);w.Write(2u);w.Write(1u);w.Write((byte)0);
            w.Write((uint)(14+21+name.Length));w.Write((uint)dds.Length);w.Write((uint)compressed.Length);w.Write(true);w.Write(crc);w.Write(name.Length);w.Write(name);w.Write(compressed);
        }
        return wad.ToArray();
    }

    [Theory]
    [InlineData("bc1")]
    [InlineData("bc2")]
    [InlineData("bc3")]
    [InlineData("rgba8")]
    [InlineData("bgra8")]
    public async Task ClientPngMatchesVerifiedTargetPartialMipChainAndActualArchiveDelivery(string format)
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"target-workbench");
        string tool=typeof(WorkbenchOriginalTextureConversionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        var fixture=FilteredRgba();string png=Path.Combine(temp.Path,"original.png"),archive=Path.Combine(temp.Path,"Root.wad");
        File.WriteAllBytes(png,fixture.png);byte[] original=TargetDds(format),wad=TextureWad(original);File.WriteAllBytes(archive,wad);
        string Hash(byte[] b)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();string hash=Hash(wad);
        using var init=await Run("init");using var pack=await Run("create-resource","target-art","GameData/Root.wad");
        using var target=await Run("inspect-client-texture",archive,hash,"gui/target.dds");
        var layout=target.RootElement.GetProperty("target").GetProperty("Layout");
        Assert.Equal(format,layout.GetProperty("Format").GetString());Assert.Equal(2,layout.GetProperty("Mips").GetInt32());
        await Reject("inspect-client-texture",archive,new string('0',64),"gui/target.dds");
        await Reject("inspect-client-texture",archive,hash,"gui/Target.dds");
        await Reject("convert-client-png","target-art",png,archive,hash,"gui/new.dds");
        string tiny=Path.Combine(temp.Path,"tiny.png");File.WriteAllBytes(tiny,WorkbenchOriginalResourceInfoTests.MakePng());
        await Reject("convert-client-png","target-art",tiny,archive,hash,"gui/target.dds");
        using var converted=await Run("convert-client-png","target-art",png,archive,hash,"gui/target.dds");
        string dest=converted.RootElement.GetProperty("resourcePath").GetString()!;byte[] dds=File.ReadAllBytes(dest);
        Assert.Equal(original.Length,dds.Length);Assert.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(28)));
        Assert.Equal(original.AsSpan(20,4).ToArray(),dds.AsSpan(20,4).ToArray());Assert.Equal(original.AsSpan(80,28).ToArray(),dds.AsSpan(80,28).ToArray());
        Assert.NotEqual(original[128..],dds[128..]);
        if(format is "bgra8" or "rgba8")Assert.Equal(fixture.expected,OriginalDdsPixels.Decode(dds,2,5));
        await Reject("convert-client-png","target-art",png,archive,hash,"gui/target.dds");
        Assert.Equal(dds,File.ReadAllBytes(dest));Assert.Equal(wad,File.ReadAllBytes(archive));Assert.Equal(fixture.png,File.ReadAllBytes(png));
        using var profile=await Run("create","demo");using var add=await Run("add-authored","demo","target-art");
        using var enable=await Run("enable","demo","target-art");using var stage=await Run("stage","demo");
        string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var pin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        using var materialized=await Run("build-client-textures","demo","GameData/Root.wad",archive,hash,revision);
        string built=materialized.RootElement.GetProperty("archivePath").GetString()!;
        using var output=File.OpenRead(built);var info=SpiralLoader.Runtime.Assets.ClientTextureArchive.Inspect(output,
            materialized.RootElement.GetProperty("OutputSha256").GetString()!,"gui/target.dds");
        byte[] expected=original.ToArray();dds.AsSpan(128).CopyTo(expected.AsSpan(128));
        Assert.Equal(Hash(expected),info.TextureSha256);Assert.Equal(wad,File.ReadAllBytes(archive));
    }

    [Fact]
    public async Task ClientPngRefusesAlphaLossWrongArchiveAndBadCrcWithoutCreatingResource()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench");
        string tool=typeof(WorkbenchOriginalTextureConversionTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        string png=Path.Combine(temp.Path,"original.png"),archive=Path.Combine(temp.Path,"Root.wad"),wrong=Path.Combine(temp.Path,"Wrong.wad");
        File.WriteAllBytes(png,FilteredRgba().png);byte[] wad=TextureWad(TargetDds("bgra8",true));File.WriteAllBytes(archive,wad);File.WriteAllBytes(wrong,wad);
        string Hash(byte[] b)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
        using var init=await Run("init");using var pack=await Run("create-resource","target-art","Root.wad");
        await Reject("convert-client-png","target-art",png,wrong,Hash(wad),"gui/target.dds");
        await Reject("convert-client-png","target-art",png,archive,Hash(wad),"gui/target.dds");
        wad[14+13]^=1;File.WriteAllBytes(archive,wad);
        await Reject("inspect-client-texture",archive,Hash(wad),"gui/target.dds");
        using var inventory=await Run("list-authored-resources","target-art");Assert.Equal(0,inventory.RootElement.GetProperty("authoredResources").GetArrayLength());
    }
}
