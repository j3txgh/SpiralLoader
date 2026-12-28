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
}
