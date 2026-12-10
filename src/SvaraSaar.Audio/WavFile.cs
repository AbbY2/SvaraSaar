using System.Buffers.Binary;

namespace SvaraSaar.Audio;

/// <summary>Minimal 16-bit PCM mono WAV reader and writer for the clip queue (16 kHz).</summary>
public static class WavFile
{
    public static void Write(Stream stream, ReadOnlySpan<float> samples, int sampleRate = Segmenter.SampleRate)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var dataBytes = samples.Length * 2;
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);          // fmt chunk size
        BinaryPrimitives.WriteInt16LittleEndian(header[20..], 1);           // PCM
        BinaryPrimitives.WriteInt16LittleEndian(header[22..], 1);           // mono
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(header[32..], 2);           // block align
        BinaryPrimitives.WriteInt16LittleEndian(header[34..], 16);          // bits per sample
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
        stream.Write(header);

        var pcm = new byte[dataBytes];
        for (var i = 0; i < samples.Length; i++)
        {
            var v = (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), v);
        }

        stream.Write(pcm);
    }

    public static float[] Read(Stream stream, int expectedRate = Segmenter.SampleRate)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        if (new string(reader.ReadChars(4)) != "RIFF")
        {
            throw new InvalidDataException("Not a RIFF file.");
        }

        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE")
        {
            throw new InvalidDataException("Not a WAVE file.");
        }

        short channels = 0, bits = 0;
        var rate = 0;
        while (stream.Position < stream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            if (id == "fmt ")
            {
                var format = reader.ReadInt16();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                bits = reader.ReadInt16();
                stream.Seek(size - 16, SeekOrigin.Current);
                if (format != 1)
                {
                    throw new InvalidDataException("Only PCM WAV is supported.");
                }
            }
            else if (id == "data")
            {
                if (channels != 1 || bits != 16 || rate != expectedRate)
                {
                    throw new InvalidDataException($"Need {expectedRate} Hz mono 16-bit, got {rate} Hz, {channels} ch, {bits}-bit.");
                }

                var bytes = reader.ReadBytes(size);
                var samples = new float[bytes.Length / 2];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2)) / 32768f;
                }

                return samples;
            }
            else
            {
                stream.Seek(size + (size & 1), SeekOrigin.Current);
            }
        }

        throw new InvalidDataException("No data chunk.");
    }
}
