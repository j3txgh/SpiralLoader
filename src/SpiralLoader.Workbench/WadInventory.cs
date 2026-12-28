// SPDX-License-Identifier: AGPL-3.0-only
// KIWAD directory format reference: Imcodec.Wad/ArchiveParser.cs and Imcodec.IO/BitReader.cs
// at Imcodec commit 58022ba25c36a9be6132c6f044b6dc9ba7220f0f (BSD-3-Clause).
// Independent bounded metadata reader; no archive payloads are extracted or decoded.
using System.Text;
using System.Security.Cryptography;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    const int WadEntryLimit=1_000_000;
    const int WadHeaderLimit=64*1024*1024;
    const int WadPageSize=200;
    record WadMetadata(string entry,long offsetBytes,long storedBytes,long uncompressedBytes,bool compressed,bool safeRelativePath);

    record WadDirectoryInfo(string archive,uint version,long bytes,uint entryCount,long headerBytes,int ambiguousNames,string headerSha256);

    static WadDirectoryInfo ReadWadDirectory(string file,Action<WadMetadata> visit)
    {
        Require(Path.IsPathFullyQualified(file)&&Path.GetExtension(file).Equals(".wad",StringComparison.OrdinalIgnoreCase),"Select an absolute local .wad file path.");
        using var stream=File.OpenRead(SafeFile(file));
        using var reader=new BinaryReader(stream,new UTF8Encoding(false,true),leaveOpen:true);
        Require(reader.ReadBytes(5).AsSpan().SequenceEqual("KIWAD"u8),"Not a KIWAD archive.");
        uint version=reader.ReadUInt32(),count=reader.ReadUInt32();
        Require(version is 1 or 2,"Unsupported KIWAD directory version: "+version);
        Require(count<=WadEntryLimit,"Archive directory exceeds entry cap.");
        if(version==2) reader.ReadByte();
        long earliestData=stream.Length;
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int ambiguous=0;
        for(int i=0;i<count;i++)
        {
            Require(stream.Position+21<=Math.Min(stream.Length,WadHeaderLimit),"Truncated or oversized archive directory.");
            uint offset=reader.ReadUInt32(),size=reader.ReadUInt32(),packed=reader.ReadUInt32();
            byte compressed=reader.ReadByte(); reader.ReadUInt32(); // CRC metadata only, never read payloads to check it.
            int nameLength=reader.ReadInt32();
            Require(compressed<=1&&nameLength>0&&nameLength<=4096&&stream.Position+nameLength<=Math.Min(stream.Length,WadHeaderLimit),"Invalid archive entry metadata.");
            var raw=reader.ReadBytes(nameLength);Require(raw.Length==nameLength,"Truncated archive entry name.");
            string name=new UTF8Encoding(false,true).GetString(raw).TrimEnd('\0');
            Require(name.Length>0&&!name.Any(char.IsControl),"Invalid archive entry name.");
            long stored=compressed==1?packed:size;
            Require(offset<=stream.Length&&stored<=stream.Length-offset,"Archive entry outside file.");
            if(stored>0) earliestData=Math.Min(earliestData,offset);
            if(!names.Add(name.Replace('\\','/'))) ambiguous++;
            visit(new(name,offset,stored,size,compressed==1,PathRules.IsSafeRelativePath(name)));
        }
        Require(stream.Position<=earliestData,"Archive directory overlaps file data.");
        long headerBytes=stream.Position;stream.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[65536];long remaining=headerBytes;
        while(remaining>0) {
            int read=stream.Read(buffer,0,(int)Math.Min(buffer.Length,remaining));Require(read>0,"Archive directory changed.");
            hash.AppendData(buffer.AsSpan(0,read));remaining-=read;
        }
        return new WadDirectoryInfo(Path.GetFileName(file),version,stream.Length,count,headerBytes,ambiguous,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }
    static int InspectWad(string file,string query,int skip)
    {
        Require(query.Length<=256&&skip>=0&&skip<=WadEntryLimit,"Search or page offset outside bounds.");
        var results=new List<WadMetadata>(WadPageSize);int matched=0;
        var info=ReadWadDirectory(file,entry=>{
            if(!entry.entry.Contains(query,StringComparison.OrdinalIgnoreCase))return;
            if(matched>=skip&&results.Count<WadPageSize)results.Add(entry);matched++;
        });
        Print(new{schema=1,info.archive,info.version,info.bytes,info.entryCount,info.headerBytes,info.ambiguousNames,info.headerSha256,
            search=query,matched,offset=skip,nextOffset=skip+results.Count<matched?skip+results.Count:(int?)null,entries=results,
            scope="read-only directory metadata; no extraction, payload CRC, archive edits or compatibility claim"});return 0;
    }
}
