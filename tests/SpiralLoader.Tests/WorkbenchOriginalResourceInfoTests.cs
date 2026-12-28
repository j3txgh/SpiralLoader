// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchOriginalResourceInfoTests
{
    internal static byte[] MakePng()
    {
        using var stream=new MemoryStream();
        stream.Write(new byte[]{137,80,78,71,13,10,26,10});
        void Chunk(ReadOnlySpan<byte> name,byte[] data)
        {
            Span<byte> number=stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(number,(uint)data.Length);stream.Write(number);
            stream.Write(name);stream.Write(data);
            uint crc=uint.MaxValue;
            foreach(byte value in name.ToArray().Concat(data)){
                crc^=value;for(int bit=0;bit<8;bit++)crc=(crc&1)==0?crc>>1:(crc>>1)^0xedb88320u;
            }
            BinaryPrimitives.WriteUInt32BigEndian(number,~crc);stream.Write(number);
        }
        byte[] ihdr=new byte[13];BinaryPrimitives.WriteUInt32BigEndian(ihdr,2);BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4),1);
        ihdr[8]=8;ihdr[9]=6;Chunk("IHDR"u8,ihdr);
        using var compressed=new MemoryStream();
        using(var z=new ZLibStream(compressed,CompressionLevel.SmallestSize,true))z.Write(new byte[]{0,20,30,40,255,220,100,30,255});
        Chunk("IDAT"u8,compressed.ToArray());Chunk("IEND"u8,[]);return stream.ToArray();
    }
    internal static byte[] MakeDds()
    {
        byte[] bytes=new byte[144];"DDS "u8.CopyTo(bytes);
        void Set(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset),value);
        Set(4,124);Set(8,0x100f);Set(12,2);Set(16,2);Set(20,8);Set(28,1);Set(76,32);Set(80,0x41);
        Set(88,32);Set(92,0x00ff0000);Set(96,0x0000ff00);Set(100,0x000000ff);Set(104,0xff000000);Set(108,0x1000);
        new byte[]{10,20,230,255,200,70,10,255,50,180,80,255,180,20,120,255}.CopyTo(bytes,128);return bytes;
    }
    [Fact]
    public async Task InspectOwnStagedTextureHeadersWithoutReadingGameArchives()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workspace");
        string tool=typeof(WorkbenchOriginalResourceInfoTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.NotEqual(0,r.ExitCode);
        }
        using var init=await Run("init");using var pack=await Run("create-resource","my-art","Original/Art.wad");
        string folder=pack.RootElement.GetProperty("assetsFolder").GetString()!;
        byte[] png=MakePng(),broken=(byte[])png.Clone();broken[29]^=1;
        File.WriteAllBytes(Path.Combine(folder,"original.png"),png);
        File.WriteAllBytes(Path.Combine(folder,"broken.png"),broken);
        File.WriteAllBytes(Path.Combine(folder,"original.dds"),MakeDds());
        File.WriteAllBytes(Path.Combine(folder,"truncated.dds"),MakeDds()[..40]);
        File.WriteAllText(Path.Combine(folder,"note.txt"),"My authored note.");
        using var profile=await Run("create","demo");using var add=await Run("add-authored","demo","my-art");
        using var enable=await Run("enable","demo","my-art");using var stage=await Run("stage","demo");
        string rev=stage.RootElement.GetProperty("revision").GetString()!;
        async Task Check(string entry,string status,int? w,int? h){
            using var result=await Run("inspect-original","demo","Original/Art.wad",entry,rev);
            var texture=result.RootElement.GetProperty("texture");
            Assert.Equal(status,texture.GetProperty("headerStatus").GetString());
            Assert.Equal(w,texture.GetProperty("width").ValueKind==JsonValueKind.Null?(int?)null:texture.GetProperty("width").GetInt32());
            Assert.Equal(h,texture.GetProperty("height").ValueKind==JsonValueKind.Null?(int?)null:texture.GetProperty("height").GetInt32());
        }
        await Check("original.png","header-valid",2,1);
        await Check("broken.png","invalid-header",null,null);
        await Check("original.dds","header-valid",2,2);
        await Check("truncated.dds","invalid-header",null,null);
        await Check("note.txt","not-inspected",null,null);
        await Reject("inspect-original","demo","Original/Art.wad","../note.txt",rev);
        await Reject("inspect-original","demo","Original/Art.wad","original.png",new string('0',32));
        await Reject("inspect-original","demo","Original/Art.wad","missing.png",rev);
    }
}
