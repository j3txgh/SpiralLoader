// SPDX-License-Identifier: AGPL-3.0-only
// Original-mod-only archive writer using the publicly documented Imcodec KIWAD directory layout.
// No original archive is opened, copied, modified or used as a payload source.
using System.Security.Cryptography;
using System.Text;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static readonly uint[] WadCrcTable=Enumerable.Range(0,256).Select(i=>{
        uint v=(uint)i;
        for(int bit=0;bit<8;bit++) v=(v&1)!=0?0xedb88320u^(v>>1):v>>1;
        return v;
    }).ToArray();

    static (string sha,uint crc) WadPayload(Stream input,long length,Stream? output)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        uint crc=uint.MaxValue;byte[] buffer=new byte[65536];
        for(long remaining=length;remaining>0;)
        {
            int count=input.Read(buffer,0,(int)Math.Min(remaining,buffer.Length));
            Require(count>0,"Truncated resource payload.");
            hash.AppendData(buffer.AsSpan(0,count));
            for(int i=0;i<count;i++) crc=WadCrcTable[(crc^buffer[i])&255]^(crc>>8);
            output?.Write(buffer,0,count);remaining-=count;
        }
        return(Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),~crc);
    }

    static int OriginalWad(string workspace,string profile,string target,bool verifyOnly,string? expectedRevision)
    {
        Require(PathRules.IsSafeRelativePath(target)&&target.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"Select a declared relative WAD target.");
        target=PathRules.Normalize(target);
        string root=SafeDir(Path.Combine(workspace,"staged",profile));
        var pointer=ReadPointer(root);Require(pointer!=null,"Stage a profile first.");
        string revision=pointer!.Current;
        Require(expectedRevision==null||expectedRevision==revision,"Stage changed; review archive targets again.");
        var plan=BuildAssetPreview(root,revision,profile);
        Require(plan.valid,"Resolve resource conflicts before writing an archive.");
        var entries=plan.entries.Where(e=>e.kind=="Wad"&&e.target.Equals(target,StringComparison.OrdinalIgnoreCase))
            .OrderBy(e=>e.entryPath,StringComparer.Ordinal).ToArray();
        Require(entries.Length is >0 and <=10000,"Select an archive with 1 to 10,000 staged resources.");
        target=entries[0].target;
        var names=entries.Select(e=>{
            Require(PathRules.IsSafeRelativePath(e.entryPath)&&!e.entryPath.Any(char.IsControl),"Invalid resource entry name.");
            byte[] name=new UTF8Encoding(false,true).GetBytes(PathRules.Normalize(e.entryPath)+"\0");
            Require(name.Length<=4096,"Resource entry name too long.");return name;
        }).ToArray();
        long header=13L+names.Sum(n=>21L+n.Length),total=checked(header+entries.Sum(e=>e.bytes));
        Require(header<=WadHeaderLimit&&total<=StageLimit&&total<=uint.MaxValue,"Original archive exceeds size limit.");
        string dir=SafeDir(Path.Combine(root,revision)),mods=SafeDir(Path.Combine(dir,"mods"));
        string token=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant();
        string destination=Path.Combine(dir,"original-mod-"+token+".wad");

        string Verify(string path)
        {
            using var stream=File.OpenRead(SafeFile(path));
            using var reader=new BinaryReader(stream,new UTF8Encoding(false,true),leaveOpen:true);
            Require(stream.Length==total&&reader.ReadBytes(5).AsSpan().SequenceEqual("KIWAD"u8)&&reader.ReadUInt32()==1&&reader.ReadUInt32()==entries.Length,"Archive header or size mismatch.");
            long offset=header;uint[] crcs=new uint[entries.Length];
            for(int i=0;i<entries.Length;i++){
                long size=entries[i].bytes;
                Require(reader.ReadUInt32()==offset&&reader.ReadUInt32()==size&&reader.ReadUInt32()==size&&reader.ReadByte()==0,"Archive directory mismatch.");
                crcs[i]=reader.ReadUInt32();
                Require(reader.ReadInt32()==names[i].Length&&reader.ReadBytes(names[i].Length).AsSpan().SequenceEqual(names[i]),"Archive entry name mismatch.");
                offset+=size;
            }
            Require(stream.Position==header,"Archive directory length mismatch.");
            for(int i=0;i<entries.Length;i++){
                var data=WadPayload(stream,entries[i].bytes,null);
                Require(data.sha==entries[i].sha256&&data.crc==crcs[i],"Archive payload hash or CRC mismatch.");
            }
            Require(stream.Position==total,"Unexpected archive data.");
            stream.Position=0;return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        string sha;
        if(verifyOnly) sha=Verify(destination);
        else {
            Require(!File.Exists(destination)&&!Directory.Exists(destination),"Original archive already exists; use verify-wad or create a fresh stage.");
            Require(total<=StageLimit-StoreBytes(SafeDir(Path.Combine(workspace,"staged"))),"Insufficient staging space for original archive.");
            string temp=Path.Combine(dir,"original-mod-"+Guid.NewGuid().ToString("N")+".tmp");
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),leaveOpen:true)){
                    writer.Write("KIWAD"u8);writer.Write(1u);writer.Write((uint)entries.Length);
                    long offset=header;long[] crcPositions=new long[entries.Length];
                    for(int i=0;i<entries.Length;i++){
                        uint size=checked((uint)entries[i].bytes);
                        writer.Write((uint)offset);writer.Write(size);writer.Write(size);writer.Write((byte)0);
                        crcPositions[i]=stream.Position;writer.Write(0u);
                        writer.Write(names[i].Length);writer.Write(names[i]);offset+=size;
                    }
                    for(int i=0;i<entries.Length;i++){
                        Require(PathRules.IsSafeRelativePath(entries[i].source),"Invalid staged resource source.");
                        using var input=File.OpenRead(SafeFile(Path.Combine(mods,entries[i].source)));
                        Require(input.Length==entries[i].bytes,"Resource length changed.");
                        var data=WadPayload(input,entries[i].bytes,stream);
                        Require(data.sha==entries[i].sha256&&input.ReadByte()==-1,"Resource changed during archive creation.");
                        long end=stream.Position;stream.Position=crcPositions[i];writer.Write(data.crc);stream.Position=end;
                    }
                    stream.Flush(true);
                }
                sha=Verify(temp);VerifyStage(root,revision);
                StoreBytes(SafeDir(Path.Combine(workspace,"staged")));
                File.Move(temp,destination,overwrite:false);
            } finally {
                if(File.Exists(temp)) File.Delete(SafeFile(temp));
            }
        }
        VerifyStage(root,revision);
        Print(new{valid=true,profile,revision,target,archivePath=destination,resources=entries.Length,bytes=total,sha256=sha,
            scope="Original mod resources only; uncompressed KIWAD v1 test artifact, not a complete game archive or installer. No client compatibility claim."});
        return 0;
    }
}
