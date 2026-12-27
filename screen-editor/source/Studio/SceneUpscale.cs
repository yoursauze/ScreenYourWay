using System.Buffers;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;

namespace JungleScreen;

// Full-frame enlargement only. Other layouts need the GDI+ clip or its downsampling filter.
// Read each source row once, then interpolate vertical spans in the destination pixel format.
internal static class SceneUpscale
{
    internal static bool TryDraw(Bitmap image, Bitmap source, RectangleF crop)
    {
        int width = image.Width, height = image.Height;
        if (source.PixelFormat != PixelFormat.Format32bppRgb || image.PixelFormat != source.PixelFormat ||
            width < crop.Width || height < crop.Height || width > 1920 || height > 1920 ||
            width * (long)height < 500_000 || !Vector.IsHardwareAccelerated) return false;

        var input = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, source.PixelFormat);
        try
        {
            var output = image.LockBits(new Rectangle(Point.Empty, image.Size), ImageLockMode.WriteOnly, image.PixelFormat);
            try
            {
                var rows = ArrayPool<uint>.Shared.Rent(width * 2);
                try { Scale(input, output, crop, rows); }
                finally { ArrayPool<uint>.Shared.Return(rows); }
            }
            finally { image.UnlockBits(output); }
        }
        finally { source.UnlockBits(input); }
        return true;
    }

    private static int Position(int i, int length, float origin, float span, int limit) =>
        Math.Clamp((int)Math.Round((origin + (i + 0.5) * span / length - 0.5) * 256), 0, (limit - 1) * 256);

    private static unsafe void Scale(BitmapData src, BitmapData dst, RectangleF crop, uint[] rows)
    {
        int w = dst.Width;
        Span<int> columns = stackalloc int[w];
        for (int x = 0; x < w; x++)
            columns[x] = Position(x, w, crop.X, crop.Width, src.Width);

        Span<uint> top = rows.AsSpan(0, w), bottom = rows.AsSpan(w, w);
        int last = -2;
        for (int y = 0; y < dst.Height; y++)
        {
            int p = Position(y, dst.Height, crop.Y, crop.Height, src.Height);
            int row = p >> 8;
            if (row != last)
            {
                if (row == last + 1)
                {
                    var previous = top;
                    top = bottom;
                    bottom = previous;
                }
                else Horizontal(src, row, columns, top);
                Horizontal(src, Math.Min(row + 1, src.Height - 1), columns, bottom);
                last = row;
            }
            var output = new Span<byte>((void*)(dst.Scan0 + y * dst.Stride), w * 4);
            Vertical(MemoryMarshal.AsBytes(top), MemoryMarshal.AsBytes(bottom), output, p & 255);
        }
    }

    private static unsafe void Horizontal(BitmapData src, int y, ReadOnlySpan<int> columns, Span<uint> result)
    {
        var row = new ReadOnlySpan<uint>((void*)(src.Scan0 + y * src.Stride), src.Width);
        const uint mask = 0x00ff00ff;
        for (int x = 0; x < columns.Length; x++)
        {
            int index = columns[x] >> 8;
            uint a = row[index], b = row[Math.Min(index + 1, row.Length - 1)];
            uint t = (uint)(columns[x] & 255);
            uint rb = (a & mask) * (256 - t) + (b & mask) * t + 0x00800080;
            uint g = (a & 0xff00) * (256 - t) + (b & 0xff00) * t + 0x8000;
            result[x] = 0xff000000 | ((rb >> 8) & mask) | ((g >> 8) & 0xff00);
        }
    }

    private static void Vertical(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, Span<byte> output, int t)
    {
        var wa = new Vector<ushort>((ushort)(256 - t));
        var wb = new Vector<ushort>((ushort)t);
        var half = new Vector<ushort>(128);
        int i = 0;
        for (; i <= output.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            Vector.Widen(new Vector<byte>(a[i..]), out var a0, out var a1);
            Vector.Widen(new Vector<byte>(b[i..]), out var b0, out var b1);
            Vector.Narrow((a0 * wa + b0 * wb + half) >> 8, (a1 * wa + b1 * wb + half) >> 8).CopyTo(output[i..]);
        }
        for (; i < output.Length; i++)
            output[i] = (byte)((a[i] * (256 - t) + b[i] * t + 128) >> 8);
    }
}
