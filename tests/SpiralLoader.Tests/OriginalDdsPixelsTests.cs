// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using SpiralLoader.Workbench.Desktop;

namespace SpiralLoader.Tests;

public sealed class OriginalDdsPixelsTests
{
    static byte[] BlockFile(uint fourcc,int width=4,int height=4)
    {
        int blockBytes=fourcc==0x31545844u?8:16;
        byte[] data=new byte[128+((width+3)/4)*((height+3)/4)*blockBytes];"DDS "u8.CopyTo(data);
        void Set(int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset),value);
        Set(4,124);Set(8,0x81007);Set(12,(uint)height);Set(16,(uint)width);Set(20,(uint)blockBytes);Set(28,1);
        Set(76,32);Set(80,4);Set(84,fourcc);Set(108,0x1000);
        return data;
    }
    static void ColorBlock(byte[] data,int offset,ushort c0,ushort c1,uint indices)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset),c0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset+2),c1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset+4),indices);
    }
    internal static byte[] MakeBc1(){
        var data=BlockFile(0x31545844u);
        ColorBlock(data,128,0xf800,0x001f,0xe4e4e4e4);return data; // Each row chooses colors 0,1,2,3.
    }
    [Fact]
    public void Bc1OpaqueAndTransparentModes()
    {
        byte[] image=OriginalDdsPixels.Decode(MakeBc1(),4,4);
        Assert.Equal(new byte[]{0,0,255,255,255,0,0,255,85,0,170,255,170,0,85,255},image[..16]);
        var transparent=BlockFile(0x31545844u,2,2);
        ColorBlock(transparent,128,0x001f,0xf800,0xffffffff);
        Assert.Equal(new byte[16],OriginalDdsPixels.Decode(transparent,2,2));
    }
    [Fact]
    public void Bc2ExplicitAlphaAndBc3InterpolatedAlpha()
    {
        var bc2=BlockFile(0x33545844u);
        BinaryPrimitives.WriteUInt64LittleEndian(bc2.AsSpan(128),0x00000000000000f0);
        ColorBlock(bc2,136,0x001f,0xf800,0);
        byte[] explicitAlpha=OriginalDdsPixels.Decode(bc2,4,4);
        Assert.Equal(new byte[]{255,0,0,0,255,0,0,255},explicitAlpha[..8]);
        var bc3=BlockFile(0x35545844u);
        bc3[128]=255;bc3[129]=0;bc3[130]=0x3a; // First two alpha indices 2 and 7.
        ColorBlock(bc3,136,0xf800,0x001f,0);
        byte[] interpolated=OriginalDdsPixels.Decode(bc3,4,4);
        Assert.Equal(new byte[]{0,0,255,218,0,0,255,36},interpolated[..8]);
        bc3[128]=0;bc3[129]=255;bc3[130]=0x3e; // Alpha indices 6 and 7.
        byte[] transparent=OriginalDdsPixels.Decode(bc3,4,4);
        Assert.Equal(new byte[]{0,0,255,0,0,0,255,255},transparent[..8]);
    }
    [Fact]
    public void InvalidOrUnsupportedTexturesFailBeforeDecode()
    {
        Assert.Throws<InvalidDataException>(()=>OriginalDdsPixels.Decode(MakeBc1()[..130],4,4));
        Assert.Throws<InvalidDataException>(()=>OriginalDdsPixels.Decode(MakeBc1(),2,2));
        Assert.Throws<NotSupportedException>(()=>OriginalDdsPixels.Decode(BlockFile(0x30315844u),4,4));
        Assert.Throws<InvalidDataException>(()=>OriginalDdsPixels.Decode(MakeBc1(),4096,4096));
    }
}
