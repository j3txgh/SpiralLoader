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

public sealed class ClientPcmSoundTests
{
    const string Entry = "Sound/OriginalEffect.wav";
    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    static uint Crc(byte[] bytes, bool native)
    {
        uint crc = native ? 0u : uint.MaxValue;
        foreach (byte b in bytes) { crc ^= b; for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xedb88320u ^ (crc >> 1) : crc >> 1; }
        return native ? crc : ~crc;
    }
    // Tiny non-musical numeric sample fixtures, never played or synthesized as music.
    static byte[] Wave(int frames = 6, int channels = 2, int rate = 16000, int sample = 7, bool ancillary = false, bool duplicate = false)
    {
        using var file = new MemoryStream(); using var writer = new BinaryWriter(file);
        writer.Write("RIFF"u8); writer.Write(0u); writer.Write("WAVE"u8);
        void Chunk(ReadOnlySpan<byte> name, byte[] data)
        { writer.Write(name); writer.Write((uint)data.Length); writer.Write(data); if ((data.Length & 1) != 0) writer.Write((byte)0); }
        using var fmt = new MemoryStream();using(var f = new BinaryWriter(fmt, Encoding.UTF8, true))
        { f.Write((ushort)1);f.Write((ushort)channels);f.Write((uint)rate);f.Write((uint)(rate * channels * 2));f.Write((ushort)(channels * 2));f.Write((ushort)16); }
        Chunk("fmt "u8,fmt.ToArray());
        if(ancillary)Chunk("JUNK"u8,[19,27,31]);
        byte[] pcm = new byte[frames * channels * 2];
        for(int i=0;i<pcm.Length/2;i++)BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i*2),(short)(sample+i));
        Chunk("data"u8,pcm);if(duplicate)Chunk("data"u8,pcm);if(ancillary)Chunk("LIST"u8,[11,12,13,14]);
        byte[] result=file.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4),(uint)(result.Length-8));return result;
    }
    static byte[] Wad(byte[] audio,bool compressed)
    {
        byte[] packed;
        if(compressed){using var stream=new MemoryStream();using(var z=new ZLibStream(stream,CompressionLevel.Optimal,true))z.Write(audio);packed=stream.ToArray();}
        else packed=audio;
        byte[] name=Encoding.UTF8.GetBytes(Entry+"\0"),otherName=Encoding.UTF8.GetBytes("Note.txt\0"),other="independent original fixture"u8.ToArray();
        int start=14+42+name.Length+otherName.Length;
        using var file=new MemoryStream();using var w=new BinaryWriter(file);
        w.Write("KIWAD"u8);w.Write(2u);w.Write(2u);w.Write((byte)0);
        void Record(byte[] raw,byte[] stored,byte[] n,int offset,bool pack)
        {w.Write((uint)offset);w.Write((uint)raw.Length);w.Write((uint)stored.Length);w.Write(pack);w.Write(Crc(stored,compressed));w.Write(n.Length);w.Write(n);}
        Record(audio,packed,name,start,compressed);Record(other,other,otherName,start+packed.Length,false);w.Write(packed);w.Write(other);return file.ToArray();
    }
    static byte[] ReadWave(byte[] archive)
    {
        int offset=(int)BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(14)),size=(int)BinaryPrimitives.ReadUInt32LittleEndian(archive.AsSpan(22));
        byte[] stored=archive.AsSpan(offset,size).ToArray();
        if(archive[26]==0)return stored;
        using var input=new MemoryStream(stored);using var z=new ZLibStream(input,CompressionMode.Decompress);using var output=new MemoryStream();z.CopyTo(output);return output.ToArray();
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacesOnlyPcmSamplesAndPreservesArchiveAndOriginalAncillaryChunks(bool compressed)
    {
        byte[] original=Wave(ancillary:true),authored=Wave(sample:-500,ancillary:false),baseWad=Wad(original,compressed),before=baseWad.ToArray();
        var sourceLayout=ClientPcmWave.Parse(original);var newLayout=ClientPcmWave.Parse(authored);
        byte[] expected=original.ToArray();authored.AsSpan(newLayout.DataOffset,newLayout.DataBytes).CopyTo(expected.AsSpan(sourceLayout.DataOffset));
        using var source=new MemoryStream(baseWad,false);using var output=new MemoryStream();
        var inspected=ClientTextureArchive.InspectSound(source,Sha(baseWad),Entry);
        Assert.Equal(sourceLayout,inspected.Layout);Assert.Equal(Sha(original),inspected.SoundSha256);
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(baseWad),[new(Entry,authored,Sha(authored))],true);
        byte[] result=output.ToArray();Assert.Equal(expected,ReadWave(result));Assert.Equal(before,baseWad);Assert.Equal(Sha(expected),Assert.Single(receipt.Changes).PatchedSha256);
        Assert.Equal(Sha(result),receipt.OutputSha256);
        if(!compressed)
        {
            int offset=(int)BinaryPrimitives.ReadUInt32LittleEndian(baseWad.AsSpan(14));byte[] desired=baseWad.ToArray();expected.CopyTo(desired,offset);
            BinaryPrimitives.WriteUInt32LittleEndian(desired.AsSpan(27),Crc(expected,false));Assert.Equal(desired,result);
        }
        else Assert.Equal(baseWad.AsSpan(31).ToArray(),result.AsSpan(31,baseWad.Length-31).ToArray());
    }
    [Fact]
    public void DeliversDdsAndPcmTogetherInOneVerifiedArchive()
    {
        byte[] dds=new byte[144];"DDS "u8.CopyTo(dds);
        void Set(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(offset),value);
        Set(4,124);Set(8,0x100f);Set(12,2);Set(16,2);Set(20,8);Set(28,1);Set(76,32);Set(80,0x41);Set(88,32);Set(92,0xff0000);Set(96,0xff00);Set(100,0xff);Set(104,0xff000000);Set(108,0x1000);
        byte[] newDds=dds.ToArray();Array.Fill(newDds,(byte)123,128,16);
        byte[] audio=Wave(ancillary:true),newAudio=Wave(sample:350);
        byte[] soundName=Encoding.UTF8.GetBytes(Entry+"\0"),textureName=Encoding.UTF8.GetBytes("Gui/Original.dds\0");
        int start=14+42+soundName.Length+textureName.Length;
        using var file=new MemoryStream();using(var w=new BinaryWriter(file,Encoding.UTF8,true)){
            w.Write("KIWAD"u8);w.Write(2u);w.Write(2u);w.Write((byte)0);
            void Record(byte[] name,byte[] data,int offset){w.Write((uint)offset);w.Write((uint)data.Length);w.Write((uint)data.Length);w.Write(false);w.Write(Crc(data,false));w.Write(name.Length);w.Write(name);}
            Record(soundName,audio,start);Record(textureName,dds,start+audio.Length);w.Write(audio);w.Write(dds);
        }
        byte[] wad=file.ToArray(),before=wad.ToArray();using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        var replacements=new ClientResourceReplacement[]{new(Entry,newAudio,Sha(newAudio)),new("Gui/Original.dds",newDds,Sha(newDds))};
        var projected=ClientTextureArchive.PreflightResources(source,Sha(wad),replacements,true);
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(wad),replacements,true);
        Assert.Equal(receipt.Bytes,projected.Bytes);Assert.Equal(receipt.OutputSha256,projected.OutputSha256);Assert.Equal(receipt.Changes.ToArray(),projected.Changes.ToArray());
        byte[] expectedAudio=audio.ToArray();var a=ClientPcmWave.Parse(audio);var b=ClientPcmWave.Parse(newAudio);newAudio.AsSpan(b.DataOffset,b.DataBytes).CopyTo(expectedAudio.AsSpan(a.DataOffset));
        byte[] expected=wad.ToArray();expectedAudio.CopyTo(expected,start);newDds.CopyTo(expected,start+audio.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(27),Crc(expectedAudio,false));
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(14+21+soundName.Length+13),Crc(newDds,false));
        Assert.Equal(expected,output.ToArray());Assert.Equal(before,wad);Assert.Equal(2,receipt.Changes.Count);Assert.Equal(Sha(expected),receipt.OutputSha256);
    }

    [Theory]
    [InlineData("rate")]
    [InlineData("channels")]
    [InlineData("frames")]
    [InlineData("duplicate")]
    [InlineData("truncated")]
    [InlineData("not-pcm")]
    [InlineData("hash")]
    [InlineData("disabled")]
    [InlineData("unknown")]
    public void RejectsUnsupportedSoundBeforeOutput(string problem)
    {
        byte[] authored=problem switch {"rate"=>Wave(rate:22050),"channels"=>Wave(channels:1),"frames"=>Wave(frames:5),"duplicate"=>Wave(duplicate:true),"truncated"=>Wave()[..^1],_=>Wave()};
        if(problem=="not-pcm")BinaryPrimitives.WriteUInt16LittleEndian(authored.AsSpan(20),3);
        byte[] archive=Wad(Wave(),true);using var source=new MemoryStream(archive,false);using var output=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(source,output,Sha(archive),
            [new(problem=="unknown"?"Sound/New.wav":Entry,authored,problem=="hash"?new string('0',64):Sha(authored))],problem!="disabled"));
        Assert.Equal(0,output.Length);
    }
    [Fact]
    public async Task ActualStagedResourceDeliverySupportsShortPcmWavWithoutTouchingBase()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad"),wav=Path.Combine(temp.Path,"my-effect.wav");
        byte[] original=Wave(ancillary:true),authored=Wave(sample:-100),wad=Wad(original,true);File.WriteAllBytes(archive,wad);File.WriteAllBytes(wav,authored);
        string tool=typeof(ClientPcmSoundTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var pack=await Run("create-resource","sound-pack","GameData/Root.wad");
        using var metadata=await Run("inspect-client-sound",archive,Sha(wad),Entry);
        var layout=metadata.RootElement.GetProperty("target").GetProperty("Layout");Assert.Equal(16000,layout.GetProperty("SampleRate").GetInt32());Assert.Equal(6,layout.GetProperty("Frames").GetInt32());
        await Reject("inspect-client-sound",archive,new string('0',64),Entry);
        using var add=await Run("add-original-resource","sound-pack",wav,Entry);using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","sound-pack");
        using var enable=await Run("enable","demo","sound-pack");using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var pin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        await Reject("build-client-textures","demo","GameData/Root.wad",archive,Sha(wad),revision);
        using var built=await Run("build-client-resources","demo","GameData/Root.wad",archive,Sha(wad),revision);string path=built.RootElement.GetProperty("archivePath").GetString()!;
        var target=ClientPcmWave.Parse(original);var input=ClientPcmWave.Parse(authored);byte[] expected=original.ToArray();authored.AsSpan(input.DataOffset,input.DataBytes).CopyTo(expected.AsSpan(target.DataOffset));
        Assert.Equal(expected,ReadWave(File.ReadAllBytes(path)));Assert.Equal(wad,File.ReadAllBytes(archive));Assert.Equal(authored,File.ReadAllBytes(wav));
        await Reject("build-client-resources","demo","GameData/Root.wad",archive,Sha(wad),revision);
    }

    static short[] Samples(byte[] wav)
    {
        var info=ClientPcmWave.Parse(wav);
        return Enumerable.Range(0,info.Frames*info.Channels).Select(i=>BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(info.DataOffset+i*2))).ToArray();
    }
    [Fact]
    public void FitsOriginalSoundLayoutWithoutBaseSamples()
    {
        byte[] original=Wave(frames:4,channels:1,rate:8000,sample:100,ancillary:true);
        var layout=ClientPcmWave.Parse(Wave(frames:8,channels:2,rate:16000,sample:-2000));
        byte[] fitted=ClientPcmWave.Fit(original,layout,"exact");
        Assert.Equal(new short[]{100,100,100,100,101,101,101,101,102,102,102,102,103,103,103,103},Samples(fitted));
        Assert.Equal(layout.Frames,ClientPcmWave.Parse(fitted).Frames);
        byte[] stereo=Wave(frames:4,channels:2,rate:16000,sample:200);
        var mono=ClientPcmWave.Parse(Wave(frames:2,channels:1,rate:8000));
        Assert.Equal(new short[]{201,205},Samples(ClientPcmWave.Fit(stereo,mono,"exact")));
        Assert.Equal(Samples(original),Samples(ClientPcmWave.Fit(original,ClientPcmWave.Parse(original),"exact")));
    }
    [Fact]
    public void PaddingAndTrimmingRequireExplicitDirectionAndFadeToSilence()
    {
        byte[] original=Wave(frames:4,channels:1,rate:8000,sample:300);
        var padded=ClientPcmWave.Parse(Wave(frames:6,channels:1,rate:8000));
        var trimmed=ClientPcmWave.Parse(Wave(frames:2,channels:1,rate:8000));
        Assert.Throws<InvalidDataException>(()=>ClientPcmWave.Fit(original,padded,"exact"));
        Assert.Throws<InvalidDataException>(()=>ClientPcmWave.Fit(original,trimmed,"exact"));
        Assert.Throws<InvalidDataException>(()=>ClientPcmWave.Fit(original,padded,"trim"));
        Assert.Throws<InvalidDataException>(()=>ClientPcmWave.Fit(original,trimmed,"pad"));
        Assert.Equal(new short[]{300,200,100,0,0,0},Samples(ClientPcmWave.Fit(original,padded,"pad")));
        Assert.Equal(new short[]{300,0},Samples(ClientPcmWave.Fit(original,trimmed,"trim")));
    }
    [Fact]
    public async Task ConvertedOriginalEffectMaterializesAtExactTargetFormat()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad"),wav=Path.Combine(temp.Path,"my-effect.wav");
        byte[] original=Wave(frames:8,channels:2,rate:16000,ancillary:true),authored=Wave(frames:4,channels:1,rate:8000,sample:120),wad=Wad(original,true);
        File.WriteAllBytes(archive,wad);File.WriteAllBytes(wav,authored);
        string tool=typeof(ClientPcmSoundTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var pack=await Run("create-resource","sound-pack","GameData/Root.wad");
        await Reject("convert-client-wav","sound-pack",wav,archive,new string('0',64),Entry);
        using var converted=await Run("convert-client-wav","sound-pack",wav,archive,Sha(wad),Entry);
        byte[] candidate=File.ReadAllBytes(converted.RootElement.GetProperty("resourcePath").GetString()!);
        Assert.Equal(new short[]{120,120,120,120,121,121,121,121,122,122,122,122,123,123,123,123},Samples(candidate));
        using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","sound-pack");using var enable=await Run("enable","demo","sound-pack");
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var pin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        using var built=await Run("build-client-resources","demo","GameData/Root.wad",archive,Sha(wad),revision);
        var actual=ReadWave(File.ReadAllBytes(built.RootElement.GetProperty("archivePath").GetString()!));
        byte[] expected=original.ToArray();candidate.AsSpan(44).CopyTo(expected.AsSpan(ClientPcmWave.Parse(original).DataOffset));
        Assert.Equal(expected,actual);Assert.Equal(wad,File.ReadAllBytes(archive));Assert.Equal(authored,File.ReadAllBytes(wav));
    }

    [Fact]
    public void PinnedSoundRejectsSameLayoutWithChangedOriginalSamples()
    {
        byte[] first=Wave(sample:7),second=Wave(sample:8),author=Wave(sample:99);
        byte[] oldWad=Wad(first,true),newWad=Wad(second,true);
        using var source=new MemoryStream(oldWad,false);using var good=new MemoryStream();
        Assert.Equal(Sha(first),Assert.Single(ClientTextureArchive.BuildResources(source,good,Sha(oldWad),
            [new(Entry,author,Sha(author),Sha(first))],true).Changes).OriginalSha256);
        using var updated=new MemoryStream(newWad,false);using var bad=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(updated,bad,Sha(newWad),
            [new(Entry,author,Sha(author),Sha(first))],true));
        Assert.Equal(0,bad.Length);
    }
}
