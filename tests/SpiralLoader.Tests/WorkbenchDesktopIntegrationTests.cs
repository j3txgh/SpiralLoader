// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchDesktopIntegrationTests
{
    [Fact]
    public async Task DesktopButtonsUseBundledWorkbenchAndRenderHeadlessly()
    {
        using var temp=new TempDirectory();
        string desktop=typeof(WorkbenchDesktopIntegrationTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="DesktopWorkbenchPath").Value!;
        string package=Path.Combine(BuildPaths.ExampleModsDirectory,"hello-spiral");
        string screenshot=Path.Combine(temp.Path,"workbench.png");
        string archive=Path.Combine(temp.Path,"Root.wad");WorkbenchWadTests.WriteFixture(archive);
        string png=Path.Combine(temp.Path,"original-preview.png");File.WriteAllBytes(png,WorkbenchOriginalResourceInfoTests.MakePng());
        string dds=Path.Combine(temp.Path,"original-preview.dds");File.WriteAllBytes(dds,WorkbenchOriginalResourceInfoTests.MakeDds());
        string bc=Path.Combine(temp.Path,"original-bc1.dds");File.WriteAllBytes(bc,OriginalDdsPixelsTests.MakeBc1());
        var result=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,
            desktop,"--headless-workflow",Path.Combine(temp.Path,"workspace"),package,"--wide","--archive",archive,"--preview-resource",png,"--preview-dds",dds,"--preview-bc",bc,"--capture",screenshot);
        Assert.True(result.ExitCode==0,result.Output);
        Assert.Contains("actual bundled CLI, stage plan, disable and rollback passed headlessly",result.Output);
        Assert.True(new FileInfo(screenshot).Length>1024);
    }

    [Fact]
    public async Task DesktopCompleteClientDeliveryUsesRealReviewedArchivesAndBoundReceipt()
    {
        using var temp=new TempDirectory();
        string desktop=typeof(WorkbenchDesktopIntegrationTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="DesktopWorkbenchPath").Value!;
        string package=Path.Combine(temp.Path,"mod"),root=Path.Combine(temp.Path,"Root.wad"),zone=Path.Combine(temp.Path,"Zone.wad");
        string workspace=Path.Combine(temp.Path,"workspace");
        Directory.CreateDirectory(package);
        const string entry="Locale/English/Fixture.lang";
        byte[] Encode(string text)
        {
            var enc=new System.Text.UnicodeEncoding(false,true,true);
            return [..enc.GetPreamble(),..enc.GetBytes(text)];
        }
        byte[] Wad(string text)
        {
            byte[] raw=Encode(text),name=System.Text.Encoding.UTF8.GetBytes(entry+"\0");
            uint crc=uint.MaxValue;foreach(byte b in raw){crc^=b;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}crc=~crc;
            using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
            w.Write("KIWAD"u8);w.Write(2u);w.Write(1u);w.Write((byte)0);
            w.Write((uint)(14+21+name.Length));w.Write((uint)raw.Length);w.Write((uint)raw.Length);w.Write(false);w.Write(crc);w.Write(name.Length);w.Write(name);w.Write(raw);
            return stream.ToArray();
        }
        const string baseText="Language:Fixture\r\n01\r\nMeta\r\nOriginal test\r\n";
        byte[] a=Wad(baseText),b=Wad(baseText.Replace("Original test","Separate original test"));
        File.WriteAllBytes(root,a);File.WriteAllBytes(zone,b);
        var assets=new[]{new{kind="wad",source="root-assets",target="GameData/Root.wad"},new{kind="wad",source="zone-assets",target="GameData/Zone.wad"}};
        File.WriteAllText(Path.Combine(package,"spiralmod.json"),System.Text.Json.JsonSerializer.Serialize(new{schemaVersion=1,id="client-art",version="1.0.0",assets}));
        foreach(var (asset,text) in new[]{("root-assets","Original new root line"),("zone-assets","Original new zone line")})
        {
            string folder=Path.Combine(package,asset,"Locale","English");Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder,"Fixture.lang.patch.json"),System.Text.Json.JsonSerializer.Serialize(new{schema=1,replacements=new[]{new{id="01",text}}}));
        }
        var run=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,desktop,"--headless-client-delivery",workspace,package,root,zone,"--wide");
        Assert.True(run.ExitCode==0,run.Output);
        Assert.Contains("client pack review, preflight, bound build and verification passed headlessly",run.Output);
        Assert.Equal(a,File.ReadAllBytes(root));Assert.Equal(b,File.ReadAllBytes(zone));
        string output=Assert.Single(Directory.GetDirectories(Path.Combine(workspace,"staged","client-demo"),"client-resource-pack",SearchOption.AllDirectories));
        byte[] receiptBytes=File.ReadAllBytes(Path.Combine(output,"receipt.json"));
        using var receipt=System.Text.Json.JsonDocument.Parse(receiptBytes);
        var delivered=receipt.RootElement.GetProperty("Archives").EnumerateArray().ToArray();Assert.Equal(2,delivered.Length);
        foreach(var item in delivered)
        {
            var data=File.ReadAllBytes(Path.Combine(output,item.GetProperty("File").GetString()!));
            int offset=(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(14));
            int size=(int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(22));
            string edited=item.GetProperty("Target").GetString()=="GameData/Root.wad"?"Original new root line":"Original new zone line";
            Assert.Equal(Encode(baseText.Replace("Original test",edited)),data.AsSpan(offset,size).ToArray());
        }
    }

    [Fact]
    public async Task DesktopAuthorsTargetMatchedOriginalResourcesAndAreaAssets()
    {
        using var temp=new TempDirectory();
        string desktop=typeof(WorkbenchDesktopIntegrationTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="DesktopWorkbenchPath").Value!;
        string root=Path.Combine(temp.Path,"Root.wad"),workspace=Path.Combine(temp.Path,"workspace");
        string png=Path.Combine(temp.Path,"source.png"),wav=Path.Combine(temp.Path,"source.wav"),locale=Path.Combine(temp.Path,"locale.json"),poi=Path.Combine(temp.Path,"poi.json");
        byte[] dds=new byte[136];"DDS "u8.CopyTo(dds);
        void Set(int offset,uint value)=>System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(offset),value);
        Set(4,124);Set(8,0x100f);Set(12,1);Set(16,2);Set(20,8);Set(28,1);Set(76,32);Set(80,0x41);Set(88,32);Set(92,0xff0000);Set(96,0xff00);Set(100,0xff);Set(104,0xff000000);Set(108,0x1000);
        byte[] Wave(int frames,int channels,int rate,int first)
        {
            using var stream=new MemoryStream();using var w=new BinaryWriter(stream);
            w.Write("RIFF"u8);w.Write(36+frames*channels*2);w.Write("WAVEfmt "u8);w.Write(16);w.Write((ushort)1);w.Write((ushort)channels);
            w.Write(rate);w.Write(rate*channels*2);w.Write((ushort)(channels*2));w.Write((ushort)16);w.Write("data"u8);w.Write(frames*channels*2);
            for(int i=0;i<frames*channels;i++)w.Write((short)(first+i));return stream.ToArray();
        }
        byte[] Encode(string text){var enc=new System.Text.UnicodeEncoding(false,true,true);return[..enc.GetPreamble(),..enc.GetBytes(text)];}
        const string baseText="Language:Fixture\r\n01\r\nMeta\r\nOriginal base text";
        byte[] wave=Wave(8,2,16000,10),poiBase=SpiralLoader.Runtime.Assets.OriginalPoiFile.Build("{\"schema\":1,\"zones\":[\"Synthetic zone\"],\"markers\":[{\"id\":\"42\",\"zone\":0,\"templateId\":\"1001\",\"position\":[1,2,3]}]}"u8.ToArray());
        var targets=new[]{("Gui/Original.dds",dds),("Sound/Original.wav",wave),("Locale/English/Fixture.lang",Encode(baseText)),("Maps/Fixture.poi",poiBase)};
        byte[] wad;
        using(var output=new MemoryStream())using(var writer=new BinaryWriter(output))
        {
            var names=targets.Select(x=>System.Text.Encoding.UTF8.GetBytes(x.Item1+"\0")).ToArray();
            int offset=14+names.Sum(n=>21+n.Length);
            writer.Write("KIWAD"u8);writer.Write(2u);writer.Write((uint)targets.Length);writer.Write((byte)0);
            for(int i=0;i<targets.Length;i++)
            {
                byte[] payload=targets[i].Item2;uint crc=uint.MaxValue;
                foreach(byte b in payload){crc^=b;for(int bit=0;bit<8;bit++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}crc=~crc;
                writer.Write((uint)offset);writer.Write((uint)payload.Length);writer.Write((uint)payload.Length);writer.Write(false);writer.Write(crc);writer.Write(names[i].Length);writer.Write(names[i]);offset+=payload.Length;
            }
            foreach(var target in targets)writer.Write(target.Item2);wad=output.ToArray();
        }
        File.WriteAllBytes(root,wad);File.WriteAllBytes(png,WorkbenchOriginalResourceInfoTests.MakePng());File.WriteAllBytes(wav,Wave(4,1,8000,120));
        File.WriteAllText(locale,"{\"schema\":1,\"replacements\":[{\"id\":\"01\",\"text\":\"Original user line\"}]}");
        File.WriteAllText(poi,"{\"schema\":1,\"markers\":[{\"id\":\"42\",\"position\":[4,5,6]}]}");
        var originals=new[]{root,png,wav,locale,poi}.ToDictionary(f=>f,File.ReadAllBytes);
        var result=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,desktop,"--headless-client-author",workspace,root,png,wav,locale,poi,"--wide");
        Assert.True(result.ExitCode==0,result.Output);
        Assert.Contains("target-aware original client authoring, pins, complete delivery and original area assets passed headlessly",result.Output);
        foreach(var (file,bytes) in originals)Assert.Equal(bytes,File.ReadAllBytes(file));
        string authored=Path.Combine(workspace,"authored","client-authored");
        using var pins=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(authored,"client-target-pins.json")));
        Assert.Equal(4,pins.RootElement.GetProperty("entries").GetArrayLength());
        string complete=Assert.Single(Directory.GetDirectories(Path.Combine(workspace,"staged","author-demo"),"client-resource-pack",SearchOption.AllDirectories));
        using var doc=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(complete,"receipt.json")));
        var delivered=doc.RootElement.GetProperty("Archives")[0];
        Assert.Equal(4,delivered.GetProperty("Receipt").GetProperty("Changes").GetArrayLength());
        Assert.True(File.Exists(Path.Combine(workspace,"authored","original-area","assets","Maps","OriginalArea.bcd")));
        Assert.True(File.Exists(Path.Combine(workspace,"authored","original-area","assets","Maps","OriginalArea.poi")));
    }
}
