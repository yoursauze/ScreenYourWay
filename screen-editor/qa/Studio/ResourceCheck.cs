using System.Diagnostics;
using System.Drawing;
using System.Text.Json;

namespace JungleScreen;

// One process per scenario. Real GL scene and widget painting, no USB discovery,
// sensor providers, user profiles or visible desktop. The web sink measures encoding
// and submission, not the browser, and the synthetic USB sink validates each JPEG.
internal static partial class StudioCheck
{
    private sealed class OfflineWeather : System.Net.Http.HttpMessageHandler
    {
        internal int Calls;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
        }
    }

    private static void CheckUpscale()
    {
        const System.Drawing.Imaging.PixelFormat format = System.Drawing.Imaging.PixelFormat.Format32bppRgb;
        using var source = new Bitmap(11, 9, format);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                source.SetPixel(x, y, Color.FromArgb(25 * x, 30 * y, 250 - 25 * x));
        using var output = new Bitmap(1001, 513, format);
        var crop = new RectangleF(0.25f, 0, 10.75f, 9);
        if (!System.Numerics.Vector.IsHardwareAccelerated) return;
        Check(SceneUpscale.TryDraw(output, source, crop), "Масштабирование · нечётная ширина и дробная обрезка");
        foreach (int y in new[] { 0, 42, 155, 257, 480, 512 })
        foreach (int x in new[] { 0, 1, 273, 640, 998, 999, 1000 })
        {
            double u = Math.Clamp(crop.X + (x + .5) * crop.Width / output.Width - .5, 0, 10);
            double v = Math.Clamp((y + .5) * crop.Height / output.Height - .5, 0, 8);
            var pixel = output.GetPixel(x, y);
            if (Math.Abs(pixel.R - 25 * u) > 1 || Math.Abs(pixel.B - (250 - 25 * u)) > 1 ||
                Math.Abs(pixel.G - 30 * v) > 1) throw new InvalidDataException($"Upscale: {x},{y}");
        }
        Check(!SceneUpscale.TryDraw(source, output, new RectangleF(0, 0, output.Width, output.Height)),
            "Масштабирование · цветовые каналы и границы, штатное уменьшение");
    }

    private static void CheckDataAccess()
    {
        CheckUpscale();
        var rgba = new byte[17 * 4];
        for (int i = 0; i < rgba.Length; i++) rgba[i] = (byte)(i * 3);
        using var bitmap = JungleFramePixels.CopyBitmap(rgba, new Size(17, 1));
        for (int x = 0; x < 17; x++)
        {
            var color = bitmap.GetPixel(x, 0);
            if (color.R != 12 * x || color.G != 12 * x + 3 || color.B != 12 * x + 6 || rgba[x * 4] != 12 * x)
                throw new InvalidDataException("Pixel channel mismatch");
        }
        Check(true, "RGBA → BGRX · SIMD и хвост, исходный буфер не изменён");
        var widget = new StudioWidget("m", "music", 0, 0, 320, 160);
        var cache = new AdaptiveCanvas.LayoutCache();
        StudioWidget[] cards = [widget];
        var first = cache.Get(new(480, 480), false, cards);
        Check(first == cache.Get(new(480, 480), false, cards) &&
            first != cache.Get(new(480, 480), false, [widget with { ShowCover = false }]) &&
            cache.Get(new(480, 480), true, cards) != cache.Get(new(640, 480), true, cards),
            "Авто · повторное использование сетки, сброс при правке и смене размера");
        Check(StudioMusic.Required(false, []) == MusicAccess.Off &&
            StudioMusic.Required(true, []) == MusicAccess.Playback &&
            StudioMusic.Required(true, [widget with { ShowCover = false }]) == MusicAccess.Text &&
            StudioMusic.Required(false, [widget]) == MusicAccess.Artwork, "Музыка · доступ зависит от раскладки и триггера");
        int reads = 0;
        var active = new MusicCandidate(new object(), true,
            _ => { reads++; return Task.FromResult<MusicTrack?>(new("Sample", "")); },
            () => { reads++; return default; });
        var selection = new MusicSelection();
        var status = selection.ReadAsync([active], default, MusicAccess.Playback).GetAwaiter().GetResult();
        Check(status.Status == MusicStatus.Playing && status.Track == null && reads == 0,
            "Музыкальный триггер без чтения метаданных и времени");
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            var track = WindowsMusicReader.BuildTrackAsync("Sample", "", "", () => { reads++; return null; },
                default, artwork: false).GetAwaiter().GetResult();
            Check(track?.Title == "Sample" && reads == 0, "Скрытая обложка не запрашивается");
        }
        var original = new SceneOptions { Weather = "auto", Latitude = 1, Longitude = 2 };
        var clean = JsonSerializer.Deserialize<SceneOptions>(JsonSerializer.Serialize(original.WithoutLocation()))!.Normalize();
        using var handler = new OfflineWeather();
        using var provider = new JungleWeatherProvider(handler);
        provider.Read(clean, DateTimeOffset.UtcNow, 1);
        provider.Read(clean, DateTimeOffset.UtcNow, 1000);
        Check(clean.Weather == "clear" && clean.Latitude == null && clean.Longitude == null && handler.Calls == 0 &&
            (original with { Weather = "rain" }).WithoutLocation().Weather == "rain",
            "Удаление координат сохраняет локальную погоду без запросов после перезапуска");
    }

    internal static int Measure(string mode, int seconds)
    {
        int split=mode.IndexOf('-');
        var preset=split>0 ? Scenes.Library.Catalog.FirstOrDefault(e=>string.Equals(e.File,mode[..split],StringComparison.OrdinalIgnoreCase)) : null;
        bool custom = mode.StartsWith("3d-", StringComparison.Ordinal);
        bool rig = mode.StartsWith("rig-", StringComparison.Ordinal);
        if (preset!=null) { custom=true; mode=mode[(split+1)..]; }
        else if (rig) { custom = true; mode = mode[4..]; }
        else if (custom) mode = mode[3..];
        if (seconds is < 5 or > 600 ||
            mode is not ("paused" or "preview" or "monitor" or "stress" or "web" or "flow" or "v4" or "cougar" or "corsair" or "deck" or "deck-xl" or "pm128"))
            return 2;
        using var process = Process.GetCurrentProcess();
        using var ready = new AutoResetEvent(false);
        var editor = new JungleController(new SceneOptions { Effect = "off", Fps = 30 });
        int published = 0;
        void Notify() { Interlocked.Increment(ref published); ready.Set(); }
        editor.Frames.Published += Notify;
        try
        {
            if (!ready.WaitOne(TimeSpan.FromSeconds(15))) throw new TimeoutException("Scene startup");
            if (custom) editor.SetCustom(new(rig ? Scenes.Checks.RigScene(null) : Scenes.Scene.Read(preset?.Path ?? Scenes.Program.Tide), false, true, true));
            var choice = new DisplayChoice(new string('F', 64));
            DisplayProfile? usb = mode switch
            {
                "cougar" => CougarDevice.Panel,
                "v4" => InterstellarV4Device.Panel,
                "corsair" => UsbPanelCatalog.Corsair.Panel,
                "deck" => UsbPanelCatalog.DeckPlus.Panel,
                "deck-xl" => UsbPanelCatalog.DeckPlusXL.Panel,
                "pm128" => Pm128Panel.Display,
                "flow" => new("Flow", null, new(960, 480), RotateFlipType.RotateNoneFlipNone, 30, 60000, 78),
                _ => null
            };
            if (usb != null)
                editor.ConnectUsbAsync(new TestSink(usb with { Choice = choice })).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            editor.SetPreviewMinimized(mode == "paused" || usb != null);
            if (mode == "stress")
            {
                var layout = StudioLayout.DemoWork();
                foreach (string kind in new[] { "weather", "fps", "freq", "load", "text" })
                    layout = layout with { Widgets = [..layout.Widgets, StudioCatalog.Create(kind, layout)] };
                var loaded = layout with { Widgets = [..layout.Widgets, ..layout.Widgets.Select(w =>
                    w with { Id = w.Id + "2", Opacity = 75, ShowCover = w.Kind != "music" })] };
                if (loaded.Widgets.Length != 16 || !editor.EditLayout(_ => loaded))
                    throw new InvalidOperationException("Stress layout");
            }
            using var monitor = mode is "monitor" or "stress"
                ? new MonitorOutput(new("Test", false, new(1920, 0, 1920, 1080)), choice.Key, choice,
                    editor.OutputFrame, editor.TakeMonitorFrame, editor.ForgetMonitorFrame)
                : null;
            using var server = mode == "web" ? new LocalScene() : null;
            var browser = new DisplayProfile("Windows", null, new(480, 480), RotateFlipType.RotateNoneFlipNone,
                30, 0, 0, true) { Choice = choice };
            var preview = mode == "preview" ? MonitorOutput.NewBuffer(JungleSceneService.NativeSize) : null;
            long shown = 0, known = 0;
            void RunFor(int duration)
            {
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed.TotalSeconds < duration)
                {
                    if (editor.SceneFailure is { } error) throw error;
                    if (editor.OutputFailure is { } outputError) throw outputError;
                    if (server?.Failed == true) throw new IOException("Local scene stopped");
                    if (!ready.WaitOne(100)) continue;
                    if (preview != null)
                    {
                        using var bitmap = editor.CopyLatest(known, out long frame);
                        if (bitmap != null && MonitorOutput.WriteFrame(preview, bitmap)) { known = frame; shown++; }
                    }
                    if (monitor?.Tick() == true) shown++;
                    if (server != null && editor.TakeLiveFrame(browser, server) is { } image)
                    {
                        if (server.TrySubmit(image)) shown++;
                        else image.Dispose();
                    }
                    if (preview != null || monitor != null) Pump();
                }
            }
            RunFor(3);
            long Outputs() => usb != null ? editor.Delivered : shown;
            long count = Outputs(), bytes = GC.GetTotalAllocatedBytes(true);
            int start = Volatile.Read(ref published), gen0 = GC.CollectionCount(0), gen2 = GC.CollectionCount(2);
            process.Refresh();
            long initial = process.PrivateMemorySize64;
            var cpu = process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            RunFor(seconds);
            double dt = clock.Elapsed.TotalSeconds;
            process.Refresh();
            double cores = (process.TotalProcessorTime - cpu).TotalSeconds / dt;
            long frames = Volatile.Read(ref published) - start, output = Outputs() - count;
            const double mib = 1024 * 1024;
            Console.WriteLine("MEASURE " + JsonSerializer.Serialize(new
            {
                mode, custom, rig, preset=preset?.File, seconds = Math.Round(dt, 2), cpuPercent = Math.Round(100 * cores / Environment.ProcessorCount, 3),
                cpuMsPerSec = Math.Round(1000 * cores, 1), renderFps = Math.Round(frames / dt, 2),
                outputPerSec = Math.Round(output / dt, 2), privateMiB = Math.Round(process.PrivateMemorySize64 / mib, 1),
                privateDeltaMiB = Math.Round((process.PrivateMemorySize64 - initial) / mib, 1),
                workingMiB = Math.Round(process.WorkingSet64 / mib, 1), peakMiB = Math.Round(process.PeakWorkingSet64 / mib, 1),
                allocKiBPerSec = Math.Round((GC.GetTotalAllocatedBytes(true) - bytes) / 1024.0 / dt, 1),
                gen0 = GC.CollectionCount(0) - gen0, gen2 = GC.CollectionCount(2) - gen2, handles = process.HandleCount
            }));
            if (custom && (editor.CustomFailed || editor.Custom == null)) return 1;
            return (mode == "paused" ? frames == 0 : output > 0) ? 0 : 1;
        }
        finally
        {
            editor.Frames.Published -= Notify;
            editor.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
        }
    }
}
