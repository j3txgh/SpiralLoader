// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System.Security.Cryptography;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record OriginalTextureInfo(string format,string headerStatus,int? width,int? height,int? mipLevels,string detail);

    static OriginalTextureInfo TextureHeader(string entry,ReadOnlySpan<byte> bytes)
    {
        string ext=Path.GetExtension(entry).ToLowerInvariant();
        if(ext==".png"){
            if(bytes.Length<33||!bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})||
                BinaryPrimitives.ReadUInt32BigEndian(bytes[8..])!=13||!bytes[12..16].SequenceEqual("IHDR"u8))
                return new("PNG","invalid-header",null,null,null,"Expected a PNG signature and IHDR chunk.");
            uint w=BinaryPrimitives.ReadUInt32BigEndian(bytes[16..]),h=BinaryPrimitives.ReadUInt32BigEndian(bytes[20..]);
            if(w is 0 or >32768||h is 0 or >32768||(ulong)w*h>268435456)
                return new("PNG","unsupported-dimensions",null,null,null,"Texture dimensions exceed preview limits.");
            uint crc=uint.MaxValue;
            foreach(byte value in bytes[12..29])crc=WadCrcTable[(crc^value)&255]^(crc>>8);
            if(~crc!=BinaryPrimitives.ReadUInt32BigEndian(bytes[29..]))
                return new("PNG","invalid-header",null,null,null,"PNG IHDR checksum did not match.");
            bool depthValid=bytes[25] switch {0=>bytes[24] is 1 or 2 or 4 or 8 or 16,2 or 4 or 6=>bytes[24] is 8 or 16,3=>bytes[24] is 1 or 2 or 4 or 8,_=>false};
            if(!depthValid||bytes[26]!=0||bytes[27]!=0||bytes[28]>1)
                return new("PNG","invalid-header",null,null,null,"PNG IHDR fields are invalid.");
            return new("PNG","header-valid",(int)w,(int)h,1,$"Bit depth {bytes[24]}, color type {bytes[25]}; image payload not decoded.");
        }
        if(ext==".dds"){
            if(bytes.Length<128||!bytes[..4].SequenceEqual("DDS "u8)||BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..])!=124||
               BinaryPrimitives.ReadUInt32LittleEndian(bytes[76..])!=32)
                return new("DDS","invalid-header",null,null,null,"Expected a DDS header and pixel format descriptor.");
            uint h=BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]),w=BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]);
            uint mips=BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]);if(mips==0)mips=1;
            if(w is 0 or >32768||h is 0 or >32768||(ulong)w*h>268435456||mips>16)
                return new("DDS","unsupported-dimensions",null,null,null,"Texture dimensions or mip count exceed preview limits.");
            bool dx10=bytes[84..88].SequenceEqual("DX10"u8);
            if(dx10&&bytes.Length<148)return new("DDS","invalid-header",null,null,null,"Missing DDS DX10 extension header.");
            return new("DDS","header-valid",(int)w,(int)h,(int)mips,dx10?"DX10 extension present; image payload not decoded.":"Legacy DDS header; image payload not decoded.");
        }
        return new(ext.Length>0?ext[1..].ToUpperInvariant():"Unknown","not-inspected",null,null,null,"File type has no bounded texture header inspector.");
    }

    static int InspectOriginalResource(string workspace,string profile,string target,string entry,string? expectedRevision)
    {
        Require(PathRules.IsSafeRelativePath(target)&&PathRules.IsSafeRelativePath(entry),"Select a declared target and resource entry.");
        target=PathRules.Normalize(target);entry=PathRules.Normalize(entry);
        string root=SafeDir(Path.Combine(workspace,"staged",profile));
        var pointer=ReadPointer(root);Require(pointer!=null,"Stage a profile first.");
        string revision=pointer!.Current;
        Require(expectedRevision==null||expectedRevision==revision,"Stage changed; review resources again.");
        var plan=BuildAssetPreview(root,revision,profile);
        Require(plan.valid,"Resolve resource conflicts before inspecting a winner.");
        var matches=plan.entries.Where(e=>e.kind=="Wad"&&e.target==target&&PathRules.Normalize(e.entryPath)==entry).ToArray();
        Require(matches.Length==1,"Select one exact staged resource winner.");
        var resource=matches[0];
        Require(PathRules.IsSafeRelativePath(resource.source),"Invalid staged source path.");
        string mods=SafeDir(Path.Combine(root,revision,"mods"));
        string originalPath=SafeFile(Path.Combine(mods,resource.source));
        using var stream=File.OpenRead(originalPath);
        Require(stream.Length==resource.bytes,"Staged resource size changed.");
        byte[] header=new byte[(int)Math.Min(148,stream.Length)];stream.ReadExactly(header);stream.Position=0;
        string sha=Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        Require(sha==resource.sha256,"Staged resource hash changed.");
        var texture=TextureHeader(entry,header);
        VerifyStage(root,revision);
        Print(new{profile,revision,target,entry,resource.modId,resource.bytes,resource.sha256,texture,originalPath,
            scope="Read-only original staged resource header inspection. No extraction from game archives, texture decoding or compatibility claim."});
        return 0;
    }
}
