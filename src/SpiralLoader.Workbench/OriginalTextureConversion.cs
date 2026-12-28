// SPDX-License-Identifier: AGPL-3.0-only
// Original image conversion only. PNG filtering/chunk reference: https://www.w3.org/TR/png-3/
using System.Buffers.Binary;
using System.IO.Compression;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static (byte[] dds,int width,int height,int mipLevels) OriginalPngAsDds(byte[] file,bool mipmaps,int maxLevels=int.MaxValue)
    {
        Require(file.Length is >=33 and <=8*1024*1024&&file.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}),"Select a bounded PNG file.");
        int position=8,chunks=0,width=0,height=0,bpp=0;bool idat=false,afterIdat=false,ended=false;
        using var compressed=new MemoryStream();
        while(position<file.Length){
            Require(++chunks<=4096&&file.Length-position>=12,"Invalid or oversized PNG chunk directory.");
            uint length=BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
            Require(length<=file.Length-position-12,"Truncated PNG chunk.");
            int len=(int)length;var type=file.AsSpan(position+4,4);var data=file.AsSpan(position+8,len);
            uint crc=uint.MaxValue;foreach(byte b in file.AsSpan(position+4,4+len))crc=WadCrcTable[(crc^b)&255]^(crc>>8);
            Require(~crc==BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position+8+len)),"PNG chunk checksum mismatch.");
            if(chunks==1){
                Require(type.SequenceEqual("IHDR"u8)&&len==13,"Expected PNG IHDR.");
                uint w=BinaryPrimitives.ReadUInt32BigEndian(data),h=BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                Require(w is >0 and <=2048&&h is >0 and <=2048,"PNG dimensions exceed the 2048 by 2048 conversion limit.");
                Require(data[8]==8&&data[9] is 2 or 6&&data[10]==0&&data[11]==0&&data[12]==0,"Only non-interlaced 8-bit RGB or RGBA PNG is supported.");
                width=(int)w;height=(int)h;bpp=data[9]==2?3:4;
            }else if(type.SequenceEqual("IDAT"u8)){
                Require(!afterIdat,"Nonconsecutive PNG image data.");
                compressed.Write(data);idat=true;
            }else if(type.SequenceEqual("IEND"u8)){
                Require(len==0&&idat&&position+12==file.Length,"Invalid PNG ending.");ended=true;break;
            }else{
                if(idat)afterIdat=true;
                Require(!type.SequenceEqual("IHDR"u8)&&!type.SequenceEqual("tRNS"u8)&&!type.SequenceEqual("acTL"u8)&&
                    !type.SequenceEqual("fcTL"u8)&&!type.SequenceEqual("fdAT"u8),"Animated, transparency-keyed or malformed PNG is unsupported.");
                Require((type[0]&32)!=0||type.SequenceEqual("PLTE"u8),"Unsupported critical PNG chunk.");
            }
            position=checked(position+len+12);
        }
        Require(ended&&width>0&&height>0,"Incomplete PNG image.");
        int stride=checked(width*bpp);
        byte[] scan=new byte[checked((stride+1)*height)];
        compressed.Position=0;
        using(var z=new ZLibStream(compressed,CompressionMode.Decompress,leaveOpen:true)){
            z.ReadExactly(scan);Require(z.ReadByte()==-1,"PNG inflated data exceeds the expected image size.");
        }
        byte[] previous=new byte[stride],row=new byte[stride];
        byte[] dds=new byte[checked(128+width*height*4)];
        "DDS "u8.CopyTo(dds);
        void Set(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(offset),value);
        Set(4,124);Set(8,0x100f);Set(12,(uint)height);Set(16,(uint)width);Set(20,(uint)(width*4));Set(28,1);
        Set(76,32);Set(80,0x41);Set(88,32);Set(92,0x00ff0000);Set(96,0x0000ff00);Set(100,0x000000ff);Set(104,0xff000000);Set(108,0x1000);
        static int Paeth(int a,int b,int c){
            int p=a+b-c,pa=Math.Abs(p-a),pb=Math.Abs(p-b),pc=Math.Abs(p-c);
            return pa<=pb&&pa<=pc?a:pb<=pc?b:c;
        }
        for(int y=0;y<height;y++){
            int from=y*(stride+1);byte filter=scan[from];Require(filter<=4,"Unsupported PNG row filter.");
            for(int i=0;i<stride;i++){
                int a=i>=bpp?row[i-bpp]:0,b=previous[i],c=i>=bpp?previous[i-bpp]:0;
                int predictor=filter switch{0=>0,1=>a,2=>b,3=>(a+b)/2,_=>Paeth(a,b,c)};
                row[i]=unchecked((byte)(scan[from+1+i]+predictor));
            }
            for(int x=0;x<width;x++){
                int fromPixel=x*bpp,to=128+(y*width+x)*4;
                dds[to]=row[fromPixel+2];dds[to+1]=row[fromPixel+1];dds[to+2]=row[fromPixel];dds[to+3]=bpp==4?row[fromPixel+3]:(byte)255;
            }
            (previous,row)=(row,previous);
        }
        int levels=1;
        if(mipmaps&&(width>1||height>1)){
            using var chain=new MemoryStream();
            chain.Write(dds);
            byte[] pixels=dds[128..];int w=width,h=height;
            while((w>1||h>1)&&levels<maxLevels){
                int nw=Math.Max(1,w/2),nh=Math.Max(1,h/2);
                byte[] down=new byte[checked(nw*nh*4)];
                for(int y=0;y<nh;y++)for(int x=0;x<nw;x++){
                    int sx0=x*w/nw,sx1=(x+1)*w/nw,sy0=y*h/nh,sy1=(y+1)*h/nh;
                    int alpha=0,blue=0,green=0,red=0,count=0;
                    for(int sy=sy0;sy<sy1;sy++)for(int sx=sx0;sx<sx1;sx++){
                        int i=(sy*w+sx)*4,a=pixels[i+3];alpha+=a;blue+=pixels[i]*a;green+=pixels[i+1]*a;red+=pixels[i+2]*a;count++;
                    }
                    int dest=(y*nw+x)*4;
                    if(alpha>0){down[dest]=(byte)((blue+alpha/2)/alpha);down[dest+1]=(byte)((green+alpha/2)/alpha);down[dest+2]=(byte)((red+alpha/2)/alpha);}
                    down[dest+3]=(byte)((alpha+count/2)/count);
                }
                chain.Write(down);pixels=down;w=nw;h=nh;levels++;
            }
            dds=chain.ToArray();
            Set(8,0x2100f);Set(28,(uint)levels);Set(108,0x401008);
        }
        return(dds,width,height,levels);
    }

    static byte[] ReadOriginalPng(string source)
    {
        Require(Path.IsPathFullyQualified(source)&&Path.GetExtension(source).Equals(".png",StringComparison.OrdinalIgnoreCase),"Choose a local original PNG.");
        using var stream=File.OpenRead(SafeFile(source));
        Require(stream.Length is >0 and <=8*1024*1024,"PNG exceeds the 8 MiB input limit.");
        byte[] file=new byte[(int)stream.Length];stream.ReadExactly(file);Require(stream.ReadByte()==-1,"PNG source changed.");
        return file;
    }

    static string FileSha(byte[] file)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)).ToLowerInvariant();

    static int AddConvertedTexture(string workspace,string id,string entry,byte[] dds,object metadata)
    {
        string temp=Path.Combine(SafeDir(Path.Combine(workspace,"authored")),"original-convert-"+Guid.NewGuid().ToString("N")+".dds");
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){output.Write(dds);output.Flush(true);}
            return AddOriginalResource(workspace,id,temp,entry,metadata);
        }finally{
            if(File.Exists(temp))File.Delete(SafeFile(temp));
        }
    }

    static int ConvertOriginalPng(string workspace,string id,string source,string entry,bool mipmaps,string format="bgra8")
    {
        Require(Path.GetExtension(entry).Equals(".dds",StringComparison.OrdinalIgnoreCase),"Choose a DDS entry.");
        AuthoredPackPath(workspace,id);PortableResourceParts(entry);
        byte[] file=ReadOriginalPng(source);
        var converted=OriginalPngAsDds(file,mipmaps);
        if(format!="bgra8")converted.dds=ClientDdsCompression.Encode(converted.dds,converted.width,converted.height,converted.mipLevels,format);
        return AddConvertedTexture(workspace,id,entry,converted.dds,new{format=format=="bgra8"?"Uncompressed BGRA8 DDS":format.ToUpperInvariant()+" client DDS",converted.width,converted.height,converted.mipLevels,sourceSha256=FileSha(file)});
    }

    static ClientTextureTarget ReadClientTextureTarget(string archive,string baseSha,string entry)
    {
        Require(Path.IsPathFullyQualified(archive)&&Path.GetExtension(archive).Equals(".wad",StringComparison.OrdinalIgnoreCase),"Choose an absolute local BYOD WAD.");
        PortableResourceParts(entry);
        using var stream=File.OpenRead(SafeFile(archive));
        return ClientTextureArchive.Inspect(stream,baseSha,PathRules.Normalize(entry));
    }

    static int InspectClientTexture(string archive,string baseSha,string entry)
    {
        var target=ReadClientTextureTarget(archive,baseSha,entry);
        Print(new{target,scope="Verified local DDS layout metadata only; no original pixels extracted or exported."});
        return 0;
    }

    static int ConvertClientPng(string workspace,string id,string originalPng,string archive,string baseSha,string entry)
    {
        var manifest=Manifest(AuthoredPackPath(workspace,id));
        Require(Path.GetFileName(archive).Equals(Path.GetFileName(PathRules.Normalize(manifest.Assets[0].Target)),StringComparison.OrdinalIgnoreCase),
            "Local WAD filename must match the authored pack target.");
        var target=ReadClientTextureTarget(archive,baseSha,entry);
        var layout=target.Layout;
        Require(layout.Width<=2048&&layout.Height<=2048,"Target dimensions exceed the original PNG authoring limit.");
        byte[] file=ReadOriginalPng(originalPng);
        var converted=OriginalPngAsDds(file,layout.Mips>1,(int)layout.Mips);
        Require(converted.width==layout.Width&&converted.height==layout.Height&&converted.mipLevels==layout.Mips,
            $"Original PNG must match target dimensions {layout.Width}x{layout.Height} and {layout.Mips} levels; no automatic resizing.");
        byte[] dds=converted.dds;
        if(layout.Format.StartsWith("bc",StringComparison.Ordinal))
            dds=ClientDdsCompression.Encode(dds,converted.width,converted.height,converted.mipLevels,layout.Format);
        else
        {
            for(int i=128;i<dds.Length;i+=4){
                Require(layout.Alpha!=0||dds[i+3]==255,"The local target has no alpha channel; use opaque original art.");
                if(layout.Format=="rgba8")(dds[i],dds[i+2])=(dds[i+2],dds[i]);
            }
        }
        // Reproduce the validated layout fields, not the original DDS header or
        // pixels. Build retains the original archive header independently.
        BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(20),layout.Pitch);
        uint[] fields=[layout.Flags,layout.FourCc,layout.Bits,layout.Red,layout.Green,layout.Blue,layout.Alpha];
        for(int i=0;i<fields.Length;i++)BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(80+i*4),fields[i]);
        ClientTextureArchive.VerifyLayout(dds,target);
        return AddConvertedTexture(workspace,id,entry,dds,new{format=layout.Format,width=layout.Width,height=layout.Height,mipLevels=layout.Mips,
            sourceSha256=FileSha(file),target=target.Entry,baseSha256=target.BaseSha256,textureSha256=target.TextureSha256,
            targetBytes=target.DecodedBytes,scope="Original pixels encoded to exact reviewed local target layout; no base pixels copied."});
    }
}
