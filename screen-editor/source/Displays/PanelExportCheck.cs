#if STUDIO_CHECK
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Threading;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckPanelExport(string dir)
    {
        // Run under a real WPF synchronization context before the demo starts.
        var dispatcher = Dispatcher.CurrentDispatcher;
        var loop = new DispatcherFrame();
        var work = dispatcher.InvokeAsync(() => CheckPanelFilesAsync(dir, dispatcher))
            .Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(30));
        _ = work.ContinueWith(_ => loop.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(loop);
        work.GetAwaiter().GetResult();
    }

    private static async Task CheckPanelFilesAsync(string dir, Dispatcher dispatcher)
    {
        string folder = Directory.CreateDirectory(Path.Combine(dir, "panel-export-" + Guid.NewGuid().ToString("N"))).FullName;
        string png = Path.Combine(folder, "panel.png"), gif = Path.Combine(folder, "panel.gif");
        var still = new DisplayProfile("PNG", null, new(480, 1280), RotateFlipType.RotateNoneFlipNone, 10, 0, 0);
        var animated = still with { Name = "GIF", NativeSize = new(800, 800) };
        int reads = 0;
        Bitmap? image = null;
        Bitmap? StillFrame(DisplayProfile profile)
        {
            dispatcher.VerifyAccess();
            if (profile != still || File.Exists(png)) throw new InvalidOperationException("Неверный запрос PNG.");
            if (++reads < 3) return null;
            image = new Bitmap(480, 1280);
            using var g = Graphics.FromImage(image);
            g.Clear(Color.MidnightBlue);
            g.FillEllipse(Brushes.Coral, 40, 440, 400, 400);
            return image;
        }

        // The live-scene check pumps the dispatcher before Application.Run,
        // when there need not be a synchronization context on the UI thread.
        var context = SynchronizationContext.Current;
        Task snapshot;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            snapshot = PanelExport.SaveAsync(png, still, StillFrame, CancellationToken.None);
        }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        await snapshot;
        using (var saved = new Bitmap(png))
            Check(reads == 3 && Disposed(image!) && saved.RawFormat.Guid == ImageFormat.Png.Guid &&
                saved.Size == still.NativeSize && saved.GetPixel(240, 640).ToArgb() == Color.Coral.ToArgb(),
                "Экспорт PNG · ожидание двух пропусков, один кадр 480 × 1280 и исходные цвета");

        var frames = new List<Bitmap>();
        var times = new List<long>();
        bool ready = false;
        var clock = Stopwatch.StartNew();
        Bitmap? Next(DisplayProfile profile)
        {
            dispatcher.VerifyAccess();
            if (profile != animated || File.Exists(gif)) throw new InvalidOperationException("Неверный запрос GIF.");
            // Each frame needs a dispatcher turn to become available. A blocking
            // retry loop would starve this callback and hit the capture timeout.
            if (!ready)
            {
                _ = dispatcher.InvokeAsync(() => ready = true);
                return null;
            }
            ready = false;
            times.Add(clock.ElapsedMilliseconds);
            int x = frames.Count * 40;
            var frame = new Bitmap(800, 800, PixelFormat.Format32bppRgb);
            frames.Add(frame);
            using var g = Graphics.FromImage(frame);
            var area = new Rectangle(0, 0, 800, 800);
            using var sky = new LinearGradientBrush(area, Color.MidnightBlue, Color.Teal, 90f);
            g.FillRectangle(sky, area);
            g.FillEllipse(Brushes.White, x + 2, 382, 36, 36);
            return frame;
        }
        await PanelExport.SaveAsync(gif, animated, Next, CancellationToken.None);
        Check(frames.Count == 20 && frames.All(Disposed) && times[^1] - times[0] >= 1750,
            "Экспорт GIF · 20 живых кадров, освобождение Bitmap и работа диспетчера во время записи");

        // Decode using GDI+, independently of the WPF encoder.
        using (var saved = new Bitmap(gif))
        {
            var delays = saved.GetPropertyItem(0x5100)?.Value;
            var loop = saved.GetPropertyItem(0x5101)?.Value;
            Check(saved.Size == animated.NativeSize && saved.GetFrameCount(FrameDimension.Time) == 20 &&
                delays is { Length: 80 } && Enumerable.Range(0, 20).All(i => BitConverter.ToInt32(delays, 4 * i) == 10) &&
                loop is [0, 0], "Экспорт GIF · 800 × 800, 20 задержек по 100 мс, бесконечный повтор");
            for (int i = 0; i < 20; i++)
            {
                saved.SelectActiveFrame(FrameDimension.Time, i);
                for (int j = 0; j < 20; j++)
                    if ((saved.GetPixel(20 + j * 40, 400).R > 200) != (j == i))
                        throw new InvalidDataException($"GIF · неверная позиция метки на кадре {i + 1}.");
            }
            Check(true, "Экспорт GIF · декодированы все 20 разных кадров в исходном порядке");
        }

        static bool Disposed(Bitmap bitmap)
        {
            try { _ = bitmap.Width; return false; }
            catch (ArgumentException) { return true; }
            catch (ObjectDisposedException) { return true; }
        }

        static async Task<bool> Fails<T>(Task task) where T : Exception
        {
            try { await task; return false; }
            catch (T) { return true; }
        }
        static Bitmap? Unexpected(DisplayProfile _) => throw new InvalidOperationException("Лишний запрос кадра.");
        var small = still with { NativeSize = new(160, 160) };
        string other = Path.Combine(folder, "other.GIF");
        var before = File.ReadAllBytes(png);
        Check(await Fails<IOException>(PanelExport.SaveAsync(png, still, Unexpected, default)) &&
            before.SequenceEqual(File.ReadAllBytes(png)), "Экспорт · существующий файл не изменён");
        Check(await Fails<ArgumentException>(PanelExport.SaveAsync(other + ".jpg", small, Unexpected, default)) &&
            await Fails<ArgumentOutOfRangeException>(PanelExport.SaveAsync(other, still, Unexpected, default)) &&
            await Fails<ArgumentOutOfRangeException>(PanelExport.SaveAsync(other + ".PNG",
                still with { NativeSize = new(1281, 200) }, Unexpected, default)),
            "Экспорт · отказ до съёмки для неизвестного формата и превышения размеров PNG и GIF");
        using (var stop = new CancellationTokenSource())
        {
            Bitmap? Cancel(DisplayProfile _)
            {
                stop.Cancel();
                return image = new Bitmap(160, 160);
            }
            Check(await Fails<OperationCanceledException>(PanelExport.SaveAsync(other, small, Cancel, stop.Token)) &&
                Disposed(image!) && !File.Exists(other) &&
                await Fails<OperationCanceledException>(PanelExport.SaveAsync(png, still, Unexpected, stop.Token)) &&
                before.SequenceEqual(File.ReadAllBytes(png)), "Экспорт · отмена после захвата и до начала записи");
        }
        using (var stop = new CancellationTokenSource())
        {
            int calls = 0;
            Bitmap? Interrupt(DisplayProfile profile)
            {
                if (++calls == 1) return image = new Bitmap(160, 160);
                _ = dispatcher.InvokeAsync(stop.Cancel);
                return null;
            }
            Check(await Fails<OperationCanceledException>(PanelExport.SaveAsync(other, small, Interrupt, stop.Token)) &&
                calls == 2 && Disposed(image!) && !File.Exists(other),
                "Экспорт · отмена из диспетчера при ожидании второго кадра GIF");
        }
        int attempts = 0;
        Bitmap? Broken(DisplayProfile _) => ++attempts == 1 ? new Bitmap(160, 160) : throw new IOException("Сбой кадра.");
        Check(await Fails<IOException>(PanelExport.SaveAsync(other, small, Broken, default)) && attempts == 2 &&
            await Fails<InvalidDataException>(PanelExport.SaveAsync(other, small, _ => image = new Bitmap(159, 160), default)) &&
            Disposed(image!) && !File.Exists(other), "Экспорт · ошибка источника и неверный размер без частичного GIF");
        int retries = 0;
        Check(await Fails<TimeoutException>(PanelExport.SaveAsync(other, small, _ => { retries++; return null; }, default)) &&
            retries > 1 && !File.Exists(other), "Экспорт · ограниченное ожидание отсутствующего кадра");

        string conflict = Path.Combine(folder, "conflict.PNG");
        Bitmap? Compete(DisplayProfile _)
        {
            using var winner = new FileStream(conflict, FileMode.CreateNew);
            winner.Write(before);
            return new Bitmap(160, 160);
        }
        Check(await Fails<IOException>(PanelExport.SaveAsync(conflict, small, Compete, default)) &&
            before.SequenceEqual(File.ReadAllBytes(conflict)) && Directory.GetFileSystemEntries(folder).Length == 3,
            "Экспорт · файл, появившийся во время съёмки, сохранён, временных файлов нет");
    }
}
#endif
