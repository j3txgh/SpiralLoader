// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchOriginalWadTests
{
    [Fact]
    public async Task ExportAndVerifyOriginalOnlyArchiveRejectsTamperAndOverwrite()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workspace");
        string tool=typeof(WorkbenchOriginalWadTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.NotEqual(0,r.ExitCode);
        }
        using var init=await Run("init");
        using var pack=await Run("create-resource","original-pack","GameData/Original.wad");
        string folder=pack.RootElement.GetProperty("folder").GetString()!,assets=pack.RootElement.GetProperty("assetsFolder").GetString()!;
        File.WriteAllBytes(Path.Combine(assets,"a.txt"),"123456789"u8.ToArray());
        File.WriteAllBytes(Path.Combine(assets,"b.txt"),[]);
        using var profile=await Run("create","demo");using var add=await Run("add","demo",folder);
        using var enable=await Run("enable","demo","original-pack");using var stage=await Run("stage","demo");
        await Reject("build-wad","demo","Missing.wad");
        await Reject("build-wad","demo","GameData/Original.wad",new string('0',32));
        using var output=await Run("build-wad","demo","GameData/Original.wad");
        string path=output.RootElement.GetProperty("archivePath").GetString()!;
        byte[] bytes=File.ReadAllBytes(path);
        using(var stream=new MemoryStream(bytes))
        using(var reader=new BinaryReader(stream)) {
            Assert.Equal("KIWAD"u8.ToArray(),reader.ReadBytes(5));Assert.Equal(1u,reader.ReadUInt32());Assert.Equal(2u,reader.ReadUInt32());
            Assert.Equal(67u,reader.ReadUInt32());Assert.Equal(9u,reader.ReadUInt32());Assert.Equal(9u,reader.ReadUInt32());
            Assert.False(reader.ReadBoolean());Assert.Equal(0xcbf43926u,reader.ReadUInt32());
            Assert.Equal(6,reader.ReadInt32());Assert.Equal("a.txt\0"u8.ToArray(),reader.ReadBytes(6));
            Assert.Equal(76u,reader.ReadUInt32());Assert.Equal(0u,reader.ReadUInt32());Assert.Equal(0u,reader.ReadUInt32());
            Assert.False(reader.ReadBoolean());Assert.Equal(0u,reader.ReadUInt32());
            Assert.Equal(6,reader.ReadInt32());Assert.Equal("b.txt\0"u8.ToArray(),reader.ReadBytes(6));
            Assert.Equal("123456789"u8.ToArray(),reader.ReadBytes(9));Assert.Equal(-1,stream.ReadByte());
        }
        await Reject("build-wad","demo","GameData/Original.wad");
        Assert.Equal(bytes,File.ReadAllBytes(path));
        using var verify=await Run("verify-wad","demo","GameData/Original.wad");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),verify.RootElement.GetProperty("sha256").GetString());
        foreach(int position in new[]{0,13,26,35,67}){
            byte[] changed=(byte[])bytes.Clone();changed[position]^=1;File.WriteAllBytes(path,changed);
            await Reject("verify-wad","demo","GameData/Original.wad");
        }
        File.WriteAllBytes(path,[..bytes,0]);await Reject("verify-wad","demo","GameData/Original.wad");
        File.WriteAllBytes(path,bytes);
        using var staged=await Run("stage","demo");
        using var output2=await Run("build-wad","demo","GameData/Original.wad");
        Assert.Equal(bytes,File.ReadAllBytes(output2.RootElement.GetProperty("archivePath").GetString()!));
    }
}
