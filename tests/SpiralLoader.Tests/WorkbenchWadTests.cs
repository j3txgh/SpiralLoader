// SPDX-License-Identifier: AGPL-3.0-only
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchWadTests
{
    internal static void WriteFixture(string path,int count=201,uint version=2,bool invalidOffset=false)
    {
        var names=Enumerable.Range(0,count).Select(i=>Encoding.UTF8.GetBytes($"Original/texture{i:D4}.dds\0")).ToArray();
        uint start=(uint)(13+(version>=2?1:0)+names.Sum(n=>21+n.Length));
        using var file=File.Create(path);using var writer=new BinaryWriter(file);
        writer.Write("KIWAD"u8);writer.Write(version);writer.Write((uint)count);if(version>=2)writer.Write((byte)0);
        for(int i=0;i<count;i++) {
            writer.Write(invalidOffset?uint.MaxValue:start+(uint)i);writer.Write(1u);writer.Write(1u);writer.Write(false);writer.Write(0u);
            writer.Write(names[i].Length);writer.Write(names[i]);
        }
        writer.Write(new byte[count]);
    }

    [Fact]
    public async Task InspectDirectorySearchAndPaginationWithoutPayloadMutation()
    {
        using var temp=new TempDirectory();
        string tool=typeof(WorkbenchWadTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        string workspace=Path.Combine(temp.Path,"workspace"), archive=Path.Combine(temp.Path,"original.wad");
        WriteFixture(archive);
        byte[] before=SHA256.HashData(File.ReadAllBytes(archive));
        async Task<JsonDocument> Run(params string[] args) {
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        using var init=await Run("init");
        using var page=await Run("inspect-wad",archive,".DDS");
        Assert.Equal(201,page.RootElement.GetProperty("entryCount").GetInt32());
        Assert.Equal(201,page.RootElement.GetProperty("matched").GetInt32());
        Assert.Equal(200,page.RootElement.GetProperty("entries").GetArrayLength());
        Assert.Equal(200,page.RootElement.GetProperty("nextOffset").GetInt32());
        using var next=await Run("inspect-wad",archive,".dds","200");
        Assert.Single(next.RootElement.GetProperty("entries").EnumerateArray());
        Assert.Equal(JsonValueKind.Null,next.RootElement.GetProperty("nextOffset").ValueKind);
        using var empty=await Run("inspect-wad",archive,"absent");
        Assert.Equal(0,empty.RootElement.GetProperty("matched").GetInt32());
        Assert.Equal(before,SHA256.HashData(File.ReadAllBytes(archive)));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("version")]
    [InlineData("offset")]
    [InlineData("count")]
    public async Task RejectMalformedDirectory(string defect)
    {
        using var temp=new TempDirectory();
        string tool=typeof(WorkbenchWadTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        string workspace=Path.Combine(temp.Path,"workspace"), archive=Path.Combine(temp.Path,"invalid.wad");
        WriteFixture(archive,1,defect=="version"?99u:1u,defect=="offset");
        if(defect=="truncated") { using var stream=File.OpenWrite(archive);stream.SetLength(19); }
        if(defect=="count") { using var stream=File.OpenWrite(archive);stream.Position=9;using var writer=new BinaryWriter(stream);writer.Write(uint.MaxValue); }
        var init=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"init"]);Assert.Equal(0,init.ExitCode);
        var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,"inspect-wad",archive]);
        Assert.NotEqual(0,r.ExitCode);
    }
}
