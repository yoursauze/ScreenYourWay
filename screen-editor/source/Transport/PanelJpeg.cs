using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace JungleScreen;

internal sealed class PanelJpeg : IDisposable
{
    private static readonly ImageCodecInfo Codec = ImageCodecInfo.GetImageEncoders()
        .Single(item => item.FormatID == ImageFormat.Jpeg.Guid);
    private readonly MemoryStream buffer = new();
    private const int MinimumQuality = 24;

    // Work on the controller's private frame. Encode once, after mounting and wire transforms.
    internal byte[]? Encode(Bitmap frame, DisplayProfile profile, int globalRotation)
    {
        int angle = ((profile.Choice?.Rotation ?? 0) + globalRotation) % 360;
        if (angle != 0)
            frame.RotateFlip(angle switch
            {
                90 => RotateFlipType.Rotate90FlipNone,
                180 => RotateFlipType.Rotate180FlipNone,
                270 => RotateFlipType.Rotate270FlipNone,
                _ => throw new ArgumentOutOfRangeException(nameof(globalRotation))
            });

        if (frame.Size == profile.NativeSize && !profile.IsRound)
        {
            if (profile.Rotation != RotateFlipType.RotateNoneFlipNone) frame.RotateFlip(profile.Rotation);
            return Encode(frame, profile.JpegQuality, profile.MaxJpegBytes);
        }

        var target = profile.NativeSize;
        using var canvas = new Bitmap(target.Width, target.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(Color.Black);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            double x = target.Width / (double)frame.Width, y = target.Height / (double)frame.Height;
            // Fit the whole widget rectangle inside the circular glass. Fill explicitly allows clipping.
            double scale = profile.Choice?.Fill == true ? Math.Max(x, y)
                : profile.IsRound ? (Math.Min(target.Width, target.Height) - 2)
                    / Math.Sqrt((double)frame.Width * frame.Width + (double)frame.Height * frame.Height)
                : Math.Min(x, y);
            int width = Math.Max(1, (int)Math.Round(frame.Width * scale));
            int height = Math.Max(1, (int)Math.Round(frame.Height * scale));
            var destination = new Rectangle((target.Width - width) / 2, (target.Height - height) / 2, width, height);
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(frame, destination, 0, 0, frame.Width, frame.Height, GraphicsUnit.Pixel, edges);
        }
        if (profile.Rotation != RotateFlipType.RotateNoneFlipNone) canvas.RotateFlip(profile.Rotation);
        return Encode(canvas, profile.JpegQuality, profile.MaxJpegBytes);
    }

    internal byte[]? Encode(Bitmap frame, int initialQuality, int maxBytes)
    {
        int quality = Math.Clamp(initialQuality, MinimumQuality, 100);
        using var parameters = new EncoderParameters(1);
        while (true)
        {
            buffer.SetLength(0);
            using var value = new EncoderParameter(Encoder.Quality, (long)quality);
            parameters.Param[0] = value;
            try { frame.Save(buffer, Codec, parameters); }
            finally { parameters.Param[0] = null!; }
            if (buffer.Length <= maxBytes)
                return buffer.ToArray();
            if (quality == MinimumQuality)
                return null;
            quality = Math.Max(MinimumQuality, quality - 12);
        }
    }

    public void Dispose() => buffer.Dispose();
}
