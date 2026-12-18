using System.Drawing;
using System.Buffers.Binary;

namespace JungleScreen;

internal static class JpegFrame
{
    internal static void Validate(ReadOnlySpan<byte> jpeg, DisplayProfile profile)
    {
        if (jpeg.Length > profile.MaxJpegBytes)
            throw new ArgumentException($"JPEG превышает предел {profile.MaxJpegBytes} байт.", nameof(jpeg));

        Size size = ReadSize(jpeg);
        if (size != profile.WireSize)
            throw new ArgumentException($"Ожидается JPEG {profile.WireSize.Width} × {profile.WireSize.Height}.", nameof(jpeg));
    }

    private static Size ReadSize(ReadOnlySpan<byte> jpeg)
    {
        if (jpeg.Length < 4 || !jpeg[..2].SequenceEqual(new byte[] { 0xFF, 0xD8 }) ||
            !jpeg[^2..].SequenceEqual(new byte[] { 0xFF, 0xD9 }))
            return Size.Empty;

        for (int position = 2; position < jpeg.Length - 2;)
        {
            if (jpeg[position++] != 0xFF)
                return Size.Empty;
            while (position < jpeg.Length && jpeg[position] == 0xFF)
                position++;
            if (position + 2 >= jpeg.Length)
                return Size.Empty;

            byte marker = jpeg[position++];
            if (marker is 0xD9 or 0xDA)
                return Size.Empty;
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[position..]);
            if (length < 2 || length > jpeg.Length - position)
                return Size.Empty;

            if (marker is 0xC0 or 0xC1 or 0xC2 && length >= 8)
            {
                int height = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 3)..]);
                int width = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 5)..]);
                return new Size(width, height);
            }
            position += length;
        }

        return Size.Empty;
    }
}
