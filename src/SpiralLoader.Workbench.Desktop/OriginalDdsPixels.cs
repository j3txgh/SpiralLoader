// SPDX-License-Identifier: AGPL-3.0-only
// Bounded original-texture preview. Format reference:
// https://learn.microsoft.com/en-us/windows/win32/direct3d10/d3d10-graphics-programming-guide-resources-block-compression
using System.Buffers.Binary;

namespace SpiralLoader.Workbench.Desktop;

internal static class OriginalDdsPixels
{
    public static byte[] Decode(byte[] data,int width,int height)
    {
        if(width is <1 or >2048||height is <1 or >2048||data.Length>8*1024*1024||data.Length<128||
            !data.AsSpan(0,4).SequenceEqual("DDS "u8))throw new InvalidDataException("DDS preview exceeds bounds or has an invalid header.");
        uint Read(int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        if(Read(4)!=124||Read(76)!=32||Read(16)!=width||Read(12)!=height)
            throw new InvalidDataException("DDS header dimensions or sizes do not match metadata.");
        if((Read(112)&0xfe00u)!=0||(Read(112)&0x200000u)!=0||Read(24)>1)throw new NotSupportedException("Cubemap and volume DDS previews are unsupported.");
        uint pixelFlags=Read(80),fourcc=Read(84),bitCount=Read(88);
        if((pixelFlags&4)!=0)
        {
            int kind=fourcc switch {0x31545844u=>1,0x33545844u=>2,0x35545844u=>3,_=>0}; // DXT1, DXT3, DXT5
            if(kind==0)throw new NotSupportedException("Only legacy DXT1, DXT3 and DXT5 compressed previews are supported.");
            return DecodeBlocks(data,width,height,kind);
        }
        if((pixelFlags&0x40)==0||fourcc!=0||bitCount!=32)
            throw new NotSupportedException("Only uncompressed 32-bit RGB/RGBA DDS preview is supported.");
        static int Channel(uint mask)=>mask switch{0xff=>0,0xff00=>1,0xff0000=>2,0xff000000=>3,_=>-1};
        int r=Channel(Read(92)),g=Channel(Read(96)),b=Channel(Read(100)),a=Channel(Read(104));
        if(r<0||g<0||b<0||r==g||r==b||g==b||(Read(104)!=0&&(a<0||a==r||a==g||a==b)))
            throw new NotSupportedException("Unsupported DDS channel masks.");
        long rowBytes=(long)width*4,pitch=(Read(8)&8)!=0?Read(20):rowBytes;
        if(pitch<rowBytes||pitch>rowBytes+4096||128+pitch*height>data.Length)
            throw new InvalidDataException("DDS pixel rows are incomplete or invalid.");
        byte[] result=new byte[checked(width*height*4)];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            int from=checked((int)(128+pitch*y+x*4)),to=(y*width+x)*4;
            result[to]=data[from+b];result[to+1]=data[from+g];result[to+2]=data[from+r];result[to+3]=a>=0?data[from+a]:(byte)255;
        }
        return result;
    }

    static uint Rgb565(ushort value)
    {
        uint r=(uint)(value>>11),g=(uint)((value>>5)&63),b=(uint)(value&31);
        r=(r<<3)|(r>>2);g=(g<<2)|(g>>4);b=(b<<3)|(b>>2);
        return 0xff000000u|(r<<16)|(g<<8)|b;
    }
    static uint Blend(uint c0,uint c1,int w0,int w1,int denominator)
    {
        uint result=0xff000000u;
        for(int shift=0;shift<24;shift+=8){
            uint value=(uint)((w0*(int)((c0>>shift)&255)+w1*(int)((c1>>shift)&255))/denominator);
            result|=value<<shift;
        }
        return result;
    }
    static byte[] DecodeBlocks(byte[] data,int width,int height,int kind)
    {
        int nx=(width+3)/4,ny=(height+3)/4,blockBytes=kind==1?8:16;
        if(128L+(long)nx*ny*blockBytes>data.Length)throw new InvalidDataException("Compressed DDS base mip is truncated.");
        byte[] result=new byte[checked(width*height*4)];
        Span<uint> colors=stackalloc uint[4];Span<byte> alphas=stackalloc byte[8];
        int offset=128;
        for(int by=0;by<ny;by++)for(int bx=0;bx<nx;bx++,offset+=blockBytes){
            int colorOffset=offset+(kind==1?0:8);
            ushort c0=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(colorOffset));
            ushort c1=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(colorOffset+2));
            uint indices=BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(colorOffset+4));
            colors[0]=Rgb565(c0);colors[1]=Rgb565(c1);
            if(kind!=1||c0>c1){colors[2]=Blend(colors[0],colors[1],2,1,3);colors[3]=Blend(colors[0],colors[1],1,2,3);}
            else {colors[2]=Blend(colors[0],colors[1],1,1,2);colors[3]=0;}
            ulong alphaBits=0;
            if(kind==2)alphaBits=BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(offset));
            if(kind==3){
                alphas[0]=data[offset];alphas[1]=data[offset+1];
                if(alphas[0]>alphas[1])
                    for(int i=1;i<=6;i++)alphas[i+1]=(byte)(((7-i)*alphas[0]+i*alphas[1])/7);
                else{
                    for(int i=1;i<=4;i++)alphas[i+1]=(byte)(((5-i)*alphas[0]+i*alphas[1])/5);
                    alphas[6]=0;alphas[7]=255;
                }
                for(int i=0;i<6;i++)alphaBits|=(ulong)data[offset+2+i]<<(8*i);
            }
            for(int i=0;i<16;i++){
                int x=bx*4+i%4,y=by*4+i/4;if(x>=width||y>=height)continue;
                uint color=colors[(int)(indices>>(2*i)&3)];
                if(kind==2)color=(color&0xffffffu)|((uint)((alphaBits>>(4*i)&15)*17)<<24);
                if(kind==3)color=(color&0xffffffu)|((uint)alphas[(int)(alphaBits>>(3*i)&7)]<<24);
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan((y*width+x)*4),color);
            }
        }
        return result;
    }
}
