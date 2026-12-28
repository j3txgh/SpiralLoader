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
}
