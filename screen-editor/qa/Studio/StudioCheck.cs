using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace JungleScreen;

internal static class StudioCheck
{
    private static readonly List<string> checks = new();
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        Console.WriteLine("OK " + description);
        checks.Add(description);
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static Bitmap WaitFrame(JungleController controller, int count = 3)
    {
        long before = 0;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(18))
        {
            Pump();
            var image = controller.OutputFrame(before, out long frame);
            if (image != null)
            {
                if (--count == 0) return image;
                image.Dispose();
                before = frame;
            }
            Thread.Sleep(20);
        }
        throw new TimeoutException(controller.SceneStatus);
    }

    private static void Capture(JungleController controller, string dir, string name)
    {
        using var bitmap = WaitFrame(controller);
        Check(bitmap.Size == new System.Drawing.Size(960, 480), name + " · 960×480");
        using var jpeg = new PanelJpeg();
        var profile = new DisplayProfile("Jungle Leopard", null, bitmap.Size, RotateFlipType.RotateNoneFlipNone, 30, 60000, 78);
        byte[] bytes = jpeg.Encode(bitmap, profile, 0) ?? throw new Exception("Превышен размер кадра");
        JpegFrame.Validate(bytes, profile);
        JungleLeopardProtocol.Pack(bytes, new byte[bytes.Length + 6]);
        File.WriteAllBytes(Path.Combine(dir, name + ".jpg"), bytes);
        bitmap.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
        Check(bytes.Length <= 60000, name + " · JPEG и пакет Jungle");
    }

    private sealed class TestSink(DisplayProfile profile) : IUsbSource, IDisplayDevice
    {
        public DisplayProfile Profile { get; } = profile;
        internal volatile byte[]? Last;
        internal long FirstAt;
        internal long ThirdAt;
        internal int Sent;
        internal bool Disposed;
        internal Func<bool>? RequestReplay;
        internal int Replays;
        public bool RepeatsLastFrame => RequestReplay is not null;
        public bool NeedsKeepAlive => RequestReplay?.Invoke() ?? false;
        public Task KeepAliveAsync(CancellationToken token)
        {
            Interlocked.Increment(ref Replays);
            return Task.CompletedTask;
        }
        public Task<IDisplayDevice> ConnectAsync(CancellationToken token) => Task.FromResult<IDisplayDevice>(this);
        public Task SendAsync(byte[] jpeg, CancellationToken token)
        {
            JpegFrame.Validate(jpeg, Profile);
            if (Sent == 0) FirstAt = Stopwatch.GetTimestamp();
            if (Sent == 2) ThirdAt = Stopwatch.GetTimestamp();
            Last = jpeg;
            Interlocked.Increment(ref Sent);
            return Task.CompletedTask;
        }
        public void Dispose() => Disposed = true;
    }

    private static void CheckTerminalFailure(JungleController controller)
    {
        controller.SimulateProcess(null);
        controller.SetPreviewMinimized(false);
        var doc = controller.Document;
        Check(controller.TryApply(doc with { Mode="work", Triggers=[
            new("fatal","app","mode","game",ProcessName:"fatal.exe")] }, doc.Revision,false,out _),
            "Временное правило для проверки остановки рендера");
        var sink = new TestSink(new DisplayProfile("PM128",null,new(480,1280),
            RotateFlipType.Rotate270FlipNone,22,256*1024,68));
        int requests = 0;
        int changedRotation = controller.Options.Rotation == 0 ? 180 : 0;
        sink.RequestReplay = () => {
            if (requests >= 2 || sink.Sent < 2 + requests * 2) return false;
            if (++requests == 1 && !controller.EditLayout(l => l.WithValue("waterLevel",.37)))
                throw new InvalidOperationException("test edit failed");
            if (requests == 2) controller.ApplyOptions(controller.Options with { Rotation = changedRotation });
            return true;
        };
        void Crash()
        {
            if (controller.ActiveMode == "game") throw new InvalidOperationException("test renderer failure");
        }
        controller.ConnectUsbAsync(sink).WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
        Check(SpinWait.SpinUntil(() => controller.Delivered >= 6, 5000) && requests == 2 && sink.Replays == 0,
            "PM128 не повторяет старый кадр при смене раскладки и поворота");
        controller.DocumentChanged += Crash;
        try
        {
            controller.SimulateProcess("fatal");
            Check(SpinWait.SpinUntil(() => controller.SceneFailure != null && !controller.HasUsbSession, 5000)
                && ReferenceEquals(controller.SceneFailure,controller.OutputFailure) && sink.Disposed &&
                controller.SceneFailure?.GetBaseException().Message == "test renderer failure",
                "При остановке рендера USB освобождён и причина сохранена");
        }
        finally { controller.DocumentChanged -= Crash; }
    }

    // Verify the exact encoded payload that reaches the virtual USB endpoint.
    private static bool PacketMatches(DisplayProfile profile, byte[] jpeg)
    {
        if (profile.Name != "PM128")
        {
            var packet = new byte[jpeg.Length + 6];
            JungleLeopardProtocol.Pack(jpeg, packet);
            int sum = 0;
            foreach (byte value in packet.AsSpan(0, packet.Length - 2)) sum += value;
            return BinaryPrimitives.ReadInt32LittleEndian(packet) == jpeg.Length &&
                packet.AsSpan(4, jpeg.Length).SequenceEqual(jpeg) &&
                BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(packet.Length - 2)) == (sum & 0xffff);
        }

        var reports = new byte[ThermalrightPm128Protocol.PackedLength(jpeg.Length)];
        ThermalrightPm128Protocol.Pack(jpeg, reports);
        // Every report starts with a zero report ID. The first 20 payload bytes are the header.
        if (reports.Length != (20 + jpeg.Length + 511) / 512 * 513 ||
            BinaryPrimitives.ReadUInt16LittleEndian(reports.AsSpan(9)) != 1280 ||
            BinaryPrimitives.ReadUInt16LittleEndian(reports.AsSpan(11)) != 480 ||
            BinaryPrimitives.ReadInt32LittleEndian(reports.AsSpan(17)) != jpeg.Length) return false;
        int read = 0;
        for (int i = 0; i < reports.Length; i += 513)
        {
            int start = i == 0 ? 21 : 1;
            int take = Math.Min(513 - start, jpeg.Length - read);
            if (reports[i] != 0 || !reports.AsSpan(i + start, take).SequenceEqual(jpeg.AsSpan(read, take))) return false;
            read += take;
        }
        return read == jpeg.Length;
    }

    // Match bright glyphs against their dark plate after JPEG decoding. The independently
    // specified rectangles also catch misplaced cards and an incorrect wire rotation.
    private static double PlateContrast(Bitmap image, Rectangle area, bool fps)
    {
        using var sample = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
        var tile = new Rectangle(System.Drawing.Point.Empty, area.Size);
        if (fps)
        {
            using var game = new GameWidget();
            game.Draw(sample, tile, new("Counter-Strike 2", GameSignal.Demo, 144));
        }
        else
        {
            using var music = new StudioMusic(true);
            music.SetEnabled(true);
            music.Draw(sample, tile);
        }
        int bright = 0, dark = 0;
        double letters = 0, plate = 0;
        for (int y = 0; y < area.Height; y++)
        for (int x = 0; x < area.Width; x++)
        {
            var mask = sample.GetPixel(x, y);
            if (mask.A < 180) continue;
            var pixel = image.GetPixel(area.X + x, area.Y + y);
            double luma = (pixel.R + 2 * pixel.G + pixel.B) / 4d;
            if (mask.R > 175 && mask.G > 175 && mask.B > 175) { letters += luma; bright++; }
            if (mask.R < 70 && mask.G < 70 && mask.B < 70) { plate += luma; dark++; }
        }
        if (bright < 40 || dark < 200) throw new InvalidDataException("Пустой образец виджета.");
        return letters / bright - plate / dark;
    }

    private static void CheckPhase(JungleController controller, StudioDocument saved, TestSink device,
        string dir, string phase)
    {
        var profile = device.Profile;
        string name = profile.Name + "-" + phase;
        bool gaming = phase == "game";
        controller.SimulateProcess(gaming ? "cs2" : null);
        var timer = Stopwatch.StartNew();
        bool Ready() => controller.ActiveMode == (gaming ? "game" : "work") &&
            controller.ActiveTriggers.Length == (gaming ? 1 : 0) && controller.ActiveActions.Length == (gaming ? 3 : 0);
        void Wait(Func<bool> done)
        {
            while (!done())
            {
                if (controller.OutputFailure != null || timer.Elapsed > TimeSpan.FromSeconds(8))
                    throw new InvalidOperationException($"{name} · {controller.UsbStatus} · {controller.SceneStatus}", controller.OutputFailure);
                Thread.Sleep(10);
            }
        }
        Wait(Ready);
        long start = controller.Delivered;
        Wait(() => controller.Delivered >= start + 3);
        var jpeg = device.Last ?? throw new InvalidDataException(name);
        var layout = controller.Layout;
        Check(Ready() && ReferenceEquals(saved, controller.Document) && saved.Mode == "work" &&
            (gaming ? layout.Value("waterLevel", -1) == .8 && layout.Widgets.Select(w => w.Kind).Order().SequenceEqual(["cpu","fps"]) :
                ReferenceEquals(layout, saved.Work)), name + " · раскладка и триггер без изменения профиля");
        Check(PacketMatches(profile, jpeg), $"{name} · три новых кадра, JPEG {jpeg.Length}/{profile.MaxJpegBytes} байт, пакет проверен");
        File.WriteAllBytes(Path.Combine(dir, name + ".wire.jpg"), jpeg);
        using var input = new MemoryStream(jpeg, writable:false);
        using var photo = new Bitmap(input);
        if (profile.Name == "PM128") photo.RotateFlip(RotateFlipType.Rotate90FlipNone);
        using var visible = new Bitmap(photo.Width, photo.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(visible))
        {
            using var circle = new System.Drawing.Drawing2D.GraphicsPath();
            if (profile.IsRound)
            {
                circle.AddEllipse(0, 0, photo.Width, photo.Height);
                graphics.SetClip(circle);
            }
            graphics.DrawImageUnscaled(photo, 0, 0);
        }
        visible.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
        Check(visible.Size == profile.NativeSize && visible.GetPixel(visible.Width / 2, 32).GetBrightness() > .015 &&
            visible.GetPixel(visible.Width / 2, visible.Height - 32).GetBrightness() > .015 &&
            (!profile.IsRound || visible.GetPixel(0, 0).A == 0), name + " · видимая область и ориентация");
        var (musicBox, fpsBox) = profile.Name switch
        {
            "V4" => (new Rectangle(57,236,246,62), new Rectangle(57,87,246,54)),
            "PM128" => (new Rectangle(24,879,432,126), new Rectangle(24,825,432,110)),
            _ => (new Rectangle(36,336,368,116), new Rectangle(24,24,315,92))
        };
        double music = PlateContrast(visible, musicBox, false), fps = PlateContrast(visible, fpsBox, true);
        Check(gaming ? fps > 90 && music < 60 : music > 90 && fps < 60,
            $"{name} · контраст плеера {music:F1}, FPS {fps:F1} после JPEG");
    }

    private static void CheckOutputs(JungleController controller, string dir)
    {
        using var source = WaitFrame(controller);
        var initial = controller.Document;
        var trigger = new StudioTrigger("cs2", "app", "hide", "load", ProcessName:"cs2.exe",
            AdditionalActions:[new("layer","waterLevel",80), new("mode","game")]);
        Check(controller.IsDemo && controller.TryApply(initial with { Triggers = [trigger] }, initial.Revision, false, out _),
            "Одно демо-правило CS2 с тремя действиями для виртуальных панелей");
        var saved = controller.Document;
        controller.SetPreviewMinimized(true);
        foreach (var profile in new DisplayProfile[] {
            new("Flow", null, new(960,480), RotateFlipType.RotateNoneFlipNone, 30, 60000, 78),
            new("V4", "3.2", new(360,360), RotateFlipType.RotateNoneFlipNone, 4, 80000, 82, IsRound:true),
            new("PM128", null, new(480,1280), RotateFlipType.Rotate270FlipNone, 22, 256*1024, 68) })
        {
            var choice = new DisplayChoice(new string('A', 64));
            var device = new TestSink(profile with { Choice = choice });
            Check(!AdaptiveCanvas.Supports(profile with { Choice = choice with { Adaptive = false } })
                && !AdaptiveCanvas.Supports(profile with { Choice = choice with { Fill = true } }),
                profile.Name + " · ручное вписывание и заполнение сохранены");
            controller.ConnectUsbAsync(device).WaitAsync(TimeSpan.FromSeconds(4)).GetAwaiter().GetResult();
            try
            {
                foreach (var phase in new[] { "work", "game", "return" })
                    CheckPhase(controller, saved, device, dir, phase);
            }
            finally
            {
                controller.DisconnectUsbAsync().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            }
            Check(controller.OutputFailure == null && device.Sent >= 9 && device.Disposed && !controller.HasUsbSession,
                profile.Name + " · виртуальная панель, три состояния при скрытом окне и закрытие");
            if (profile.RecommendedFps == 4)
                Check(Stopwatch.GetElapsedTime(device.FirstAt, device.ThirdAt).TotalSeconds >= .40,
                    "V4 · частота соответствует ограничению профиля");
            File.WriteAllBytes(Path.Combine(dir, profile.Name + "-wire.jpg"), device.Last!);
            if (AdaptiveCanvas.Supports(device.Profile))
            {
                var defaults = StudioLayout.DemoWork();
                var drawn = new List<(string Kind, int Width, int Height)>();
                using (var shape = AdaptiveCanvas.Compose(source, device.Profile, 0, defaults.Widgets,
                    (_, widget, bounds) => drawn.Add((widget.Kind, bounds.Width, bounds.Height))))
                {
                    Check(drawn.Count == 3 && drawn.Select(w => w.Kind).Distinct().Count() == 3 &&
                        drawn.Any(w => w.Kind == "cpu" && w.Width < 2 * w.Height),
                        profile.Name + " · адаптация сохраняет крупную температуру без дубликата");
                }
                foreach (int angle in new[] { 0, 90, 180, 270 })
                {
                    var mounted = profile with { Choice = choice with { Rotation = angle } };
                    using var transformed = AdaptiveCanvas.Compose(source, mounted, 0, [], (_, _, _) => { });
                    Check(transformed.Size == profile.WireSize, profile.Name + " · поворот " + angle);
                }
                using var input = new MemoryStream(device.Last!);
                using var photo = new Bitmap(input);
                if (profile.Rotation == RotateFlipType.Rotate270FlipNone) photo.RotateFlip(RotateFlipType.Rotate90FlipNone);
                photo.Save(Path.Combine(dir, profile.Name + "-adaptive.png"), ImageFormat.Png);
                Check(photo.GetPixel(photo.Width / 2, 32).GetBrightness() > .015 &&
                    photo.GetPixel(photo.Width / 2, photo.Height - 32).GetBrightness() > .015,
                    profile.Name + " · нет пустых полос в режиме Авто");
            }
        }
        Check(controller.TryApply(saved with { Triggers = initial.Triggers }, saved.Revision, false, out _) &&
            controller.ActiveTriggers.Length == 0 && ReferenceEquals(controller.Layout, initial.Work),
            "Демо-правило удалено, исходная раскладка восстановлена");
        controller.SetPreviewMinimized(false);
    }

    private static void CheckBridge(JungleController controller)
    {
        using var listener = StudioBridge.Listen(controller);
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ScreenEditor.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false),
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            ArgumentList = { "--mcp" }
        };
        using var process = Process.Start(start) ?? throw new Exception("MCP");
        int requestId = 0;
        JsonElement Call(string method, object parameters)
        {
            process.StandardInput.WriteLine(JsonSerializer.Serialize(new
                { jsonrpc = "2.0", id = ++requestId, method, @params = parameters }));
            var read = process.StandardOutput.ReadLineAsync();
            var timer = Stopwatch.StartNew();
            while (!read.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10)) { Pump(); Thread.Sleep(10); }
            if (!read.IsCompleted) throw new TimeoutException(method);
            var obj = JsonSerializer.Deserialize<JsonElement>(read.Result ?? throw new EndOfStreamException());
            return obj.GetProperty("result");
        }

        JsonElement Tool(string name, object arguments) =>
            Call("tools/call", new { name, arguments }).GetProperty("structuredContent");
        Call("initialize", new { protocolVersion = "2025-11-25", capabilities = new {}, clientInfo = new { name = "test", version = "1" } });
        process.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
        var tools = Call("tools/list", new {}).GetProperty("tools");
        Check(tools.GetArrayLength() == 17 && tools.EnumerateArray().All(t =>
            t.GetProperty("name").GetString()!.StartsWith("screen_", StringComparison.Ordinal)),
            "MCP · все 17 инструментов доступны в stdio из EXE");
        var state = Tool("screen_get_state", new {}).GetProperty("data");
        long oldRevision = controller.Document.Revision;
        string session = state.GetProperty("session").GetString()!;
        Check(state.GetProperty("revision").GetInt64() == oldRevision, "MCP · контроллер доступен по локальному каналу");
        var current = controller.Document;
        var id = current.Work.Widgets.First(w => w.Kind == "music").Id;
        JsonElement Appearance(bool preview) => Tool("screen_configure_widget",
            new { mode = "work", session, id, preview, expectedRevision = oldRevision, version = 1, opacity = 75, showCover = false });
        var proposed = Appearance(true);
        var changes = proposed.GetProperty("data").GetProperty("layouts").GetProperty("work")
            .GetProperty("widgets").EnumerateArray().Single(w => w.GetProperty("id").GetString() == id);
        Check(controller.Document == current && !changes.GetProperty("showCover").GetBoolean() &&
            changes.GetProperty("opacity").GetInt32() == 75, "MCP · предпросмотр обложки и прозрачности без записи");
        Check(Appearance(false).GetProperty("ok").GetBoolean() && controller.Document.Work.Widgets.Any(w =>
            w.Id == id && w.Opacity == 75 && !w.ShowCover), "MCP · оформление музыки применено");
        oldRevision = controller.Document.Revision;
        var untouched = controller.Document.Work;
        JsonElement Add(bool preview) => Tool("screen_add_widget", new { mode = "game", kind = "clock", session,
            expectedRevision = oldRevision, preview, version = 1 });
        Check(Add(true).GetProperty("ok").GetBoolean() && controller.Document.Revision == oldRevision,
            "MCP · предпросмотр без записи");
        Check(Add(false).GetProperty("ok").GetBoolean() && controller.Document.Game.Widgets.Any(w => w.Kind == "clock")
            && controller.Document.Work == untouched, "MCP · виджет изменён только в игре");
        Check(Add(false).GetProperty("code").GetString() == "revision_conflict", "MCP · блокировка устаревшей записи");
        process.StandardInput.Close();
        Check(process.WaitForExit(5000) && process.ExitCode == 0, "MCP · штатное завершение");
    }

    private static void CheckSensorGap()
    {
        int reads = 0;
        using var stop = new CancellationTokenSource();
        var cpu = new CpuTelemetry(() => Interlocked.Increment(ref reads) switch
        {
            1 => new(64, "first", TimeSpan.FromSeconds(4), 4500),
            3 => new(71, "recovered", TimeSpan.FromSeconds(4), 4600),
            _ => new(null, "unavailable")
        });
        var sampling = cpu.RunAsync(stop.Token);
        try
        {
            Check(SpinWait.SpinUntil(() => cpu.Current.TemperatureC == 64, 2500), "Первый замер CPU получен");
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= 2, 3500), "Пропуск одного замера воспроизведён");
            Check(SpinWait.SpinUntil(() => cpu.Current.TemperatureC == 71 || cpu.Current.TemperatureC == null, 1000)
                && cpu.Current is { TemperatureC: 71, FrequencyMhz: 4600 } && reads == 3,
                "Одиночный пропуск устраняется повторным замером до публикации пустого значения");
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= 5 && cpu.Current.TemperatureC is null, 3500)
                && cpu.Current.FrequencyMhz == null && cpu.Status.TemperatureSource == "unavailable",
                "Повторный отказ скрывает температуру и частоту");
        }
        finally
        {
            stop.Cancel();
            sampling.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        }
    }

    internal static int Run(string dir)
    {
        Directory.CreateDirectory(dir);
        CheckSensorGap();
        var doc = new StudioDocument();
        Check(StudioCatalog.Validate(doc) == null, "Обе стартовые раскладки допустимы");
        Check(StudioLayers.Keys.All(StudioCatalog.Keys.Contains) &&
            StudioCatalog.Keys.Distinct().Count() == StudioCatalog.Keys.Length, "Ключи движка и уникальность каталога");
        foreach (string kind in StudioCatalog.Kinds)
        {
            var widget = StudioCatalog.Create(kind, doc.Work);
            var layout = doc.Work with { Widgets = [..doc.Work.Widgets, widget] };
            Check(StudioCatalog.Validate(doc with { Work = layout }) == null, "Добавление " + kind);
        }
        var bound = doc.Work.WithValue("waterLevel", .7).WithBinding("waterLevel", new("cpu.temp", 40, 90));
        Check(bound.Resolve(new(64, 5400, 20, "qa")).Value("waterLevel", 1) == .48, "64 °C → 48 %");
        Check(bound.Resolve(default).Value("waterLevel", 1) == .7, "Нет датчика → значение пользователя");
        Check(bound.Resolve(new(110, null, null, "qa")).Value("waterLevel", 1) == 1, "Ограничение сверху");
        Check(bound.WithBinding("waterLevel", new("cpu.load", 0, 100, true))
            .Resolve(new(null, null, 25, "qa")).Value("waterLevel", 1) == .75, "Обратная зависимость");
        Check(StudioCatalog.Signal("cpu.freq", new(null, 5310, null, "qa")) is >5.30 and <5.32, "МГц → ГГц");
        bool Invalid(StudioLayout layout) => StudioCatalog.Validate(doc with { Game = layout }) != null;
        var first = doc.Work.Widgets[0];
        Check(Invalid(bound with { Widgets = [first with { ShowCover = false }] }), "Обложка допустима только у музыки");
        Check(Invalid(bound with { Widgets = [first with { Opacity = 9 }] }) &&
            Invalid(bound with { Widgets = [first with { Opacity = 101 }] }), "Проверка границ непрозрачности");
        using (var card = new Bitmap(12, 12))
        using (var canvas = new Bitmap(16, 16))
        {
            using (var g = Graphics.FromImage(card)) g.Clear(System.Drawing.Color.White);
            using (var g = Graphics.FromImage(canvas)) g.Clear(System.Drawing.Color.Black);
            JungleSceneService.CompositeWidget(canvas, card, new Rectangle(4, 4, 8, 8), 50);
            Check(canvas.GetPixel(5, 5).R is >= 126 and <= 129 && canvas.GetPixel(12, 12).R == 0,
                "Непрозрачность 50 % с обрезкой по границам виджета");
        }
        Check(Invalid(bound with { Widgets = [first, first] }), "Отклонены одинаковые ID");
        Check(Invalid(bound with { Widgets = [first with { X = int.MaxValue }] }), "Отклонено переполнение координат");
        Check(Invalid(bound.WithValue("water", double.NaN)) && Invalid(bound.WithValue("typo", .5)),
            "Отклонены NaN и неизвестный слой");
        Check(Invalid(bound.WithBinding("water", new("cpu.temp", 20, 20))), "Отклонён пустой диапазон");
        Check(Invalid(bound with { Widgets = [new("bad","text",0,0,180,48,"ok","cpu.temp","X")] }),
            "Разрешены только числовые форматы");
        Check(Invalid(bound with { Widgets = [new("bad","text",0,0,180,48,"line\nbreak")] }),
            "Отклонены управляющие символы");
        var tmp = Path.Combine(dir, "work", "profile.json");
        Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
        var lockRoot = Path.GetDirectoryName(tmp)!;
        using (JungleController.OpenProfileLock(lockRoot))
        {
            bool refused = false;
            try { using var other = JungleController.OpenProfileLock(lockRoot); }
            catch (IOException) { refused = true; }
            Check(refused, "Два процесса не могут одновременно сохранять один профиль");
        }
        using (JungleController.OpenProfileLock(lockRoot)) Check(true, "Профиль доступен после освобождения");
        var expected = new JungleController.StudioProfile(new(), doc with { Work = bound });
        File.WriteAllText(tmp, JsonSerializer.Serialize(expected));
        Check(JsonSerializer.Serialize(JungleController.LoadProfile(tmp)) == JsonSerializer.Serialize(expected),
            "Повторная загрузка двух раскладок и зависимостей");
        var withRules = expected with { Document = expected.Document with { Triggers = [
            new("game","app","mode","game", ProcessName:"cs2.exe"), new("song","music","show","music"),
            new("night","time","layer","lighting", Percent:30), new("heat","temp","hide","clock", false)] } };
        File.WriteAllText(tmp, JsonSerializer.Serialize(withRules));
        Check(JungleController.LoadProfile(tmp).Document.Triggers.SequenceEqual(withRules.Document.Triggers),
            "Профиль восстанавливает приоритет, включение и параметры триггеров");
        File.WriteAllText(tmp, JsonSerializer.Serialize(new { Settings = expected.Settings, Document = new {
            expected.Document.Mode, expected.Document.Work, expected.Document.Game } }));
        Check(JungleController.LoadProfile(tmp).Document.Triggers.Length == 0,
            "Старый профиль без триггеров сохраняет прежнее поведение");
        var upgrade = Directory.CreateDirectory(Path.Combine(lockRoot, Guid.NewGuid().ToString("N"))).FullName;
        var oldFile = Path.Combine(upgrade, "settings.json");
        File.Copy(tmp, oldFile);
        var before = File.ReadAllText(oldFile);
        Check(JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) ==
            JsonSerializer.Serialize(JungleController.LoadProfile(tmp)) && File.ReadAllText(oldFile) == before,
            "RC5 импортирует настройки и раскладки RC3 без изменения исходного файла");
        var rc4File = Path.Combine(upgrade, "settings-v2.json");
        var rc4Json = JsonSerializer.Serialize(withRules, new JsonSerializerOptions {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        File.WriteAllText(rc4File, rc4Json);
        Check(!rc4Json.Contains("AdditionalActions") && JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) ==
            JsonSerializer.Serialize(withRules) && File.ReadAllText(rc4File) == rc4Json,
            "Старые одиночные правила RC4 имеют приоритет над RC3 и импортируются без изменений");
        var newFile = Path.Combine(upgrade, JungleController.ProfileName);
        var multi = withRules with { Document = withRules.Document with { Triggers = [
            withRules.Document.Triggers[0] with { AdditionalActions = [new("hide","load"), new("layer","waterLevel",80)] },
            ..withRules.Document.Triggers.Skip(1)] } };
        File.WriteAllText(newFile, JsonSerializer.Serialize(multi));
        File.WriteAllText(oldFile, "{\"Settings\":{},\"Document\":{}}");
        File.WriteAllText(rc4File, "{\"Settings\":{},\"Document\":{}}");
        Check(JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) == JsonSerializer.Serialize(multi),
            "Сохранение в RC3 или RC4 не удаляет дополнительные действия, порядок и раскладки RC5");
        var many = Enumerable.Range(0,32).Select(i => new StudioTrigger("id" + i, "app","mode","game",
            ProcessName: new string('Я', 96) + ".exe", AdditionalActions:
                StudioCatalog.Keys.Take(15).Select(k => new StudioTriggerAction("layer",k,80)).ToArray())).ToArray();
        File.WriteAllText(newFile, JsonSerializer.Serialize(new JungleController.StudioProfile(
            expected.Settings, expected.Document with { Triggers = many }), new JsonSerializerOptions { WriteIndented = true }));
        Check(JungleController.LoadCurrentProfile(upgrade).Document.Triggers.SelectMany(TriggerRules.Expand).Count() == 512,
            "Профиль с 32 правилами по 16 действий читается целиком");
        File.WriteAllText(newFile, "null");
        bool invalidCurrent = false;
        try { JungleController.LoadCurrentProfile(upgrade); } catch (InvalidDataException) { invalidCurrent = true; }
        Check(invalidCurrent, "Повреждённый новый профиль не заменяется устаревшей копией");
        File.WriteAllText(tmp, "{\"Document\":null,\"Settings\":{}}");
        bool rejected = false;
        try { JungleController.LoadProfile(tmp); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "Отклонён повреждённый профиль");

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var controller = new JungleController(new SceneOptions { Effect = "off" });
        try
        {
            controller.ApplyOptions(controller.Options with { LiveCpu = true, Latitude = 1, Longitude = 1 });
            Check(controller.IsDemo && !controller.Options.LiveCpu && controller.Options.Latitude == null &&
                controller.Options.Longitude == null, "Изоляция демо от датчиков и координат");
            Check(controller.ListUsbAsync().GetAwaiter().GetResult().Count == 0, "Демо не перечисляет USB");
            Capture(controller, dir, "work");
            Check(!controller.HasUsbSession && controller.Delivered == 0, "Физический вывод не запускался");
            CheckOutputs(controller, dir);
            int changes = 0;
            controller.DocumentChanged += () => Interlocked.Increment(ref changes);
            var baseline = controller.Document;
            Check(baseline.Work.Widgets.Any(w => w.Kind == "music") && !doc.Work.Widgets.Any(w => w.Kind == "music"),
                "Плеер включён в примере и доступен по запросу в чистом профиле");
            var music = StudioCatalog.Create("music", bound) with { X = 612, Y = 366 };
            var updated = baseline with { Work = bound with { Widgets = [..bound.Widgets, music] } };
            Check(controller.TryApply(updated, baseline.Revision, true, out _) && controller.Document == baseline && changes == 0,
                "Предварительная проверка без записи");
            Check(controller.TryApply(updated, baseline.Revision, false, out _) && controller.Document.Revision == baseline.Revision + 1 && changes == 1,
                "Применение новой версии");
            Check(!controller.TryApply(updated, baseline.Revision, false, out _) && controller.Document.Revision == baseline.Revision + 1,
                "Конфликт версий");
            Capture(controller, dir, "music");
            controller.SetMode("auto");
            Capture(controller, dir, "game");
            Check(controller.ActiveMode == "game" && !controller.Layout.Widgets.Any(w => w.Kind == "music"),
                "Автоматическая смена при демонстрационной игре");
            Check(controller.EditLayout(layout => layout.WithValue("weatherEffects", 0).WithValue("water", 0)
                with { Widgets = [..layout.Widgets, new("t","text",650,18,292,56,"Частота","cpu.freq","0.00")] }),
                "Отключение воды и погоды только для игры");
            Capture(controller, dir, "custom");
            controller.SetMode("work");
            Check(controller.Layout == updated.Work && controller.Layout.Value("weatherEffects",1) == 1,
                "Восстановление независимой раскладки");
            CheckBridge(controller);
            Capture(controller, dir, "hidden-cover");
            controller.SetPreviewMinimized(true);
            Thread.Sleep(320);
            controller.SetMode("game");
            using (var stale = controller.OutputFrame(0, out _))
                Check(stale == null, "После смены режима на паузе не выдаётся кадр прошлого профиля");
            controller.SetPreviewMinimized(false);
            using (var fresh = WaitFrame(controller)) Check(fresh.Width == 960, "Возобновление после паузы");
            controller.SetMode("work");
            var editor = controller.CreateEditor();
            editor.Measure(new System.Windows.Size(368, 420));
            editor.Arrange(new Rect(0,0,368,420));
            Check(editor.ActualWidth > 0 && editor.ActualHeight > 0, "Встроенный редактор загружается");
            var window = new AtlasWindow(controller, isolated: true);
            try
            {
                window.Measure(new System.Windows.Size(1320, 800));
                window.Arrange(new Rect(0, 0, 1320, 800));
                window.UpdateLayout();
                Check(window.FindName("WidgetCards") is Panel cards && cards.Children.Count >= 8,
                    "Панель всех восьми виджетов");
                foreach (var (name, mode) in new[] { ("GameMode","game"), ("WorkMode","work") })
                {
                    var button = (Button)window.FindName(name);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(controller.ActiveMode == mode, "Выбор режима одной кнопкой " + mode);
                }
                var gallery = (Panel)window.FindName("WidgetCards");
                var clockButton = (Button)gallery.Children[Array.IndexOf(StudioCatalog.Kinds, "clock")];
                var clocks = controller.Layout.Widgets.Count(w => w.Kind == "clock");
                clockButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(controller.Layout.Widgets.Count(w => w.Kind == "clock") == clocks + 1, "Виджет добавлен одним нажатием из галереи");
            }
            finally { window.Close(); }
            CheckTerminalFailure(controller);
        }
        finally
        {
            controller.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            app.Shutdown();
        }
        Check(true, "Завершение рендера и поставщиков данных");
        File.WriteAllText(Path.Combine(dir, "checks.json"), JsonSerializer.Serialize(new { passed = checks.Count, checks },
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return 0;
    }
}
