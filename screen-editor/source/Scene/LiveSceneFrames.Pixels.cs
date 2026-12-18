using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace JungleScreen;

internal static class JungleFramePixels
{
    internal static void PrepareBitmapPixels(byte[] pixels)
    {
        // GDI+ stores RGB32 as BGRX. Keep the renderer's top-down row order.
        Span<byte> remaining = pixels;
        if (Avx2.IsSupported)
        {
            var lane = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
            var mask = Vector256.Create(lane, lane);
            Span<Vector256<byte>> blocks = MemoryMarshal.Cast<byte, Vector256<byte>>(remaining);
            foreach (ref var block in blocks)
                block = Avx2.Shuffle(block, mask);
            remaining = remaining[(blocks.Length * Vector256<byte>.Count)..];
        }
        foreach (ref uint pixel in MemoryMarshal.Cast<byte, uint>(remaining))
            pixel = (pixel & 0xff00ff00u) | ((pixel & 0xffu) << 16) | ((pixel >> 16) & 0xffu);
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
    internal static Bitmap CopyBitmap(byte[] pixels, Size size, Bitmap? reuse = null)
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
                int stride = size.Width * 4;
                if (data.Stride == stride)
                    Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
                else
                    for (int y = 0; y < size.Height; y++)
                        Marshal.Copy(pixels, y * stride, data.Scan0 + y * data.Stride, stride);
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
