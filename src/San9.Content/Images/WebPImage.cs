using System.Buffers.Binary;

namespace San9.Content.Images;

/// <summary>
/// Reads the WebP container header for package validation only.
/// Pixel decoding belongs to the client image loader; the content layer stays decoder-free.
/// </summary>
public static class WebPImage
{
    /// <summary>Returns the declared pixel layout (width, height, channels) without decoding pixels.</summary>
    public static (int Width, int Height, int Channels) Describe(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20 || !data[..4].SequenceEqual("RIFF"u8) || !data[8..12].SequenceEqual("WEBP"u8))
            throw new InvalidDataException("Invalid WebP signature.");
        uint riffLength = BinaryPrimitives.ReadUInt32LittleEndian(data[4..8]);
        if (riffLength + 8u != (uint)data.Length) throw new InvalidDataException("Invalid WebP container length.");

        int pos = 12, width = 0, height = 0;
        bool alpha = false, frame = false;
        while (pos < data.Length)
        {
            if (data.Length - pos < 8) throw new InvalidDataException("Truncated WebP chunk.");
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 4)..(pos + 8)]);
            if (size > (uint)(data.Length - pos - 8) || pos > data.Length - 8 - (int)size - (int)(size & 1u))
                throw new InvalidDataException("Invalid WebP chunk length.");
            var id = data[pos..(pos + 4)];
            var payload = data[(pos + 8)..(pos + 8 + (int)size)];
            if (id.SequenceEqual("VP8X"u8))
            {
                if (payload.Length < 10 || (payload[0] & 0xc1) != 0)
                    throw new InvalidDataException("Unsupported WebP extended header.");
                if ((payload[0] & 0x02) != 0) throw new InvalidDataException("Animated WebP is not supported.");
                alpha |= (payload[0] & 0x10) != 0;
                width = 1 + payload[4] + (payload[5] << 8) + (payload[6] << 16);
                height = 1 + payload[7] + (payload[8] << 8) + (payload[9] << 16);
            }
            else if (id.SequenceEqual("VP8 "u8))
            {
                if (payload.Length < 10 || payload[3] != 0x9d || payload[4] != 0x01 || payload[5] != 0x2a)
                    throw new InvalidDataException("Invalid WebP lossy frame.");
                width = BinaryPrimitives.ReadUInt16LittleEndian(payload[6..8]) & 0x3fff;
                height = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..10]) & 0x3fff;
                frame = true;
            }
            else if (id.SequenceEqual("VP8L"u8))
            {
                if (payload.Length < 5 || payload[0] != 0x2f)
                    throw new InvalidDataException("Invalid WebP lossless frame.");
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(payload[1..5]);
                width = (int)(bits & 0x3fff) + 1;
                height = (int)((bits >> 14) & 0x3fff) + 1;
                alpha |= (bits & (1u << 28)) != 0;
                frame = true;
            }
            else if (id.SequenceEqual("ALPH"u8)) alpha = true;
            else if (id.SequenceEqual("ANIM"u8) || id.SequenceEqual("ANMF"u8))
                throw new InvalidDataException("Animated WebP is not supported.");

            pos += 8 + (int)size + (int)(size & 1u);
        }
        if (!frame || width <= 0 || height <= 0) throw new InvalidDataException("Incomplete WebP image.");
        int channels = alpha ? 4 : 3;
        PngImage.ValidateDimensions(width, height, channels);
        return (width, height, channels);
    }
}
