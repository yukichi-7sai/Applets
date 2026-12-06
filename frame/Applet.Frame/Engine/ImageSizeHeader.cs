using System.Buffers.Binary;

namespace at365.Frame;

internal static class ImageSizeHeader
{
    public static Size? Read(Stream stream, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Span<byte> signature = stackalloc byte[2];
        if (stream.ReadAtLeast(signature, signature.Length, false) != signature.Length)
            return null;

        return (signature[0], signature[1]) switch
        {
            (0x89, 0x50) => ReadPng(stream),
            (0xff, 0xd8) => ReadJpeg(stream, token),
            (0x42, 0x4d) => ReadBmp(stream),
            _ => null,
        };
    }

    private static Size? ReadPng(Stream stream)
    {
        if (stream.Length < 33) return null;
        Span<byte> header = stackalloc byte[31];
        stream.ReadExactly(header);
        if (!header[..6].SequenceEqual("NG\r\n\u001a\n"u8)
            || BinaryPrimitives.ReadUInt32BigEndian(header[6..]) != 13
            || !header.Slice(10, 4).SequenceEqual("IHDR"u8))
            return null;

        int width = BinaryPrimitives.ReadInt32BigEndian(header[14..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(header[18..]);
        return width > 0 && height > 0 ? new Size(width, height) : null;
    }

    private static Size? ReadJpeg(Stream stream, CancellationToken token)
    {
        Span<byte> lengthBytes = stackalloc byte[2];
        Span<byte> frame = stackalloc byte[6];
        while (stream.Position < stream.Length)
        {
            token.ThrowIfCancellationRequested();
            if (stream.ReadByte() != 0xff) return null;

            int marker;
            do
            {
                token.ThrowIfCancellationRequested();
                marker = stream.ReadByte();
            } while (marker == 0xff);

            if (marker is <= 0 or 0xd8 or 0xd9 or 0xda) return null;
            if (marker == 0x01 || marker is >= 0xd0 and <= 0xd7) continue;
            if (stream.Length - stream.Position < lengthBytes.Length) return null;

            stream.ReadExactly(lengthBytes);
            int length = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
            int payloadLength = length - lengthBytes.Length;
            if (payloadLength < 0 || payloadLength > stream.Length - stream.Position) return null;

            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            {
                if (payloadLength < frame.Length) return null;
                stream.ReadExactly(frame);
                int height = BinaryPrimitives.ReadUInt16BigEndian(frame[1..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(frame[3..]);
                int components = frame[5];
                return width > 0 && height > 0 && components > 0 && length == 8 + 3 * components
                    ? new Size(width, height)
                    : null;
            }

            stream.Seek(payloadLength, SeekOrigin.Current);
        }
        return null;
    }

    private static Size? ReadBmp(Stream stream)
    {
        if (stream.Length < 26) return null;
        Span<byte> header = stackalloc byte[16];
        stream.ReadExactly(header);
        uint pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint dibSize = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        if (pixelOffset < 14L + dibSize || pixelOffset >= stream.Length) return null;

        int width, height, planes, bitsPerPixel;
        uint compression = 0;
        if (dibSize == 12)
        {
            stream.ReadExactly(header[..8]);
            width = BinaryPrimitives.ReadUInt16LittleEndian(header);
            height = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
            planes = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
            bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        }
        else if (dibSize >= 40)
        {
            stream.ReadExactly(header);
            width = BinaryPrimitives.ReadInt32LittleEndian(header);
            int rawHeight = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
            if (rawHeight == int.MinValue) return null;
            height = Math.Abs(rawHeight);
            planes = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
            bitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
            compression = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        }
        else return null;

        if (width <= 0 || height <= 0 || planes != 1 || bitsPerPixel is not (1 or 2 or 4 or 8 or 16 or 24 or 32))
            return null;

        if (compression is 0 or 3 or 6)
        {
            long stride = ((long)width * bitsPerPixel + 31) / 32 * 4;
            if (height > (stream.Length - pixelOffset) / stride) return null;
        }
        return new Size(width, height);
    }
}
