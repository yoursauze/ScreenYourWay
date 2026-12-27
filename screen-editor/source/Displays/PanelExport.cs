using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PixelFormats = System.Windows.Media.PixelFormats;

namespace JungleScreen;

internal static class PanelExport
{
    private const int GifFrames = 20;
    private const byte DelayCentiseconds = 10;
    private const int IntervalMs = DelayCentiseconds * 10;

    internal static async Task SaveAsync(string path, DisplayProfile profile,
        Func<DisplayProfile, Bitmap?> take, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(take);
        path = Path.GetFullPath(path);
        bool gif = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => false,
            ".gif" => true,
            _ => throw new ArgumentException("Выберите формат PNG или GIF.", nameof(path))
        };
        int limit = gif ? 800 : 1280;
        var size = profile.WireSize;
        if (size.Width < 1 || size.Height < 1 || size.Width > limit || size.Height > limit)
            throw new ArgumentOutOfRangeException(nameof(profile), $"Размер кадра должен быть в пределах {limit} × {limit}.");
        // A WPF dispatcher can be running without a SynchronizationContext,
        // e.g. when hosting the scene before Application.Run.
        var caller = Dispatcher.FromThread(Thread.CurrentThread);
        if (await Task.Run(() => File.Exists(path) || Directory.Exists(path), token))
            throw new IOException("Такое имя уже занято. Выберите новое имя файла.");

        // Only encoded data survives between samples.
        using var encoded = new MemoryStream();
        var clock = Stopwatch.StartNew();
        long due = 0;
        for (int i = 0; i < (gif ? GifFrames : 1); i++)
        {
            long wait = due - clock.ElapsedMilliseconds;
            if (wait > 0) await Task.Delay((int)wait, token);
            using var frame = await TakeAsync(caller, profile, take, token);
            if (frame.Size != size)
                throw new InvalidDataException("Размер кадра не совпадает с разрешением экрана.");

            // Count encoding time towards the interval. After a stall, resume
            // sampling live frames without a burst of catch-up requests.
            if (i == 0 || clock.ElapsedMilliseconds - due >= IntervalMs) due = clock.ElapsedMilliseconds;
            due += IntervalMs;
            await Task.Run(() =>
            {
                if (gif) AppendGifFrame(encoded, frame);
                else frame.Save(encoded, ImageFormat.Png);
            }, token);
        }
        await Task.Run(() =>
        {
            if (gif) encoded.WriteByte(0x3b);
            SaveNew(path, encoded, token);
        }, token);
    }

    private static async Task<Bitmap> TakeAsync(Dispatcher? caller, DisplayProfile profile,
        Func<DisplayProfile, Bitmap?> take, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (clock.ElapsedMilliseconds >= 3000)
                throw new TimeoutException("Редактор не успел подготовить кадр для экспорта.");
            var frame = caller != null && !caller.CheckAccess()
                ? await caller.InvokeAsync(() => take(profile), DispatcherPriority.Normal, token)
                : take(profile);
            if (frame != null) return frame;
            await Task.Delay(16, token);
        }
    }

    private static void AppendGifFrame(Stream output, Bitmap frame)
    {
        // WPF's GIF encoder handles palette selection and LZW, but does not
        // preserve animation metadata. Encode one opaque, full-size image at a time.
        using var single = new MemoryStream();
        var data = frame.LockBits(new Rectangle(Point.Empty, frame.Size), ImageLockMode.ReadOnly,
            PixelFormat.Format32bppRgb);
        try
        {
            var pixels = BitmapSource.Create(data.Width, data.Height, 96, 96, PixelFormats.Bgr32, null,
                data.Scan0, checked(data.Stride * data.Height), data.Stride);
            var encoder = new GifBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(pixels));
            encoder.Save(single);
        }
        finally { frame.UnlockBits(data); }

        // Expect the Windows encoder's 13-byte header without a global palette,
        // then an image descriptor with its own local palette and a GIF trailer.
        var bytes = single.GetBuffer().AsSpan(0, (int)single.Length);
        if (bytes.Length < 25 || !bytes.StartsWith("GIF"u8) || (bytes[10] & 0x80) != 0 ||
            bytes[13] != 0x2c || (bytes[22] & 0x80) == 0 || bytes[^1] != 0x3b)
            throw new InvalidDataException("Кодировщик вернул неожиданный формат кадра GIF.");
        if (output.Position == 0)
        {
            output.Write("GIF89a"u8);
            output.Write(bytes[6..13]);
            output.Write([0x21, 0xff, 11]);
            output.Write("NETSCAPE2.0"u8);
            output.Write([3, 1, 0, 0, 0]); // zero iterations means loop forever
        }
        output.Write([0x21, 0xf9, 4, 4, DelayCentiseconds, 0, 0, 0]);
        output.Write(bytes[13..^1]);
    }

    private static void SaveNew(string path, MemoryStream encoded, CancellationToken token)
    {
        // CreateNew must succeed before we own the temporary name. Only a
        // same-directory, non-replacing rename makes the completed file visible.
        string temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (file)
            {
                encoded.WriteTo(file);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: false);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
