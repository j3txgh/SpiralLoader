// SPDX-License-Identifier: AGPL-3.0-only
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using SpiralLoader.Tests.Infrastructure;

namespace SpiralLoader.Tests;

public sealed class WorkbenchAuthoredPackageTests
{
    [Fact]
    public async Task PackageOriginalDataOnlyPackDeterministicallyAndRejectTampering()
    {
        using var temp=new TempDirectory();
        string workspace=Path.Combine(temp.Path,"workspace");
        string tool=typeof(WorkbenchAuthoredPackageTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a=>a.Key=="WorkbenchPath").Value!;
        async Task<JsonDocument> Run(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.True(r.ExitCode==0,r.Output);return JsonDocument.Parse(r.Output);
        }
        async Task Reject(params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,workspace,..args]);
            Assert.NotEqual(0,r.ExitCode);
        }
        using var init=await Run("init");using var pack=await Run("create-resource","my-pack","Original/Example.wad");
        string folder=pack.RootElement.GetProperty("folder").GetString()!,assets=pack.RootElement.GetProperty("assetsFolder").GetString()!;
        using var empty=await Run("list-authored-resources","my-pack");Assert.Empty(empty.RootElement.GetProperty("authoredResources").EnumerateArray());
        await Reject("package-authored","my-pack");
        File.WriteAllText(Path.Combine(assets,"original.txt"),"Original authored example.");
        using var list=await Run("list-authored-resources","my-pack");Assert.Equal("original.txt",list.RootElement.GetProperty("authoredResources")[0].GetProperty("entry").GetString());
        File.WriteAllBytes(Path.Combine(assets,"not-a-resource.dll"),[1,2,3]);
        await Reject("package-authored","my-pack");File.Delete(Path.Combine(assets,"not-a-resource.dll"));
        File.WriteAllText(Path.Combine(folder,"unrelated.txt"),"Excluded unrelated file.");
        await Reject("package-authored","my-pack");File.Delete(Path.Combine(folder,"unrelated.txt"));
        using var receipt=await Run("package-authored","my-pack");
        string path=receipt.RootElement.GetProperty("packagePath").GetString()!;
        byte[] original=File.ReadAllBytes(path);
        using(var zip=ZipFile.OpenRead(path)){
            Assert.Equal(new[]{"HOW-TO.txt","assets/original.txt","spiralmod.json"},zip.Entries.Select(e=>e.FullName));
            using var text=new StreamReader(zip.GetEntry("assets/original.txt")!.Open());
            Assert.Equal("Original authored example.",text.ReadToEnd());
        }
        await Reject("package-authored","my-pack");
        using var verified=await Run("verify-authored-package","my-pack");
        Assert.Equal(receipt.RootElement.GetProperty("sha256").GetString(),verified.RootElement.GetProperty("sha256").GetString());
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Update)){
            zip.GetEntry("assets/original.txt")!.Delete();
            using var writer=new StreamWriter(zip.CreateEntry("assets/original.txt").Open());writer.Write("Tampered data.");
        }
        await Reject("verify-authored-package","my-pack");
        File.WriteAllBytes(path,original);
        using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))zip.CreateEntry("extra.txt");
        await Reject("verify-authored-package","my-pack");
        File.Delete(path);
        using var repeat=await Run("package-authored","my-pack");
        Assert.Equal(original,File.ReadAllBytes(repeat.RootElement.GetProperty("packagePath").GetString()!));
        using var emptyProfiles=await Run("list");Assert.Empty(emptyProfiles.RootElement.EnumerateArray());
        string receiver=Path.Combine(temp.Path,"receiver");
        async Task<JsonDocument> Receive(int code,params string[] args){
            var r=await ProcessRunner.RunAsync(ProcessRunner.DotNet,temp.Path,[tool,receiver,..args]);
            Assert.True(r.ExitCode==code,r.Output);
            return code==0?JsonDocument.Parse(r.Output):JsonDocument.Parse("{}");
        }
        using var initialized=await Receive(0,"init");
        string bad=Path.Combine(temp.Path,"bad.zip");
        foreach(string name in new[]{"../outside.txt","assets/Original.txt","assets/original.txt/child.txt","assets/run.exe"}){
            File.WriteAllBytes(bad,original);
            using(var zip=ZipFile.Open(bad,ZipArchiveMode.Update))zip.CreateEntry(name);
            using var rejected=await Receive(1,"import-authored-package",bad);
        }
        File.WriteAllBytes(bad,original);
        using(var zip=ZipFile.Open(bad,ZipArchiveMode.Update)){
            var link=zip.CreateEntry("assets/rejected-link");link.ExternalAttributes=unchecked((int)0xa0000000);
        }
        using var rejectedLink=await Receive(1,"import-authored-package",bad);
        using var inventory=await Receive(0,"list-authored");Assert.Empty(inventory.RootElement.GetProperty("packs").EnumerateArray());
        Assert.False(File.Exists(Path.Combine(receiver,"outside.txt")));
        using var imported=await Receive(0,"import-authored-package",path);
        Assert.Equal(receipt.RootElement.GetProperty("packageSha256").GetString(),imported.RootElement.GetProperty("packageSha256").GetString());
        Assert.Equal("Original authored example.",File.ReadAllText(Path.Combine(imported.RootElement.GetProperty("folder").GetString()!,"assets","original.txt")));
        using var duplicate=await Receive(1,"import-authored-package",path);
        using var repack=await Receive(0,"package-authored","my-pack");
        Assert.Equal(original,File.ReadAllBytes(repack.RootElement.GetProperty("packagePath").GetString()!));
    }
}
