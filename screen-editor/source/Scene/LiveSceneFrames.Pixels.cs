using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace JungleScreen;

internal static class JungleFramePixels
{
    // Swap R and B directly into the locked surface. G and the fourth byte pass through.
    internal static void CopyBgrx(ReadOnlySpan<uint> rgba, Span<uint> bgrx)
    {
        int i = 0;
        if (Avx2.IsSupported)
        {
            var lane = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            var mask = Vector256.Create(lane, lane);
            var source = MemoryMarshal.Cast<uint, Vector256<byte>>(rgba);
            var target = MemoryMarshal.Cast<uint, Vector256<byte>>(bgrx);
            for (int block = 0; block < source.Length; block++)
                target[block] = Avx2.Shuffle(source[block], mask);
            i = source.Length * Vector256<uint>.Count;
        }
        for (; i < rgba.Length; i++)
        {
            uint pixel = rgba[i];
            bgrx[i] = (pixel & 0xff00ff00u) | ((pixel & 0xffu) << 16) | ((pixel >> 16) & 0xffu);
        }
    }

    // GDI+ can share storage after Bitmap.Clone. A slow JPEG writer then delays
    // LockBits on the producer's recycled surface. Request write access on the
    // consumer's clone before encoding to trigger copy-on-write outside frameGate.
    internal static void DetachForEncoding(Bitmap clone)
    {
        var pixel = clone.LockBits(new Rectangle(0, 0, 1, 1), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
        clone.UnlockBits(pixel);
    }

    // Only the producer's retired surface may be reused. Readers own separate clones.
    // On success ownership moves to the caller, on failure reuse stays with its owner.
    internal static unsafe Bitmap CopyBitmap(byte[] pixels, Size size, Bitmap? reuse = null)
    {
        if (pixels.Length != checked(size.Width * size.Height * 4))
            throw new ArgumentException("Expected exactly four bytes per pixel.", nameof(pixels));
        if (reuse != null && (reuse.Size != size || reuse.PixelFormat != PixelFormat.Format32bppRgb))
            throw new ArgumentException("Expected a matching RGB32 surface.", nameof(reuse));
        var bitmap = reuse ?? new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        try
        {
            var data = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                ReadOnlySpan<uint> rgba = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
                byte* scan0 = (byte*)data.Scan0;
                if (data.Stride == size.Width * 4)
                    CopyBgrx(rgba, new Span<uint>(scan0, rgba.Length));
                else
                    // Follow the signed stride from the first logical row, leaving padding untouched.
                    for (int y = 0; y < size.Height; y++)
                        CopyBgrx(rgba.Slice(y * size.Width, size.Width),
                            new Span<uint>(scan0 + (nint)y * data.Stride, size.Width));
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }
        catch
        {
            if (reuse == null)
                bitmap.Dispose();
            throw;
        }
    }
}
