// SPDX-License-Identifier: AGPL-3.0-only
// Bounded RIFF/WAVE PCM16 layout validation; no playback, fetching or synthesis.
using System.Buffers.Binary;

namespace SpiralLoader.Runtime.Assets;

internal sealed record ClientPcmLayout(int Channels, int SampleRate, int Frames, int DataOffset, int DataBytes);
internal sealed record ClientSoundTarget(string Entry, string BaseSha256, string SoundSha256, bool Compressed, ClientPcmLayout Layout);

internal static class ClientPcmWave
{
    const int Limit = 16 * 1024 * 1024;
    static void Need(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException(reason);
    }
    internal static ClientPcmLayout Parse(byte[] bytes)
    {
        Need(bytes.Length is >= 44 and <= Limit && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8)
            && BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) == bytes.Length - 8,
            "Expected a complete, bounded RIFF/WAVE file.");
        int offset = 12, count = 0, channels = 0, sampleRate = 0, align = 0, dataStart = 0, dataBytes = 0;
        while (offset < bytes.Length)
        {
            Need(++count <= 1024 && bytes.Length - offset >= 8, "Truncated or oversized RIFF chunk table.");
            var id = bytes.AsSpan(offset, 4);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            long next = (long)offset + 8 + length + (length & 1);
            Need(next <= bytes.Length, "WAVE chunk extends past the RIFF boundary.");
            var data = bytes.AsSpan(offset + 8, (int)length);
            if (id.SequenceEqual("fmt "u8))
            {
                Need(channels == 0 && dataStart == 0 && (length == 16 || length == 18 && BinaryPrimitives.ReadUInt16LittleEndian(data[16..]) == 0),
                    "Duplicate, out-of-order or unsupported PCM format chunk.");
                Need(BinaryPrimitives.ReadUInt16LittleEndian(data) == 1 && BinaryPrimitives.ReadUInt16LittleEndian(data[14..]) == 16,
                    "Only little-endian integer PCM16 is supported.");
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                uint rate = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                align = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
                Need(channels is 1 or 2 && rate is >= 8000 and <= 96000 && align == channels * 2 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(data[8..]) == rate * (uint)align, "Invalid PCM16 format fields.");
                sampleRate = (int)rate;
            }
            else if (id.SequenceEqual("data"u8))
            {
                Need(channels != 0 && dataStart == 0 && length > 0 && length % align == 0,
                    "Missing format, duplicate data or incomplete PCM frame.");
                dataStart = offset + 8; dataBytes = (int)length;
                Need(dataBytes / align <= sampleRate * 30, "PCM sound exceeds the 30-second local effect limit.");
            }
            // Ancillary chunks remain opaque; their bounds were checked above.
            offset = (int)next;
        }
        Need(channels != 0 && dataStart != 0 && offset == bytes.Length, "Missing PCM format or data.");
        return new(channels, sampleRate, dataBytes / align, dataStart, dataBytes);
    }
}
