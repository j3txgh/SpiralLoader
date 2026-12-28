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

public sealed class ClientLocalePatchTests
{
    const string Entry="Locale/English/Spells.lang",PatchEntry=Entry+".patch.json";
    const string Original="Language:Spells\r\n00001\r\nmeta-a\r\nOriginal training phrase\r\n00002\r\nmeta-b\r\nUnchanged original phrase\r\n00003\r\nmeta-c\r\n";
    const string NewText="My original spell description, completely new!";
    static byte[] Encode(string s,bool big=false){var enc=new UnicodeEncoding(big,true,true);return [..enc.GetPreamble(),..enc.GetBytes(s)];}
    static string Sha(byte[] b)=>Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    static byte[] Patch(string id="00001",string text=NewText)=>JsonSerializer.SerializeToUtf8Bytes(new{schema=1,replacements=new[]{new{id,text}}});
    static uint Crc(byte[] bytes,bool native)
    {uint crc=native?0u:uint.MaxValue;foreach(byte b in bytes){crc^=b;for(int i=0;i<8;i++)crc=(crc&1)!=0?0xedb88320u^(crc>>1):crc>>1;}return native?crc:~crc;}
    static byte[] Wad(byte[] raw,bool packed,string entry=Entry)
    {
        byte[] data=raw;if(packed){using var p=new MemoryStream();using(var z=new ZLibStream(p,CompressionLevel.Optimal,true))z.Write(raw);data=p.ToArray();}
        byte[] name=Encoding.UTF8.GetBytes(entry+"\0"),noteName=Encoding.UTF8.GetBytes("Note.txt\0"),note="independent original fixture"u8.ToArray();
        int start=14+42+name.Length+noteName.Length;
        using var file=new MemoryStream();using var w=new BinaryWriter(file);
        w.Write("KIWAD"u8);w.Write(2u);w.Write(2u);w.Write((byte)0);
        void Record(byte[] uncompressed,byte[] stored,byte[] n,int offset,bool pack){w.Write((uint)offset);w.Write((uint)uncompressed.Length);w.Write((uint)stored.Length);w.Write(pack);w.Write(Crc(stored,packed));w.Write(n.Length);w.Write(n);}
        Record(raw,data,name,start,packed);Record(note,note,noteName,start+data.Length,false);w.Write(data);w.Write(note);return file.ToArray();
    }
    static byte[] ReadLocale(byte[] wad)
    {
        const int pos=14;int offset=(int)BinaryPrimitives.ReadUInt32LittleEndian(wad.AsSpan(pos));int length=(int)BinaryPrimitives.ReadUInt32LittleEndian(wad.AsSpan(pos+8));
        var data=wad.AsSpan(offset,length).ToArray();if(wad[pos+12]==0)return data;
        using var input=new MemoryStream(data);using var z=new ZLibStream(input,CompressionMode.Decompress);using var output=new MemoryStream();z.CopyTo(output);return output.ToArray();
    }
    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ChangesOnlyOriginalTextRecordAndSafelyRepointsVariableLengthEntry(bool big,bool compressed)
    {
        byte[] raw=Encode(Original,big),expected=Encode(Original.Replace("Original training phrase",NewText,StringComparison.Ordinal),big),wad=Wad(raw,compressed),before=wad.ToArray();
        using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        var meta=ClientTextureArchive.InspectLocale(source,Sha(wad),Entry,"",0);
        Assert.Equal(big,meta.BigEndian);Assert.Equal(new[]{"00001","00002","00003"},meta.Ids);Assert.Equal(3,meta.EntryCount);
        var projected=ClientTextureArchive.PreflightResources(source,Sha(wad),[new(PatchEntry,Patch(),Sha(Patch()))],true);
        Assert.Equal(before,wad);Assert.Equal(0,output.Length);
        var receipt=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,Patch(),Sha(Patch()))],true);
        Assert.Equal(receipt.Bytes,projected.Bytes);Assert.Equal(receipt.OutputSha256,projected.OutputSha256);Assert.Equal(receipt.Changes.ToArray(),projected.Changes.ToArray());
        byte[] result=output.ToArray();Assert.Equal(expected,ReadLocale(result));Assert.Equal(before,wad);
        Assert.Equal(wad.Length,(int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(14)));
        Assert.Equal(expected.Length,(int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(18)));
        Assert.Equal(compressed?1:0,result[26]);Assert.Equal(Sha(expected),Assert.Single(receipt.Changes).PatchedSha256);
        Assert.Equal(Entry,Assert.Single(receipt.Changes).Entry);Assert.Equal(wad.AsSpan(31).ToArray(),result.AsSpan(31,wad.Length-31).ToArray());
    }
    [Theory]
    [InlineData("unknown")]
    [InlineData("newline")]
    [InlineData("duplicate-id")]
    [InlineData("unknown-field")]
    [InlineData("duplicate-json")]
    [InlineData("bad-header")]
    [InlineData("bad-bom")]
    [InlineData("duplicate-base-id")]
    [InlineData("disabled")]
    [InlineData("wrong-folder")]
    public void RejectsBadLocaleBeforeWriting(string problem)
    {
        byte[] raw=Encode(problem=="bad-header"?Original.Replace("Language:Spells","Language:Wrong"):problem=="duplicate-base-id"?Original.Replace("00002","00001"):Original);
        if(problem=="bad-bom")raw[0]=0;
        byte[] patch=problem switch{
            "unknown"=>Patch("99999"),"newline"=>Patch(text:"one\r\ntwo"),
            "duplicate-id"=>"{\"schema\":1,\"replacements\":[{\"id\":\"00001\",\"text\":\"a\"},{\"id\":\"00001\",\"text\":\"b\"}]}"u8.ToArray(),
            "unknown-field"=>"{\"schema\":1,\"replacements\":[{\"id\":\"00001\",\"text\":\"a\",\"extra\":1}]}"u8.ToArray(),
            "duplicate-json"=>"{\"schema\":1,\"schema\":1,\"replacements\":[{\"id\":\"00001\",\"text\":\"a\"}]}"u8.ToArray(),_=>Patch()};
        string entry=problem=="wrong-folder"?"Scripts/Spells.lang":Entry;
        byte[] wad=Wad(raw,false,entry);using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(entry+".patch.json",patch,Sha(patch))],problem!="disabled"));Assert.Equal(0,output.Length);
    }
    [Fact]
    public void LocaleIdPaginationAndTrailingCrLfRemainExact()
    {
        string text="Language:Spells\r\n"+string.Concat(Enumerable.Range(0,150).Select(i=>$"{i:D5}\r\nmeta\r\nOwn fixture {i}\r\n"));
        byte[] wad=Wad(Encode(text),false);using var source=new MemoryStream(wad,false);
        var first=ClientTextureArchive.InspectLocale(source,Sha(wad),Entry,"",0);Assert.Equal(150,first.EntryCount);Assert.Equal(128,first.Ids.Count);Assert.Equal(128,first.NextOffset);
        var next=ClientTextureArchive.InspectLocale(source,Sha(wad),Entry,"",first.NextOffset!.Value);Assert.Equal(22,next.Ids.Count);Assert.Null(next.NextOffset);Assert.Equal("00128",next.Ids[0]);
        byte[] patch=Patch("00149","New ending text");using var output=new MemoryStream();ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,patch,Sha(patch))],true);
        Assert.Equal(Encode(text.Replace("Own fixture 149","New ending text")),ReadLocale(output.ToArray()));
    }

    [Fact]
    public async Task LocalePatchPackMaterializesActualWadAndReturnsOnlyIds()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad"),patch=Path.Combine(temp.Path,"original-patch.json");
        byte[] original=Encode(Original),wad=Wad(original,true),author=Patch();File.WriteAllBytes(archive,wad);File.WriteAllBytes(patch,author);
        string tool=typeof(ClientLocalePatchTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var pack=await Run("create-resource","locale-art","GameData/Root.wad");
        using var metadata=await Run("inspect-client-locale",archive,Sha(wad),Entry,"00002");
        var info=metadata.RootElement.GetProperty("target");Assert.Equal(3,info.GetProperty("EntryCount").GetInt32());Assert.Equal(1,info.GetProperty("MatchedCount").GetInt32());
        Assert.Equal("00002",info.GetProperty("Ids")[0].GetString());Assert.DoesNotContain("Original training phrase",metadata.RootElement.GetRawText());Assert.DoesNotContain("Unchanged original phrase",metadata.RootElement.GetRawText());
        await Reject("inspect-client-locale",archive,new string('0',64),Entry);
        using var add=await Run("add-original-resource","locale-art",patch,PatchEntry);using var profile=await Run("create","demo");using var attach=await Run("add-authored","demo","locale-art");
        using var enable=await Run("enable","demo","locale-art");using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var pin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        await Reject("build-client-textures","demo","GameData/Root.wad",archive,Sha(wad),revision);
        using var built=await Run("build-client-resources","demo","GameData/Root.wad",archive,Sha(wad),revision);string output=built.RootElement.GetProperty("archivePath").GetString()!;
        Assert.Equal(Encode(Original.Replace("Original training phrase",NewText)),ReadLocale(File.ReadAllBytes(output)));Assert.Equal(wad,File.ReadAllBytes(archive));Assert.Equal(author,File.ReadAllBytes(patch));
    }

    [Fact]
    public async Task MultiArchivePackPublishesAllOrNothingAndVerifiesReceipt()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workbench"),root=Path.Combine(temp.Path,"Root.wad"),zone=Path.Combine(temp.Path,"Zone.wad");
        string patch=Path.Combine(temp.Path,"original-patch.json");
        byte[] first=Wad(Encode(Original),false),second=Wad(Encode(Original,true),true);
        File.WriteAllBytes(root,first);File.WriteAllBytes(zone,second);File.WriteAllBytes(patch,Patch());
        string tool=typeof(ClientLocalePatchTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var profile=await Run("create","demo");
        foreach(var (id,target) in new[]{("root-art","GameData/Root.wad"),("zone-art","GameData/Zone.wad")})
        {
            using var created=await Run("create-resource",id,target);
            using var add=await Run("add-original-resource",id,patch,PatchEntry);
            using var attach=await Run("add-authored","demo",id);using var enable=await Run("enable","demo",id);
        }
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var pin1=await Run("record-wad-reference","demo","GameData/Root.wad",root,revision);
        using var pin2=await Run("record-wad-reference","demo","GameData/Zone.wad",zone,revision);
        string dir=Path.Combine(workspace,"staged","demo",revision);
        string[] single=["build-client-pack","demo",revision,"GameData/Root.wad",root,Sha(first)];
        await Reject(single);
        await Reject([..single,"GameData/Root.wad",root,Sha(first)]);
        await Reject([..single,"GameData/Zone.wad",zone,new string('0',64)]);
        Assert.Empty(Directory.GetFileSystemEntries(dir,"client-resource-pack*"));
        string[] command=[..single,"GameData/Zone.wad",zone,Sha(second)];
        string[] check=["check-client-pack",..command[1..]];
        using var projection=await Run(check);
        Assert.True(projection.RootElement.GetProperty("projected").GetBoolean());
        Assert.Empty(Directory.GetFileSystemEntries(dir,"client-resource-pack*"));
        await Reject(["check-client-pack",..single[1..],"GameData/Zone.wad",zone,new string('0',64)]);
        Assert.Empty(Directory.GetFileSystemEntries(dir,"client-resource-pack*"));
        await Reject([..command,"--expected-receipt",new string('0',64)]);
        Assert.Empty(Directory.GetFileSystemEntries(dir,"client-resource-pack*"));
        using var built=await Run([..command,"--expected-receipt",projection.RootElement.GetProperty("receiptSha256").GetString()!]);
        var result=built.RootElement;
        string folder=result.GetProperty("packPath").GetString()!,sha=result.GetProperty("receiptSha256").GetString()!;
        Assert.Equal(3,Directory.GetFiles(folder).Length);
        Assert.Equal(sha,projection.RootElement.GetProperty("receiptSha256").GetString());
        Assert.Equal(Directory.GetFiles(folder).Sum(path=>new FileInfo(path).Length),projection.RootElement.GetProperty("projectedBytes").GetInt64());
        Assert.Equal(result.GetProperty("archives").GetRawText(),projection.RootElement.GetProperty("archives").GetRawText());
        var archives=result.GetProperty("archives").EnumerateArray().ToArray();Assert.Equal(2,archives.Length);
        for(int i=0;i<archives.Length;i++)
        {
            var output=archives[i];string file=Path.Combine(folder,output.GetProperty("File").GetString()!);
            Assert.Equal(Encode(Original.Replace("Original training phrase",NewText),i==1),ReadLocale(File.ReadAllBytes(file)));
        }
        using var verified=await Run("verify-client-pack","demo",revision,sha);
        await Reject(command);await Reject("verify-client-pack","demo",revision,new string('0',64));
        string extra=Path.Combine(folder,"unexpected.txt");File.WriteAllText(extra,"unexpected");
        await Reject("verify-client-pack","demo",revision,sha);File.Delete(extra);
        string corrupt=Path.Combine(folder,archives[1].GetProperty("File").GetString()!);
        var changed=File.ReadAllBytes(corrupt);changed[^1]^=1;File.WriteAllBytes(corrupt,changed);
        await Reject("verify-client-pack","demo",revision,sha);
        Assert.Equal(first,File.ReadAllBytes(root));Assert.Equal(second,File.ReadAllBytes(zone));
    }

    [Fact]
    public void LocaleShardsMergeWithoutOverwritingUnrelatedRecord()
    {
        byte[] a=Patch("00001","New first"),b=Patch("00002","New second"),wad=Wad(Encode(Original),true);
        string pa=ClientLocaleFile.ShardPath(Entry,a),pb=ClientLocaleFile.ShardPath(Entry,b);
        Assert.NotEqual(pa,pb);
        using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        var result=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(pa,a,Sha(a)),new(pb,b,Sha(b))],true);
        Assert.Single(result.Changes);
        Assert.Equal(Encode(Original.Replace("Original training phrase","New first").Replace("Unchanged original phrase","New second")),ReadLocale(output.ToArray()));
    }

    [Theory]
    [InlineData("forged-id")]
    [InlineData("wrong-hash")]
    [InlineData("mixed")]
    [InlineData("duplicate")]
    [InlineData("disabled")]
    [InlineData("unknown-id")]
    [InlineData("multiple-records")]
    public void LocaleShardRejectsAmbiguousOrInvalidContributions(string problem)
    {
        byte[] a=Patch("00001","New first"),b=Patch("00002","New second"),wad=Wad(Encode(Original),true);
        string pa=ClientLocaleFile.ShardPath(Entry,a),pb=ClientLocaleFile.ShardPath(Entry,b);
        var entries=new List<ClientResourceReplacement>{new(pa,a,Sha(a))};
        switch(problem)
        {
            case "forged-id":entries.Add(new(pb,a,Sha(a)));break;
            case "wrong-hash":entries.Add(new(pb,b,Sha(a)));break;
            case "mixed":entries.Add(new(PatchEntry,b,Sha(b)));break;
            case "duplicate":entries.Add(new(pa,a,Sha(a)));break;
            case "unknown-id":byte[] unknown=Patch("99999","Unknown");entries.Add(new(ClientLocaleFile.ShardPath(Entry,unknown),unknown,Sha(unknown)));break;
            case "multiple-records":
                byte[] multiple=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,replacements=new[]{new{id="00001",text="a"},new{id="00002",text="b"}}});
                entries.Add(new(pb,multiple,Sha(multiple)));break;
        }
        using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(source,output,Sha(wad),entries,problem!="disabled"));
        Assert.Equal(0,output.Length);
    }

    [Fact]
    public async Task DistinctClientLocaleModsComposeWhileSameRecordConflicts()
    {
        using var temp=new TempDirectory();string workspace=Path.Combine(temp.Path,"workbench"),archive=Path.Combine(temp.Path,"Root.wad");
        byte[] wad=Wad(Encode(Original),true);File.WriteAllBytes(archive,wad);
        string tool=typeof(ClientLocalePatchTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run("init");using var profile=await Run("create","demo");
        foreach(var (id,record,text) in new[]{("first-art","00001","First mod"),("second-art","00002","Second mod"),("third-art","00001","Conflict")})
        {
            string path=Path.Combine(temp.Path,id+".json");File.WriteAllBytes(path,Patch(record,text));
            using var pack=await Run("create-resource",id,"GameData/Root.wad");
            using var add=await Run("add-client-locale-record",id,path,Entry);
            Assert.Equal(ClientLocaleFile.ShardPath(Entry,File.ReadAllBytes(path)),add.RootElement.GetProperty("entry").GetString());
            using var attach=await Run("add-authored","demo",id);
            if(id!="third-art"){using var enable=await Run("enable","demo",id);}
        }
        using var stage=await Run("stage","demo");string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var preview=await Run("stage-assets","demo");Assert.Equal(2,preview.RootElement.GetProperty("entries").GetArrayLength());
        using var match=await Run("match-wad","demo","GameData/Root.wad",archive);Assert.Equal(2,match.RootElement.GetProperty("exactReplacements").GetInt32());
        using var pin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,revision);
        using var built=await Run("build-client-pack","demo",revision,"GameData/Root.wad",archive,Sha(wad));
        var result=built.RootElement;string folder=result.GetProperty("packPath").GetString()!,sha=result.GetProperty("receiptSha256").GetString()!;
        string patched=Path.Combine(folder,result.GetProperty("archives")[0].GetProperty("File").GetString()!);
        Assert.Equal(Encode(Original.Replace("Original training phrase","First mod").Replace("Unchanged original phrase","Second mod")),ReadLocale(File.ReadAllBytes(patched)));
        using var check=await Run("verify-client-pack","demo",revision,sha);
        using var third=await Run("enable","demo","third-art");using var next=await Run("stage","demo");
        await Reject("stage-assets","demo");
        await Reject("record-wad-reference","demo","GameData/Root.wad",archive,next.RootElement.GetProperty("revision").GetString()!);
        string manifestPath=Path.Combine(workspace,"authored","third-art","spiralmod.json");
        var manifest=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        manifest["loadAfter"]=new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create("first-art"));
        File.WriteAllText(manifestPath,manifest.ToJsonString());
        using var refresh=await Run("refresh","demo","third-art");
        using var enabledAgain=await Run("enable","demo","third-art");
        using var ordered=await Run("stage","demo");string orderedRevision=ordered.RootElement.GetProperty("revision").GetString()!;
        using var orderedPreview=await Run("stage-assets","demo");
        Assert.Equal(2,orderedPreview.RootElement.GetProperty("entries").GetArrayLength());
        using var orderedPin=await Run("record-wad-reference","demo","GameData/Root.wad",archive,orderedRevision);
        using var orderedBuild=await Run("build-client-resources","demo","GameData/Root.wad",archive,Sha(wad),orderedRevision);
        string output=orderedBuild.RootElement.GetProperty("archivePath").GetString()!;
        Assert.Equal(Encode(Original.Replace("Original training phrase","Conflict").Replace("Unchanged original phrase","Second mod")),ReadLocale(File.ReadAllBytes(output)));
        Assert.Equal(wad,File.ReadAllBytes(archive));
    }

    [Fact]
    public void OriginalTargetPinBindsDecodedResourceNotCompressionOrContainer()
    {
        byte[] raw=Encode(Original),changed=Encode(Original.Replace("Original training phrase","Changed base phrase")),patch=Patch();
        foreach(bool packed in new[]{false,true})
        {
            byte[] wad=Wad(raw,packed);using var source=new MemoryStream(wad,false);using var output=new MemoryStream();
            var result=ClientTextureArchive.BuildResources(source,output,Sha(wad),[new(PatchEntry,patch,Sha(patch),Sha(raw))],true);
            Assert.Equal(Sha(raw),Assert.Single(result.Changes).OriginalSha256);
        }
        byte[] newer=Wad(changed,true);using var updated=new MemoryStream(newer,false);using var denied=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(updated,denied,Sha(newer),[new(PatchEntry,patch,Sha(patch),Sha(raw))],true));
        Assert.Equal(0,denied.Length);
        byte[] a=Patch("00001","Change A"),b=Patch("00002","Change B");byte[] originalWad=Wad(raw,true);
        using var both=new MemoryStream(originalWad,false);using var output2=new MemoryStream();
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.BuildResources(both,output2,Sha(originalWad),
            [new(ClientLocaleFile.ShardPath(Entry,a),a,Sha(a),Sha(raw)),new(ClientLocaleFile.ShardPath(Entry,b),b,Sha(b),Sha(changed))],true));
        Assert.Equal(0,output2.Length);
    }
    [Fact]
    public async Task ExportedClientModPinSurvivesImportAndRejectsChangedGameVersion()
    {
        using var temp=new TempDirectory();string author=Path.Combine(temp.Path,"author"),workspace=Path.Combine(temp.Path,"imported");
        string originalDir=Path.Combine(temp.Path,"original"),compatibleDir=Path.Combine(temp.Path,"compatible"),newDir=Path.Combine(temp.Path,"new");
        foreach(string dir in new[]{originalDir,compatibleDir,newDir})Directory.CreateDirectory(dir);
        string original=Path.Combine(originalDir,"Root.wad"),compatible=Path.Combine(compatibleDir,"Root.wad"),newer=Path.Combine(newDir,"Root.wad");
        byte[] raw=Encode(Original),oldWad=Wad(raw,true),compatibleWad=Wad(raw,false),newWad=Wad(Encode(Original.Replace("Original training phrase","Changed base phrase")),true);
        File.WriteAllBytes(original,oldWad);File.WriteAllBytes(compatible,compatibleWad);File.WriteAllBytes(newer,newWad);
        string patch=Path.Combine(temp.Path,"patch.json");File.WriteAllBytes(patch,Patch());
        string tool=typeof(ClientLocalePatchTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(string work,params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,work,..args]);Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);}
        async Task Reject(string work,params string[] args){var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,work,..args]);Assert.NotEqual(0,r.ExitCode);}
        using var init=await Run(author,"init");using var create=await Run(author,"create-resource","locale-art","GameData/Root.wad");
        using var add=await Run(author,"add-client-locale-record","locale-art",patch,Entry);
        string contribution=add.RootElement.GetProperty("entry").GetString()!;
        await Reject(author,"pin-client-resource","locale-art",original,new string('0',64),contribution);
        await Reject(author,"pin-client-resource","locale-art",original,Sha(oldWad),"Locale/English/NoSuch.lang.patch.json");
        using var pin=await Run(author,"pin-client-resource","locale-art",original,Sha(oldWad),contribution);
        Assert.Equal(Sha(raw),pin.RootElement.GetProperty("originalSha256").GetString());
        await Reject(author,"pin-client-resource","locale-art",original,Sha(oldWad),contribution);
        using var export=await Run(author,"package-authored","locale-art");
        string zip=export.RootElement.GetProperty("packagePath").GetString()!;
        using(var file=File.OpenRead(zip))using(var z=new ZipArchive(file,ZipArchiveMode.Read))Assert.NotNull(z.GetEntry("client-target-pins.json"));
        using var init2=await Run(workspace,"init");using var imported=await Run(workspace,"import-authored-package",zip);
        using var profile=await Run(workspace,"create","demo");using var attach=await Run(workspace,"add-authored","demo","locale-art");
        using var enable=await Run(workspace,"enable","demo","locale-art");using var stage=await Run(workspace,"stage","demo");
        string revision=stage.RootElement.GetProperty("revision").GetString()!;
        using var preview=await Run(workspace,"stage-assets","demo");
        Assert.Equal(Sha(raw),preview.RootElement.GetProperty("entries")[0].GetProperty("expectedOriginalSha256").GetString());
        using var reference=await Run(workspace,"record-wad-reference","demo","GameData/Root.wad",compatible,revision);
        using var built=await Run(workspace,"build-client-pack","demo",revision,"GameData/Root.wad",compatible,Sha(compatibleWad));
        using var verified=await Run(workspace,"verify-client-pack","demo",revision,built.RootElement.GetProperty("receiptSha256").GetString()!);
        using var next=await Run(workspace,"stage","demo");string revision2=next.RootElement.GetProperty("revision").GetString()!;
        using var reference2=await Run(workspace,"record-wad-reference","demo","GameData/Root.wad",newer,revision2);
        await Reject(workspace,"build-client-pack","demo",revision2,"GameData/Root.wad",newer,Sha(newWad));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(workspace,"staged","demo",revision2),"client-resource-pack*"));
        Assert.Equal(oldWad,File.ReadAllBytes(original));Assert.Equal(compatibleWad,File.ReadAllBytes(compatible));Assert.Equal(newWad,File.ReadAllBytes(newer));
        // Pins are package metadata, not native archive entries. Reject malformed metadata before export.
        string pinPath=Path.Combine(author,"authored","locale-art","client-target-pins.json");
        File.WriteAllText(pinPath,"{\"schema\":1,\"schema\":1,\"entries\":[]}");
        await Reject(author,"package-authored","locale-art");
    }

    [Fact]
    public void PreflightRejectsInsufficientOutputBudgetWithoutChangingBase()
    {
        byte[] wad=Wad(Encode(Original),true),before=wad.ToArray(),patch=Patch();
        using var source=new MemoryStream(wad,false);
        Assert.Throws<InvalidDataException>(()=>ClientTextureArchive.PreflightResources(source,Sha(wad),[new(PatchEntry,patch,Sha(patch))],true,wad.Length));
        Assert.Equal(before,wad);
    }
}
