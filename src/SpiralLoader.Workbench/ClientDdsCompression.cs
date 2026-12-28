// SPDX-License-Identifier: AGPL-3.0-only
// Deterministic original-art encoding for legacy client BC1/BC2/BC3 textures.
using System.Buffers.Binary;

namespace SpiralLoader.Workbench;

internal static class ClientDdsCompression
{
    internal static byte[] Encode(byte[] bgra, int width, int height, int mips, string format)
    {
        int kind = format switch { "bc1" => 1, "bc2" => 2, "bc3" => 3, _ => throw new ArgumentException("Unsupported DDS compression.") };
        if (width is < 1 or > 2048 || height is < 1 or > 2048 || mips is < 1 or > 12)
            throw new InvalidDataException("Invalid image dimensions or mip count.");
        int blockBytes = kind == 1 ? 8 : 16;
        using var output = new MemoryStream();
        byte[] header = new byte[128];
        "DDS "u8.CopyTo(header);
        void Set(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(offset), value);
        Set(4, 124); Set(8, mips > 1 ? 0xa1007u : 0x81007u); Set(12, (uint)height); Set(16, (uint)width);
        // The reviewed local client uses zero in this legacy linear-size field.
        // The payload has the exact derived block count for every level.
        Set(20, 0); Set(28, mips > 1 ? (uint)mips : 0);
        Set(76, 32); Set(80, 4); Set(84, kind switch { 1 => 0x31545844u, 2 => 0x33545844u, _ => 0x35545844u });
        Set(108, mips > 1 ? 0x401008u : 0x1000u);
        output.Write(header);
        int offset = 128, w = width, h = height;
        Span<uint> block = stackalloc uint[16];
        Span<byte> encoded = stackalloc byte[16];
        for (int level = 0; level < mips; level++)
        {
            int bytes = checked(w * h * 4);
            if (offset > bgra.Length - bytes) throw new InvalidDataException("Incomplete source mip chain.");
            for (int y = 0; y < h; y += 4)
                for (int x = 0; x < w; x += 4)
                {
                    for (int i = 0; i < 16; i++)
                    {
                        int sx = Math.Min(x + i % 4, w - 1), sy = Math.Min(y + i / 4, h - 1);
                        block[i] = BinaryPrimitives.ReadUInt32LittleEndian(bgra.AsSpan(offset + (sy * w + sx) * 4));
                    }
                    encoded.Clear();
                    if (kind == 2) EncodeExplicitAlpha(block, encoded);
                    if (kind == 3) EncodeInterpolatedAlpha(block, encoded);
                    EncodeColor(block, encoded[(kind == 1 ? 0 : 8)..], kind == 1);
                    output.Write(encoded[..blockBytes]);
                }
            offset += bytes;
            if (level + 1 < mips && w == 1 && h == 1) throw new InvalidDataException("Excess mip levels.");
            w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
        }
        if (offset != bgra.Length) throw new InvalidDataException("Unexpected trailing source pixels.");
        return output.ToArray();
    }

    static ushort Quantize(uint c) => (ushort)((((c >> 16 & 255) * 31 + 127) / 255 << 11)
        | (((c >> 8 & 255) * 63 + 127) / 255 << 5) | ((c & 255) * 31 + 127) / 255);

    static uint Expand(ushort value)
    {
        uint r = (uint)(value >> 11), g = (uint)(value >> 5 & 63), b = (uint)(value & 31);
        return ((r << 3 | r >> 2) << 16) | ((g << 2 | g >> 4) << 8) | (b << 3 | b >> 2);
    }

    static uint Blend(uint a, uint b, int wa, int wb, int divisor)
    {
        uint value = 0;
        for (int shift = 0; shift < 24; shift += 8)
            value |= (uint)((wa * (int)(a >> shift & 255) + wb * (int)(b >> shift & 255)) / divisor) << shift;
        return value;
    }

    static int Distance(uint a, uint b)
    {
        int dr = (int)(a >> 16 & 255) - (int)(b >> 16 & 255);
        int dg = (int)(a >> 8 & 255) - (int)(b >> 8 & 255);
        int db = (int)(a & 255) - (int)(b & 255);
        return dr * dr + dg * dg + db * db;
    }

    static void EncodeColor(ReadOnlySpan<uint> pixels, Span<byte> bytes, bool bc1)
    {
        bool transparent = false;
        int first = -1, best = -1;
        uint a = 0, b = 0;
        for (int i = 0; i < 16; i++)
        {
            if (bc1 && pixels[i] >> 24 < 128) { transparent = true; continue; }
            if (first < 0) { first = i; a = b = pixels[i]; }
            for (int j = 0; j < i; j++)
            {
                if (bc1 && pixels[j] >> 24 < 128) continue;
                int d = Distance(pixels[i], pixels[j]);
                if (d > best) { best = d; a = pixels[i]; b = pixels[j]; }
            }
        }
        ushort c0 = Quantize(a), c1 = Quantize(b);
        if (transparent)
        {
            if (c0 > c1) (c0, c1) = (c1, c0);
        }
        else
        {
            if (c0 < c1) (c0, c1) = (c1, c0);
            // BC1 four-color mode needs strictly decreasing endpoints.
            if (bc1 && c0 == c1)
            {
                if (c0 < ushort.MaxValue) c0++; else c1--;
            }
        }
        Span<uint> palette = stackalloc uint[4];
        palette[0] = Expand(c0); palette[1] = Expand(c1);
        palette[2] = transparent ? Blend(palette[0], palette[1], 1, 1, 2) : Blend(palette[0], palette[1], 2, 1, 3);
        palette[3] = transparent ? 0 : Blend(palette[0], palette[1], 1, 2, 3);
        uint indices = 0;
        for (int i = 0; i < 16; i++)
        {
            int selected = 3, error = int.MaxValue;
            if (!transparent || pixels[i] >> 24 >= 128)
                for (int j = 0; j < (transparent ? 3 : 4); j++)
                {
                    int d = Distance(pixels[i], palette[j]);
                    if (d < error) { selected = j; error = d; }
                }
            indices |= (uint)selected << (2 * i);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, c0);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[2..], c1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], indices);
    }

    static void EncodeExplicitAlpha(ReadOnlySpan<uint> pixels, Span<byte> bytes)
    {
        ulong packed = 0;
        for (int i = 0; i < 16; i++) packed |= (ulong)(((pixels[i] >> 24) * 15 + 127) / 255) << (4 * i);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, packed);
    }

    static void EncodeInterpolatedAlpha(ReadOnlySpan<uint> pixels, Span<byte> bytes)
    {
        int lo = 255, hi = 0;
        foreach (uint p in pixels) { int alpha = (int)(p >> 24); lo = Math.Min(lo, alpha); hi = Math.Max(hi, alpha); }
        Span<int> palette = stackalloc int[8];
        palette[0] = hi; palette[1] = lo;
        for (int i = 1; i <= 6; i++) palette[i + 1] = ((7 - i) * hi + i * lo) / 7;
        ulong packed = 0;
        for (int i = 0; i < 16; i++)
        {
            int alpha = (int)(pixels[i] >> 24), nearest = 0, error = int.MaxValue;
            // When endpoints are identical, index 0 is exact in both BC3 modes.
            for (int j = 0; j < (hi == lo ? 1 : 8); j++)
            {
                int d = Math.Abs(alpha - palette[j]);
                if (d < error) { nearest = j; error = d; }
            }
            packed |= (ulong)nearest << (3 * i);
        }
        bytes[0] = (byte)hi; bytes[1] = (byte)lo;
        for (int i = 0; i < 6; i++) bytes[2 + i] = (byte)(packed >> (8 * i));
    }
}
