// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record WadReference(int schema,string profile,string revision,string target,WadDirectoryInfo directory);
    static int CheckWadReference(string workspace,string profile,string target,string archive,bool verifyOnly,string? expectedRevision)
    {
        Require(PathRules.IsSafeRelativePath(target)&&target.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"Select a declared relative WAD target.");
        target=PathRules.Normalize(target);
        Require(Path.GetFileName(archive).Equals(Path.GetFileName(target),StringComparison.OrdinalIgnoreCase),"Selected archive filename does not match the declared target.");
        string root=SafeDir(Path.Combine(workspace,"staged",profile));
        var pointer=ReadPointer(root);Require(pointer!=null,"Stage a profile first.");
        string revision=pointer!.Current;Require(expectedRevision==null||expectedRevision==revision,"Stage changed; review targets again.");
        var plan=BuildAssetPreview(root,revision,profile);
        Require(plan.valid&&plan.entries.Any(e=>e.kind=="Wad"&&e.target==target),"Select an exact conflict-free staged archive target.");
        var actual=ReadWadDirectory(archive,_=>{});
        string token=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant();
        string stage=SafeDir(Path.Combine(root,revision)),path=Path.Combine(stage,"wad-reference-"+token+".json");
        if(verifyOnly){
            var reference=ReadStageJson<WadReference>(path);
            Require(reference.schema==1&&reference.profile==profile&&reference.revision==revision&&reference.target==target&&reference.directory!=null,"Recorded WAD reference identity mismatch.");
            bool same=reference.directory==actual;
            VerifyStage(root,revision);
            Print(new{valid=same,profile,revision,target,referencePath=path,reference=reference.directory,current=actual,
                scope="Compares only WAD directory metadata and archive size; payloads not read or validated."});
            return same?0:1;
        }
        Require(actual.ambiguousNames==0,"Do not pin an ambiguous archive directory.");
        Require(!File.Exists(path)&&!Directory.Exists(path),"This stage already has a reference for the target. Verify it or create a new stage.");
        var pinned=new WadReference(1,profile,revision,target,actual);
        long bytes=System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(pinned,Json).Length;
        Require(bytes<=StageLimit-StoreBytes(SafeDir(Path.Combine(workspace,"staged"))),"Stage storage cap would be exceeded.");
        string temp=Path.Combine(stage,"wad-reference-"+Guid.NewGuid().ToString("N")+".tmp");
        try{
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                System.Text.Json.JsonSerializer.Serialize(file,pinned,Json);file.Flush(true);
            }
            Require(ReadStageJson<WadReference>(temp)==pinned,"WAD directory reference readback mismatch.");
            VerifyStage(root,revision);
            File.Move(temp,path,overwrite:false);
        }finally{
            if(File.Exists(temp))File.Delete(SafeFile(temp));
        }
        Print(new{recorded=true,profile,revision,target,referencePath=path,reference=actual,
            scope="Records WAD directory metadata and archive size only. Original archive remains unchanged; no client compatibility claim."});return 0;
    }
}
