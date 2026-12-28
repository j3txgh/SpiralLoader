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

    // Convert only user-supplied original PCM. The target contributes layout
    // metadata, never sample data. No time stretching or pitch manipulation.
    internal static byte[] Fit(byte[] original,ClientPcmLayout target,string mode)
    {
        var from=Parse(original);
        Need(target.Channels is 1 or 2&&target.SampleRate is >=8000 and <=96000&&target.Frames>0
            &&target.Frames<=target.SampleRate*30&&target.DataBytes==target.Frames*target.Channels*2,
            "Invalid requested PCM16 target layout.");
        Need(mode is "exact" or "pad" or "trim","Choose exact, pad or trim.");
        int converted=Math.Max(1,(int)(((long)from.Frames*target.SampleRate+from.SampleRate/2)/from.SampleRate));
        Need(converted==target.Frames||mode=="pad"&&converted<target.Frames||mode=="trim"&&converted>target.Frames,
            "Original duration differs from the target; choose an explicit permitted pad or trim.");
        int active=Math.Min(converted,target.Frames);
        byte[] result=new byte[44+target.DataBytes];
        "RIFF"u8.CopyTo(result);BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4),(uint)(result.Length-8));
        "WAVEfmt "u8.CopyTo(result.AsSpan(8));BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(16),16);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20),1);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(22),(ushort)target.Channels);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(24),(uint)target.SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(28),(uint)(target.SampleRate*target.Channels*2));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(32),(ushort)(target.Channels*2));
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(34),16);
        "data"u8.CopyTo(result.AsSpan(36));BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(40),(uint)target.DataBytes);

        int Read(int frame,int channel)
        {
            int p=from.DataOffset+frame*from.Channels*2;
            int first=BinaryPrimitives.ReadInt16LittleEndian(original.AsSpan(p));
            if(from.Channels==1)return first;
            int second=BinaryPrimitives.ReadInt16LittleEndian(original.AsSpan(p+2));
            return target.Channels==1?(first+second)/2:channel==0?first:second;
        }
        int Resample(int frame,int channel)
        {
            // Rational area averaging for downsampling, interpolation for
            // upsampling. Equal rates are exact sample copies.
            long start=(long)frame*from.SampleRate;
            if(from.SampleRate<=target.SampleRate)
            {
                int i=(int)Math.Min(start/target.SampleRate,from.Frames-1);
                long fraction=start%target.SampleRate;
                return (int)((Read(i,channel)*(target.SampleRate-fraction)+
                    Read(Math.Min(i+1,from.Frames-1),channel)*fraction)/target.SampleRate);
            }
            long end=Math.Min(start+from.SampleRate,(long)from.Frames*target.SampleRate);
            long sum=0,weight=0;
            for(long position=start;position<end;)
            {
                int i=(int)(position/target.SampleRate);
                long next=Math.Min(end,(long)(i+1)*target.SampleRate),length=next-position;
                sum+=Read(i,channel)*length;weight+=length;position=next;
            }
            return weight==0?Read(from.Frames-1,channel):(int)(sum/weight);
        }
        // A short tail fade only on explicit padding/trimming; no change to
        // a same-duration conversion or any source file. Unfilled frames are zero.
        int fade=converted==target.Frames?0:Math.Min(active,Math.Max(2,target.SampleRate/200));
        for(int frame=0;frame<active;frame++)
            for(int channel=0;channel<target.Channels;channel++)
            {
                int sample=Resample(frame,channel);
                if(fade>0&&frame>=active-fade)
                    sample=fade==1?0:sample*(active-1-frame)/(fade-1);
                BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(44+(frame*target.Channels+channel)*2),(short)sample);
            }
        var actual=Parse(result);
        Need(actual.Channels==target.Channels&&actual.SampleRate==target.SampleRate&&actual.Frames==target.Frames,
            "Converted PCM layout verification failed.");
        return result;
    }
}
