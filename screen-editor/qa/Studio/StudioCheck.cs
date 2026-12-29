using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace JungleScreen;

internal static partial class StudioCheck
{
    // A dimension check alone misses a mirrored or upside-down panel.
    private static void CheckSceneOrientation()
    {
        using var source = new Bitmap(960,480);
        Color[] corners = [Color.Red, Color.Lime, Color.Blue, Color.Yellow];
        using (var g = Graphics.FromImage(source))
        {
            for (int i=0; i<4; i++)
            {
                using var brush = new SolidBrush(corners[i]);
                g.FillRectangle(brush, (i%2)*480, (i/2)*240, 480, 240);
            }
        }
        DisplayProfile[] panels = [InterstellarV4Device.Panel, Pm128Panel.Display, CougarDevice.Panel,
            new("Windows", null, new(854,480), RotateFlipType.RotateNoneFlipNone, 30, 60000, 78)];
        var cache = new AdaptiveCanvas.LayoutCache();
        foreach (var panel in panels)
        foreach (int angle in new[] {0,90,180,270})
        foreach (bool visible in new[] {true,false})
        {
            var mounted = panel with { Choice = new DisplayChoice(new string('F',64),angle) };
            StudioWidget[] widgets = visible ? StudioLayout.DemoWork().Widgets : [];
            int drawn = 0;
            using var result = AdaptiveCanvas.Compose(source, mounted, panel.Name=="Windows" ? 180 : 0,
                widgets, (_,_,_)=>drawn++, cache, centered:true, fitScene:!visible);
            bool correct = result.Size==panel.WireSize && drawn==widgets.Length;
            // Undo the transport orientation first, then the user's mounting rotation.
            result.RotateFlip((RotateFlipType)((4-(int)panel.Rotation)%4));
            result.RotateFlip((RotateFlipType)((4-angle/90)%4));
            var box = visible
                ? new UniversalLayout(result.Size,panel.IsRound,widgets,true).Scene
                : AdaptiveCanvas.FitRect(result.Size,panel.IsRound);
            for (int i=0; i<4; i++)
            {
                var c = result.GetPixel(box.X+box.Width*(1+2*(i%2))/4, box.Y+box.Height*(1+2*(i/2))/4);
                correct &= c.ToArgb()==corners[i].ToArgb();
            }
            Check(correct,$"3D · ориентация {panel.Name} {angle}°, виджеты {visible}");
        }
    }

    static partial void CheckMonitorRoutes();
    static partial void CheckThermalright(string dir);
    static partial void CheckUniversalLayout(string dir);
    static partial void CheckMonitorOutput(string dir);
    static partial void CheckCorsair(string dir);
    static partial void CheckPanelExport(string dir);
    static partial void CheckExportUi(string dir);
    static partial void CheckLocalScene(string dir);
    static partial void CheckLiveView(string dir);
    static partial void CheckLiveOutput(string dir);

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
        ThermalrightPm128Protocol.PackValidatedJpeg(jpeg, reports, Pm128Panel, default);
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
            InterstellarV4Device.Panel with { Name = "V4" },
            new("PM128", null, new(480,1280), RotateFlipType.Rotate270FlipNone, 30, 256*1024, 68) })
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
            Check(profile.RecommendedFps == 30 && Stopwatch.GetElapsedTime(device.FirstAt, device.ThirdAt).TotalSeconds < .45,
                profile.Name + " · цель 30, нет прежней задержки V4");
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
        CheckLiveLayouts(controller, dir);
        CheckLiveExport(controller, dir);
    }

    private static void CheckLiveExport(JungleController controller, string dir)
    {
        var target = new DisplayProfile("Windows", null, new(480, 480), RotateFlipType.RotateNoneFlipNone,
            10, 0, 0, IsRound: true) { Choice = new DisplayChoice(new string('D', 64)) };
        var path = Path.Combine(dir, $"Live-480-{Guid.NewGuid():N}.gif");
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var task = PanelExport.SaveAsync(path, target, controller.TakeMonitorFrame, cancel.Token);
            while (!task.IsCompleted)
            {
                Pump();
                Thread.Sleep(10);
                cancel.Token.ThrowIfCancellationRequested();
            }
            task.GetAwaiter().GetResult();
            using var file = File.OpenRead(path);
            var frames = new GifBitmapDecoder(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
            Check(frames.Count == 20 && frames.All(f => f.PixelWidth == 480 && f.PixelHeight == 480),
                "Экспорт живой сцены СЖО · 20 кадров в GIF 480×480");
        }
        finally { controller.ForgetMonitorFrame(); }
    }

    // Use real widgets and the renderer's mailbox, without opening a display.
    private static void CheckLiveLayouts(JungleController controller, string dir)
    {
        var choice = new DisplayChoice(new string('C', 64));
        var profiles = new DisplayProfile[]
        {
            new("Windows", null, new(1080, 1920), RotateFlipType.RotateNoneFlipNone, 30, 0, 0),
            new("Windows", null, new(1920, 1080), RotateFlipType.RotateNoneFlipNone, 30, 0, 0),
            new("Windows", null, new(1920, 462), RotateFlipType.RotateNoneFlipNone, 30, 0, 0),
            new("LCD", null, new(480, 480), RotateFlipType.RotateNoneFlipNone, 15, 128000, 84, IsRound: true),
            new("LCD", null, new(320, 240), RotateFlipType.Rotate90FlipNone, 10, 64000, 84)
        };
        try
        {
            foreach (var target in profiles)
            {
                var profile = target with { Choice = choice };
                var size = target.NativeSize;
                string label = $"{profile.Name}-{size.Width}x{size.Height}";
                Bitmap? frame = null;
                var watch = Stopwatch.StartNew();
                while (frame == null && watch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    if (controller.SceneFailure is { } failure) throw failure;
                    frame = controller.TakeMonitorFrame(profile);
                    if (frame == null) Thread.Sleep(10);
                }
                using (frame)
                {
                    if (frame == null || frame.Size != profile.WireSize)
                        throw new InvalidOperationException($"Не получен кадр {label}");
                    if (profile.MaxJpegBytes > 0)
                    {
                        using var codec = new PanelJpeg();
                        var bytes = codec.Encode(frame, profile.JpegQuality, profile.MaxJpegBytes)
                            ?? throw new InvalidDataException(label);
                        JpegFrame.Validate(bytes, profile);
                    }
                    if (profile.Rotation == RotateFlipType.Rotate90FlipNone)
                        frame.RotateFlip(RotateFlipType.Rotate270FlipNone);
                    frame.Save(Path.Combine(dir, label + ".png"), ImageFormat.Png);
                    Check(frame.Size == size && frame.GetPixel(size.Width / 2, size.Height / 2).GetBrightness() > .01,
                        label + " · живая сцена после смены геометрии");
                }
            }
        }
        finally { controller.ForgetMonitorFrame(); }
    }

    private static bool Rejects<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    private static void CheckDisplaySelection()
    {
        var hid = WindowsDeviceInterfaces.Hid;
        var com = WindowsDeviceInterfaces.ComPort;
        const string prefix = @"\\?\hid#vid_1d6b&pid_0126";
        string path = prefix + $"#7&abc&0&0000#{hid:B}";
        string other = path.Replace("abc", "def");
        string collection = path.Replace("0126#", "0126&col01#");
        string pm = $@"\\?\hid#vid_0416&pid_5302&mi_00#sample#{hid:B}";
        string flow = $@"\\?\usb#vid_33c3&pid_7788#sample#{com:B}";
        string v4 = flow.Replace("7788", "7792");
        var panel = new JungleEndpoint(PanelKind.Cougar, path);
        var choice = new DisplayChoice(panel.Key, 90, Fill: true);
        Check(PanelAccess.Classify(hid, path.ToUpperInvariant()) == PanelKind.Cougar &&
            panel.WithChoice(choice).Choice == choice && panel.Name.Contains("CFV235") &&
            panel.Details.Contains("1920 × 462") && PanelAccess.Classify(com, path) == null &&
            new JungleEndpoint(PanelKind.Cougar, other, choice).Choice != choice,
            "COUGAR · только выбранный HID, ключ, поворот и заполнение");
        string[] invalid = [prefix, prefix + "#", collection, path + "x", path.Replace("0126", "01260"),
            path.Replace("0126", "8000"), path.Replace("0126#", "0126&mi_01#"),
            path.Replace("7&abc&0&0000", ""), path.Replace("abc", @"..\abc"), path.Replace("abc", "a#b"),
            path.Replace(hid.ToString("B"), com.ToString("B")), pm, flow];
        Check(invalid.All(p => Rejects<NotSupportedException>(() => new JungleEndpoint(PanelKind.Cougar, p))) &&
            !PanelAccess.Candidates(hid, [@"\\?\hid#vid_1234&pid_5678#x", collection]).Any(),
            "COUGAR · отказ чужим, неполным и составным путям до открытия");
        Check(new[] { path.ToUpperInvariant(), other, collection }.All(extra =>
            PanelAccess.Candidates(hid, [path, extra, pm]).Single().Kind == PanelKind.Pm128),
            "COUGAR · повтор, два пути и лишняя коллекция исключают вывод, PM128 остаётся");
        var screens = PanelAccess.Candidates(com, [flow, v4]).Concat(PanelAccess.Candidates(hid, [pm, path]))
            .Select(item => new JungleEndpoint(item.Kind, item.Path)).ToList();
        var normal = DisplayInventory.Build([..screens], [], false, []);
        var busy = DisplayInventory.Build([..screens], [], false, [], d => d.Kind == PanelKind.Cougar);
        Check(normal.Panels.Select(p => p.Kind).SequenceEqual([PanelKind.Flow, PanelKind.V4, PanelKind.Pm128, PanelKind.Cougar])
            && busy.Panels.SequenceEqual(screens.Take(3)) && !busy.HostActive && busy.Notes.Count == 1
            && DisplayInventory.Build(screens, [], true, []).HostActive &&
            Rejects<DisplayInUseException>(() => PanelAccess.RequireAvailable(true)),
            "COUGAR · отдельная блокировка редактором, общая блокировка USB и прежние три панели");
        Check(MonitorCatalog.Eligible(false, 1, true, "second") && !MonitorCatalog.Eligible(true, 1, true, "main")
            && !MonitorCatalog.Eligible(false, 2, true, "clone") && !MonitorCatalog.Eligible(false, 1, false, "lost")
            && !MonitorCatalog.Eligible(false, 1, true, " "), "Монитор · отдельный доступный маршрут Windows");
        int[] caps = [0x1d6b, 0x0126, 0xff00, 1, 1025, 1025];
        static bool Supports(int[] c) => CougarDevice.SupportsHid(c[0], c[1], c[2], c[3], c[4], c[5]);
        Check(Supports(caps) && Enumerable.Range(0, 6).All(i => !Supports(caps.Select((v, j) => i == j ? v - 1 : v).ToArray())),
            "COUGAR · VID/PID, Usage Page, Usage и обе длины HID обязательны");
    }

    // Independent encoder for device replies. Do not use the code being tested to
    // generate the expected length, checksum, escape sequences or block metadata.
    private static byte[] Reply(int ack, string body, string status = "1 200", string extra = "", int lengthDelta = 0)
    {
        byte[] text = Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{status}\r\nAckNumber={ack}\r\n{extra}\r\n{body}"));
        int length = text.Length + 5 + lengthDelta;
        var data = new List<byte> { (byte)(length >> 8), (byte)length };
        data.AddRange(text);
        data.Add((byte)data.Sum(b => b));
        var wire = new List<byte> { 0, 0x5a };
        foreach (byte value in data)
        {
            if (value is 90 or 91) wire.AddRange([91, (byte)(value - 89)]);
            else wire.Add(value);
        }
        wire.Add(90);
        var result = new byte[1025];
        wire.CopyTo(result);
        return result;
    }

    private static void CheckCougarPackets()
    {
        const string ok = "{\"state\":\"success\"}";
        var good = Reply(42, ok, extra: "ContentType=json\r\nContentLength=19\r\n");
        CougarProtocol.ValidateReply(good, "transport", 42);
        CougarProtocol.ValidateReply(Reply(0, ""), "blocks", 0);
        CougarProtocol.ValidateReply(Reply(42, ""), "power", 42);
        CougarProtocol.ValidateReply(Reply(42, ""), "all", 42);
        CougarProtocol.ValidateReply(Reply(7, """{"OS":"Linux"}""", extra: "ContentType=json\r\nContentLength=14\r\n"), "conn", 7);
        // These valid replies have checksum 0x5a and length 0x005b respectively.
        var escapedChecksum = Reply(1019, """{"OS":"Linux","state":"success"}""");
        var escapedLength = Reply(7, """{"OS":"Linux","model":"CFV235 Vision","width":1920,"height":462}""");
        CougarProtocol.ValidateReply(escapedChecksum, "conn", 1019);
        CougarProtocol.ValidateReply(escapedLength, "conn", 7);
        int end = Array.LastIndexOf(escapedChecksum, (byte)0x5a);
        Check(end >= 4 && escapedChecksum[end - 2] == 0x5b && escapedChecksum[end - 1] == 1 &&
            escapedLength[2] == 0 && escapedLength[3] == 0x5b && escapedLength[4] == 2,
            "COUGAR · экранирование контрольной суммы и длины корректных ответов conn");
        CougarProtocol.ValidateReply(Reply(7, """{"OS":"Linux","State":"success","ok":true,"status":"ok"}"""), "conn", 7);
        byte[] BadByte(int index, byte value) { var copy = good.ToArray(); copy[index] = value; return copy; }
        byte[][] bad = [good[..^1], [..good, 0], BadByte(0, 1), BadByte(1, 0), BadByte(2, 91), BadByte(4, 2),
            BadByte(Array.LastIndexOf(good, (byte)90), 0), BadByte(1024, 1), BadByte(5, 0x5b),
            Reply(41, ok), Reply(42, ok, "1 400"), Reply(42, ok, "2 200"), Reply(42, ok, lengthDelta: 1),
            Reply(42, ok, extra: "AckNumber=42\r\n"), Reply(42, ok, extra: "ContentLength=0\r\n"),
            Reply(42, ok, extra: "ContentType=text\r\n"), Reply(42, "{"), Reply(42, "[]"), Reply(42, "{}"),
            Reply(42, """{"status":"success","success":true}"""),
            Reply(42, "{\"state\":\"failed\"}"), Reply(42, "{\"state\":\"failed\",\"state\":\"success\"}")];
        Check(bad.All(r => Rejects<InvalidDataException>(() => CougarProtocol.ValidateReply(r, "transport", 42)))
            && Rejects<InvalidDataException>(() => CougarProtocol.ValidateReply(good, "blocks", 0))
            && Rejects<InvalidDataException>(() => CougarProtocol.ValidateReply(Reply(42, "{\"error\":1}"), "all", 42))
            && Rejects<InvalidDataException>(() => CougarProtocol.ValidateReply(
                Reply(42, """{"state":"success","Error":"refused"}"""), "power", 42))
            && Rejects<InvalidDataException>(() => CougarProtocol.ValidateReply(Reply(42, ""), "transported", 42)),
            "COUGAR · границы, экранирование, контрольная сумма, длины, код, AckNumber и JSON");
        var block = new byte[1025];
        CougarProtocol.WriteBlock(block, new byte[1000], 59, 256, 257, 1);
        Check(block.AsSpan(0, 10).SequenceEqual(new byte[] { 0, 92, 3, 253, 59, 1, 1, 1, 0, 1 })
            && Rejects<InvalidDataException>(() => CougarProtocol.WriteBlock(block, [1], 0, 0, 2, 1))
            && Rejects<InvalidDataException>(() => CougarProtocol.WriteBlock(block, [1], 0, 1, 1, 1))
            && Rejects<InvalidDataException>(() => CougarProtocol.WriteBlock(block, [1], 0, 0, 1, 3))
            && Rejects<InvalidDataException>(() => CougarProtocol.WriteBlock(block, new byte[1001], 0, 0, 1, 1))
            && Rejects<InvalidDataException>(() => CougarProtocol.Command("transport", 1, DateTimeOffset.UnixEpoch, new string('Z', 600))),
            "COUGAR · старшие байты индекса и числа блоков, размер, формат и переполнение отчёта");
    }

    private sealed class PanelClock : TimeProvider
    {
        internal long Milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(12000 + Milliseconds);
    }

    private sealed class VirtualCougar : MemoryStream, IUsbSource
    {
        internal readonly List<string> Steps = [];
        internal readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string? Stall, Reject, RejectBody;
        internal string Identity = "{\"OS\":\"Linux\"}";
        internal string ConnectionHeaders = "";
        internal bool Busy, Disposed;
        internal int Writes, Jpegs, Overlays, States;
        internal byte[]? Last;
        private readonly List<byte> media = [];
        private string? file;
        private int size, second, previous;
        private byte[]? pending;

        public async Task<IDisplayDevice> ConnectAsync(CancellationToken token) =>
            await CougarDevice.StartAsync(this, Guard, token).ConfigureAwait(false);
        internal void Guard() => PanelAccess.RequireAvailable(Busy);

        private static void Expect(bool condition)
        {
            if (!condition) throw new InvalidDataException("Сбой протокола виртуального HID COUGAR.");
        }

        private void Respond(string command, int ack)
        {
            Steps.Add(command);
            var body = command == "conn" ? Identity : """{"state":"success"}""";
            if (command == Reject && RejectBody != null) body = RejectBody;
            pending = Reply(ack, body, command == Reject && RejectBody == null ? "1 400" : "1 200",
                command == "conn" ? ConnectionHeaders : "");
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (pending == null) throw new InvalidDataException("Внеочередное чтение COUGAR.");
            if (Stall == Steps[^1])
            {
                Waiting.TrySetResult();
                return WaitAsync(token);
            }
            pending.CopyTo(buffer);
            pending = null;
            return ValueTask.FromResult(1025);
        }

        private static async ValueTask<int> WaitAsync(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            Writes++;
            var report = buffer.Span;
            Expect(!Disposed && pending == null && report.Length == 1025 && report[0] == 0);
            if (report[1] == 92)
            {
                int n = Math.Min(1000, size - media.Count);
                Expect(file != null && n > 0 && report[4] == second &&
                    BinaryPrimitives.ReadUInt16BigEndian(report[2..]) == n + 21 &&
                    BinaryPrimitives.ReadUInt16BigEndian(report[5..]) == (size + 999) / 1000 &&
                    BinaryPrimitives.ReadUInt16BigEndian(report[7..]) == media.Count / 1000 &&
                    report[9] == (file.EndsWith(".osd", StringComparison.Ordinal) ? 2 : 1) &&
                    !report[10..25].ContainsAnyExcept((byte)0) && !report[(25 + n)..].ContainsAnyExcept((byte)0));
                media.AddRange(report.Slice(25, n).ToArray());
                if (media.Count == size) Respond("blocks", 0);
            }
            else ReadCommand(report);
            return ValueTask.CompletedTask;
        }

        private void ReadCommand(ReadOnlySpan<byte> report)
        {
            Expect(report[1] == 90);
            var bytes = new List<byte>();
            int i = 2;
            for (; i < report.Length && report[i] != 90; i++)
            {
                if (report[i] == 91)
                {
                    Expect(++i < report.Length && report[i] is 1 or 2);
                    bytes.Add((byte)(89 + report[i]));
                }
                else bytes.Add(report[i]);
            }
            Expect(i < report.Length && !report[(i + 1)..].ContainsAnyExcept((byte)0) &&
                bytes.Count >= 3 && bytes[0] * 256 + bytes[1] == bytes.Count + 2 &&
                (bytes.Sum(b => b) - bytes[^1]) % 256 == bytes[^1]);
            string[] parts = Encoding.UTF8.GetString(bytes.ToArray(), 2, bytes.Count - 3).Split("\r\n\r\n");
            string[] lines = parts[0].Split("\r\n");
            string command = lines[0].Split(' ')[1];
            Expect(parts.Length == 2 && lines[0] == (command == "all" ? "STATE all 1" : $"POST {command} 1")
                && lines[1].StartsWith("SeqNumber=", StringComparison.Ordinal) && lines[2].StartsWith("Date=", StringComparison.Ordinal));
            int sequence = int.Parse(lines[1][10..], CultureInfo.InvariantCulture);
            long date = long.Parse(lines[2][5..], CultureInfo.InvariantCulture);
            Expect(sequence > 0 && (previous == 0 || sequence == (previous == int.MaxValue - 1 ? 1 : previous + 1)));
            previous = sequence;
            if (command == "conn") Expect(lines.Length == 3 && parts[1] == "" && Steps.Count == 0);
            else
            {
                Expect(lines.Length == 5 && lines[3] == "ContentType=json" &&
                    lines[4] == FormattableString.Invariant($"ContentLength={Encoding.UTF8.GetByteCount(parts[1])}"));
                var json = JsonSerializer.Deserialize<JsonElement>(parts[1]);
                switch (command)
                {
                    case "power":
                        Expect(Steps.SequenceEqual(["conn"]) && json.GetProperty("event").GetString() == "resume");
                        break;
                    case "transport":
                        Expect(file == null && json.GetProperty("type").GetString() == "media");
                        file = json.GetProperty("fileName").GetString();
                        size = json.GetProperty("fileSize").GetInt32();
                        second = DateTimeOffset.FromUnixTimeMilliseconds(date).Second;
                        media.Clear();
                        Expect(size > 0 && (file == "thermalright-screen.jpg" || file!.EndsWith(".osd", StringComparison.Ordinal)));
                        break;
                    case "transported":
                        Expect(file != null && media.Count == size && json.GetProperty("md5").GetString() == "todo" &&
                            json.GetProperty("fileName").GetString() == file);
                        using (var stream = new MemoryStream(media.ToArray()))
                        using (var image = new Bitmap(stream))
                        {
                            Expect(image.Width == 1920 && image.Height == 462);
                            if (file!.EndsWith(".osd", StringComparison.Ordinal))
                            {
                                Expect(image.RawFormat.Guid == ImageFormat.Png.Guid && image.GetPixel(960, 231).A == 0 &&
                                    image.GetPixel(0, 0).A == 0 && image.GetPixel(1919, 461).A == 0);
                                Overlays++;
                            }
                            else
                            {
                                Expect(image.RawFormat.Guid == ImageFormat.Jpeg.Guid);
                                Last = media.ToArray();
                                Jpegs++;
                            }
                        }
                        file = null;
                        break;
                    case "all":
                        Expect(file == null && Overlays == 1 && Jpegs >= 1 && json.GetProperty("timestamp").GetInt64() == date &&
                            json.GetProperty("fans").GetArrayLength() == 0 && json.GetProperty("network").GetProperty("upload").GetInt32() == 0 &&
                            json.GetProperty("gpu").GetProperty("power").GetInt32() == 0);
                        States++;
                        break;
                    default: throw new InvalidDataException("Неизвестная команда COUGAR.");
                }
            }
            Respond(command, sequence + 1);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private static void CheckCougarTransport()
    {
        var profile = CougarDevice.Panel;
        using var jpeg = new PanelJpeg();
        using var source = new Bitmap(960, 480);
        using (var g = Graphics.FromImage(source))
        {
            g.Clear(System.Drawing.Color.Red);
            g.FillRectangle(System.Drawing.Brushes.Blue, 480, 0, 480, 480);
        }
        byte[] Encode(bool fill, int rotation)
        {
            using var frame = (Bitmap)source.Clone();
            return jpeg.Encode(frame, profile with { Choice = new DisplayChoice(new string('F', 64), rotation, fill) }, 0)!;
        }
        bool Geometry(byte[] data, bool fill, int rotation)
        {
            using var stream = new MemoryStream(data);
            using var image = new Bitmap(stream);
            if (image.Width != 1920 || image.Height != 462) return false;
            bool vertical = rotation is 90 or 270;
            var first = vertical ? image.GetPixel(960, 100) : image.GetPixel(740, 230);
            var last = vertical ? image.GetPixel(960, 360) : image.GetPixel(1180, 230);
            return (image.GetPixel(10, 230).GetBrightness() > .1) == fill &&
                (rotation >= 180 ? first.B > 220 && last.R > 220 : first.R > 220 && last.B > 220);
        }
        var fit = Encode(false, 0);
        var fill = Encode(true, 180);
        Check(profile.WireSize == new System.Drawing.Size(1920, 462) && profile.SendOnChange &&
            AdaptiveCanvas.Supports(profile with { Choice = new DisplayChoice(new string('F', 64)) }) &&
            !AdaptiveCanvas.Supports(profile with { Choice = new DisplayChoice(new string('F', 64)) { Adaptive = false } }) &&
            Geometry(fit, false, 0) && Geometry(fill, true, 180) && Geometry(Encode(false, 90), false, 90) &&
            Geometry(Encode(false, 270), false, 270), "COUGAR · 1920×462, вписывание, заполнение и четыре поворота");
        var clock = new PanelClock();
        using var hid = new VirtualCougar { Identity = """{"OS":"Linux","sTaTe":"success","model":"CFV235"}""" };
        using (var device = CougarDevice.StartAsync(hid, hid.Guard, default, clock).GetAwaiter().GetResult())
        {
            var wrong = jpeg.Encode(source, 88, profile.MaxJpegBytes)!;
            Check(Rejects<ArgumentException>(() => device.SendAsync(wrong, default).GetAwaiter().GetResult()) &&
                Rejects<ArgumentException>(() => device.SendAsync(fit[..^1], default).GetAwaiter().GetResult()) &&
                Rejects<ArgumentException>(() => device.SendAsync(new byte[profile.MaxJpegBytes + 1], default).GetAwaiter().GetResult()) &&
                hid.Steps.SequenceEqual(["conn", "power"]), "COUGAR · неверные геометрия, граница JPEG и размер до записи");
            var media = new JungleController.MediaOutput(device);
            bool Upload(byte[]? next) => media.UpdateAsync(next, default).GetAwaiter().GetResult();
            Check(Upload(fit) && hid.Steps.SequenceEqual(["conn", "power", "transport", "blocks", "transported",
                "transport", "blocks", "transported", "all"]) && fit.SequenceEqual(hid.Last!),
                "COUGAR · JPEG собран побайтно, прозрачный PNG .osd и STATE подтверждены по порядку");
            for (int i = 0; i < 60; i++)
            {
                clock.Milliseconds += 999;
                if (device.NeedsKeepAlive) throw new InvalidOperationException("Ранний пакет удержания");
                clock.Milliseconds++;
                if (!device.NeedsKeepAlive) throw new InvalidOperationException("Пропущен пакет удержания");
                if (Upload(i % 2 == 0 ? fit.ToArray() : null))
                    throw new InvalidOperationException("Повторная загрузка неизменного JPEG");
            }
            Check(hid.States == 61 && hid.Jpegs == 1 && hid.Overlays == 1,
                "COUGAR · 60 виртуальных секунд удержания без повторной загрузки фона и OSD");
            Check(Upload(fill) && hid.Jpegs == 2 && hid.Overlays == 1 && hid.States == 62 && fill.SequenceEqual(hid.Last!),
                "COUGAR · обновление сцены без второй очистки OSD");
            hid.Busy = true;
            clock.Milliseconds += 1000;
            Check(Rejects<DisplayInUseException>(() => device.KeepAliveAsync(default).GetAwaiter().GetResult()) && hid.States == 62,
                "COUGAR · служебная запись отменена при появлении другого владельца");
        }
        Check(hid.Disposed, "COUGAR · освобождение HID");

        void RejectConnection<T>(string identity, string headers = "") where T : Exception
        {
            using var refused = new VirtualCougar { Identity = identity, ConnectionHeaders = headers };
            if (!Rejects<T>(() =>
            {
                using var device = refused.ConnectAsync(default).GetAwaiter().GetResult();
                device.SendAsync(fit, default).GetAwaiter().GetResult();
            }) || !refused.Disposed || refused.Writes != 1 || !refused.Steps.SequenceEqual(["conn"]) ||
                refused.Jpegs != 0 || refused.Overlays != 0 || refused.States != 0)
                throw new InvalidOperationException($"COUGAR · ожидался отказ после единственного conn для {identity}, " +
                    $"записей {refused.Writes}, команды {string.Join(", ", refused.Steps)}");
        }
        string[] unsupportedProfiles =
        [
            """{"state":"success"}""",
            """{"os":"Linux"}""",
            """{"OS":"Other"}""",
            """{"OS":{"name":"Linux"}}""",
            """{"OS":"Linux","model":"Other"}""",
            """{"OS":"Linux","model":{"name":"CFV235","state":"failed"}}""",
            """{"OS":"Linux","height":480}""",
            """{"OS":"Linux","width":960}""",
            """{"OS":"Linux","width":"1920"}""",
            """{"OS":"Linux","height":[462]}"""
        ];
        foreach (var identity in unsupportedProfiles)
            RejectConnection<NotSupportedException>(identity);
        Check(true, "COUGAR · неизвестные ОС, модель и геометрия без resume");
        string[] invalidReplies =
        [
            """{"OS":"Linux","O\u017f":{"error_message":"unsupported model"}}""",
            """{"OS":"Linux","\u017ftate":"success"}""",
            """{"OS":"Linux","state":"success","error_message":"unsupported model"}""",
            """{"OS":"Linux","state":"success","error_code":3}""",
            """{"OS":"Linux","State":"success","ERROR-MESSAGE":"unsupported model"}""",
            """{"OS":"Linux","eRrOr\u005fCoDe":3}""",
            """{"OS":"Linux","state.success":true}""",
            """{"OS":"Linux","state":"success","result":{"state":"failed"}}""",
            """{"OS":"Linux","details":[{"error_message":"unsupported model"}],"ok":true}""",
            """{"OS":"Linux","state":"success","tag":{"status":"failed"}}""",
            """{"OS":"Linux","tag":"Z["}""",
            """{"OS":"Linux","tag":"unsupported model"}""",
            """{"OS":"Linux","ok":"true"}""",
            """{"OS":"Linux","status":["ok"]}""",
            """{"OS":"Linux","state":"success","status":"unknown"}""",
            """{"OS":"Linux","state":"success","success":true}""",
            """{"OS":"Linux","state":"success","extra":null}""",
            """{"OS":"Linux","unknown":true}""",
            """{"OS":"Linux","model":"CFV235","mo\u0064el":"CFV235"}""",
            """{"OS":"Linux","State":"failed","error":"unsupported model"}""",
            """{"OS":"Linux","State":"failed"}""",
            """{"OS":"Linux","state":"failed"}""",
            """{"OS":"Linux","STATE":"unknown"}""",
            """{"OS":"Linux","\u0053tate":"failed"}""",
            """{"OS":"Linux","state ":"failed"}""",
            """{"OS":"Linux","sTaTe":false}""",
            """{"OS":"Linux","STATE":null}""",
            """{"OS":"Linux","State":{"value":"success"}}""",
            """{"OS":"Linux","error":"unsupported model"}""",
            """{"OS":"Linux","state":"success","ERROR":1}""",
            """{"OS":"Linux","state":"success","Err":"unsupported model"}""",
            """{"OS":"Linux","state":"success","success":false}""",
            """{"OS":"Linux","state":"success","OK":false}""",
            """{"OS":"Linux","state":"success","Status":"failed"}""",
            """{"OS":"Linux","Error":{"code":3},"State":"success"}""",
            """{"OS":"Linux","errorCode":3}""",
            """{"OS":"Linux","ErrorMessage":"unsupported model"}""",
            """{"OS":"Linux","errors":["unsupported model"]}""",
            """{"OS":"Linux","state":"failed","State":"success"}""",
            """{"OS":"Linux","state":"success","state":"success"}""",
            """{"OS":"Linux","os":"Other"}""",
            """{"OS":"Linux","Model":"Other","model":"CFV235"}"""
        ];
        foreach (var identity in invalidReplies)
            RejectConnection<InvalidDataException>(identity);
        RejectConnection<InvalidDataException>("""{"OS":"Linux","state":"success"}""", "ErrorMessage=unsupported model\r\n");
        RejectConnection<InvalidDataException>("""{"OS":"Linux"}""", "Unknown=1\r\n");
        Check(true, "COUGAR · отказ или неоднозначный conn закрывает HID после одного запроса без resume, JPEG, OSD и STATE");
        (string Reason, string? Body)[] failures =
        [
            ("1 400", null),
            ("error_message", """{"state":"success","error_message":"unsupported model"}"""),
            ("error_code", """{"state":"success","error_code":3}"""),
            ("вложенный отказ", """{"state":"success","details":[{"Error\u005fMessage":"refused"}]}""")
        ];
        foreach (string step in new[] { "power", "transport", "blocks", "transported", "all" })
        foreach (var (reason, body) in failures)
        {
            using var refused = new VirtualCougar { Reject = step, RejectBody = body };
            Check(Rejects<InvalidDataException>(() =>
            {
                using var device = refused.ConnectAsync(default).GetAwaiter().GetResult();
                device.SendAsync(fit, default).GetAwaiter().GetResult();
            }) && refused.Disposed && refused.Steps[^1] == step, $"COUGAR · остановка при отказе {step} ({reason})");
        }
        var silent = new VirtualCougar { Stall = "conn" };
        var elapsed = Stopwatch.StartNew();
        Check(Rejects<TimeoutException>(() => silent.ConnectAsync(default).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult())
            && silent.Disposed && elapsed.Elapsed >= TimeSpan.FromSeconds(2.8) && silent.Writes == 1 &&
            silent.Steps.SequenceEqual(["conn"]) && silent.Jpegs == 0 && silent.Overlays == 0 && silent.States == 0,
            "COUGAR · таймаут ответа, закрытие без повторной отправки");
    }

    private static void CheckCougarSession(JungleController controller, string dir)
    {
        controller.SetPreviewMinimized(true);
        var timeout = TimeSpan.FromSeconds(6);
        try
        {
            var hid = new VirtualCougar();
            controller.ConnectUsbAsync(hid).WaitAsync(timeout).GetAwaiter().GetResult();
            Check(SpinWait.SpinUntil(() => controller.Delivered >= 2, timeout) && controller.UsbConnected,
                "COUGAR · два новых подтверждённых кадра настоящей сцены при скрытом окне");
            controller.DisconnectUsbAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            Check(hid.Disposed && hid.Jpegs == controller.Delivered && hid.Overlays == 1 &&
                !controller.HasUsbSession && controller.OutputFailure == null, "COUGAR · штатное отключение контроллера");
            File.WriteAllBytes(Path.Combine(dir, "Cougar-wire.jpg"), hid.Last!);
            var rejected = new VirtualCougar { Reject = "blocks" };
            controller.ConnectUsbAsync(rejected).WaitAsync(timeout).GetAwaiter().GetResult();
            Check(SpinWait.SpinUntil(() => !controller.HasUsbSession, timeout) && rejected.Disposed &&
                controller.OutputFailure is InvalidDataException && controller.Delivered == 0 &&
                rejected.Steps.SequenceEqual(["conn", "power", "transport", "blocks"]),
                "COUGAR · отказ блоков закрывает сеанс до применения файла и не увеличивает счётчик");
            var waiting = new VirtualCougar { Stall = "all" };
            controller.ConnectUsbAsync(waiting).WaitAsync(timeout).GetAwaiter().GetResult();
            waiting.Waiting.Task.WaitAsync(timeout).GetAwaiter().GetResult();
            controller.DisconnectUsbAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            Check(waiting.Disposed && controller.Delivered == 0 && !controller.HasUsbSession && controller.OutputFailure == null,
                "COUGAR · отмена во время STATE, незавершённый кадр не засчитан");
            var opening = new VirtualCougar { Stall = "conn" };
            var connection = controller.ConnectUsbAsync(opening);
            opening.Waiting.Task.WaitAsync(timeout).GetAwaiter().GetResult();
            controller.DisconnectUsbAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            Check(connection.IsCanceled && opening.Disposed && opening.Steps.SequenceEqual(["conn"]) &&
                !controller.HasUsbSession && controller.OutputFailure == null, "COUGAR · отмена подключения до resume");
        }
        finally
        {
            controller.DisconnectUsbAsync().WaitAsync(timeout).GetAwaiter().GetResult();
            controller.SetPreviewMinimized(false);
        }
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
        Check(tools.GetArrayLength() == 19 && tools.EnumerateArray().All(t =>
            t.GetProperty("name").GetString()!.StartsWith("screen_", StringComparison.Ordinal)),
            "MCP · все 19 инструментов доступны в stdio из EXE");
        var state = Tool("screen_get_state", new {}).GetProperty("data");
        var state3d = Tool("screen_get_3d", new {}).GetProperty("data");
        var rev = state3d.GetProperty("revision").GetInt64();
        JsonElement Draft(bool preview) => Tool("screen_draft_3d", new
        {
            session = state3d.GetProperty("session").GetString(), version = 1, expectedRevision = rev, preview,
            scene = JsonSerializer.Serialize(new { version = 1, objects = new[] { new { id="a", shape="box", name="A", color="#ACBBFF" } },
                nodes = new[] { new {id="input",op="map",a="cpu.load",high=100,target="a.metal"} } })
        });
        Check(!Draft(true).GetProperty("data").GetProperty("staged").GetBoolean() && controller.AssistantDraft == null,
            "3D MCP · проверка без записи");
        Check(Draft(false).GetProperty("data").GetProperty("staged").GetBoolean() && controller.AssistantDraft != null &&
            controller.AssistantDraft.Nodes.Single().Target=="a.metal" && controller.Custom == null, "3D MCP · черновик не применяется к экрану");
        Check(!Draft(false).GetProperty("ok").GetBoolean(), "3D MCP · устаревшая ревизия отклонена");
        var bad = Tool("screen_draft_3d", new
        {
            session = state3d.GetProperty("session").GetString(), version = 1, expectedRevision = rev + 1, preview = false,
            scene = JsonSerializer.Serialize(new { version = 1, objects = new[] { new { id="a", shape="box", name="A", color="#ACBBFF", parent="a" } } })
        });
        Check(!bad.GetProperty("ok").GetBoolean() && controller.AssistantDraft?.Objects[0].Parent == null &&
            controller.SceneRevision == rev + 1, "3D MCP · циклический проект не заменяет черновик");
        var payload = Tool("screen_draft_3d", new
        {
            session = state3d.GetProperty("session").GetString(), version = 1, expectedRevision = rev + 1, preview = false,
            scene = JsonSerializer.Serialize(new { version = 1, objects = new[] { new { id="a", shape="box", name="A", color="#ACBBFF",texture="" } } })
        });
        Check(!payload.GetProperty("ok").GetBoolean() && controller.SceneRevision==rev+1,
            "3D MCP · бинарные ресурсы отклонены до декодирования");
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
        if (Directory.EnumerateFileSystemEntries(dir).Any())
            throw new IOException("Для проверки выберите пустой каталог результатов.");
        CheckDisplaySelection();
        CheckCougarPackets();
        CheckCougarTransport();
        CheckSensorGap();
        CheckDataAccess();
        CheckMonitorRoutes();
        CheckThermalright(dir);
        CheckUniversalLayout(dir);
        CheckMonitorOutput(dir);
        CheckCorsair(dir);
        CheckUsbCatalog();
        CheckPanelExport(dir);
        CheckExportUi(dir);
        CheckLocalScene(dir);
        CheckLiveView(dir);
        CheckLiveOutput(dir);
        JungleSceneService.CheckOutputSafety(Check);
        CheckSceneOrientation();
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
            "Профиль без триггеров загружается с пустым списком правил");
        var upgrade = Directory.CreateDirectory(Path.Combine(lockRoot, Guid.NewGuid().ToString("N"))).FullName;
        var oldFile = Path.Combine(upgrade, "settings.json");
        File.Copy(tmp, oldFile);
        var before = File.ReadAllText(oldFile);
        Check(JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) ==
            JsonSerializer.Serialize(JungleController.LoadProfile(tmp)) && File.ReadAllText(oldFile) == before,
            "Импорт настроек и раскладок из settings.json сохраняет исходный файл");
        var v2File = Path.Combine(upgrade, "settings-v2.json");
        var v2Json = JsonSerializer.Serialize(withRules, new JsonSerializerOptions {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
        File.WriteAllText(v2File, v2Json);
        Check(!v2Json.Contains("AdditionalActions") && JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) ==
            JsonSerializer.Serialize(withRules) && File.ReadAllText(v2File) == v2Json,
            "Правила из settings-v2.json имеют приоритет над settings.json и импортируются без изменений");
        var newFile = Path.Combine(upgrade, JungleController.ProfileName);
        var multi = withRules with { Document = withRules.Document with { Triggers = [
            withRules.Document.Triggers[0] with { AdditionalActions = [new("hide","load"), new("layer","waterLevel",80)] },
            ..withRules.Document.Triggers.Skip(1)] } };
        File.WriteAllText(newFile, JsonSerializer.Serialize(multi));
        File.WriteAllText(oldFile, "{\"Settings\":{},\"Document\":{}}");
        File.WriteAllText(v2File, "{\"Settings\":{},\"Document\":{}}");
        Check(JsonSerializer.Serialize(JungleController.LoadCurrentProfile(upgrade)) == JsonSerializer.Serialize(multi),
            "При наличии основного профиля импорт не меняет порядок действий и раскладки");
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
            CheckEditorFeed(controller,dir);
            var selection = new SceneSelection(Scenes.Scene.Read(Scenes.Program.Example), true, true, false);
            controller.SetCustom(selection);
            Check(controller.Custom is { Hardware: false, Demo: true }, "3D · изоляция тестовых сигналов");
            Capture(controller, dir, "studio3d");
            using (var customFrame = WaitFrame(controller))
            {
                var middle = customFrame.GetPixel(480, 240);
                Check(middle.G > middle.R && middle.B > middle.R, "3D · цвет ядра в выходном кадре");
            }
            var modelPath = Path.Combine(dir, "triangle.glb");
            Scenes.Checks.WriteModel(modelPath, 2);
            var imported = new Scenes.Part("test", "mesh", "Model", "#FF6130")
            {
                Geometry = Scenes.Glb.Read(modelPath), Values = new() { ["size"] = 2 }
            };
            controller.SetCustom(new(new(1, [imported]), false, false, true));
            using (var importedFrame = WaitFrame(controller))
            {
                var middle = importedFrame.GetPixel(480, 240);
                Check(middle.R > middle.B && middle.R > middle.G, "GLB · импортированный треугольник на выходе");
                importedFrame.Save(Path.Combine(dir, "imported.png"), ImageFormat.Png);
            }
            controller.SetCustom(new(Scenes.Scene.Read(Scenes.Program.Tide), false, false, true));
            using (var seaFrame = WaitFrame(controller))
            {
                seaFrame.Save(Path.Combine(dir, "lighthouse.png"), ImageFormat.Png);
                foreach (var panel in new[] { InterstellarV4Device.Panel, Pm128Panel.Display, CougarDevice.Panel })
                {
                    var target = panel with { Choice = new DisplayChoice(new string('F',64)) };
                    var composition = new UniversalLayout(panel.NativeSize, panel.IsRound, controller.Layout.Widgets, true);
                    if (panel.NativeSize.Width != panel.NativeSize.Height)
                        Check(composition.Cards.Count == controller.Layout.Widgets.Length &&
                            composition.Cards.All(c => !c.Bounds.IntersectsWith(composition.Scene)),
                            "3D · виджеты вне области модели " + panel.Name);
                    Bitmap? ReadPanel()
                    {
                        var wait = Stopwatch.StartNew();
                        while (wait.Elapsed < TimeSpan.FromSeconds(4))
                        {
                            if (controller.TakeLiveFrame(target, null) is Bitmap b) return b;
                            Thread.Sleep(15);
                        }
                        return null;
                    }
                    using var frame = ReadPanel() ?? throw new TimeoutException(panel.Name);
                    Check(frame.Size == panel.WireSize, "3D · габариты " + panel.Name);
                    frame.Save(Path.Combine(dir, $"sea-{frame.Width}x{frame.Height}.png"), ImageFormat.Png);
                }
                using var square = AdaptiveCanvas.Compose(seaFrame, new("Square", null, new(480,480),
                    RotateFlipType.RotateNoneFlipNone, 30, 60000, 78), 0, [], (_,_,_) => { }, centered:true);
                var center = square.GetPixel(240,240);
                Check(center.R > 150 && center.R > center.B, "3D · центр маяка сохранён при квадратной обрезке");
            }
            controller.SetCustom(new(Scenes.Checks.RigScene(null), false, true, true));
            using (var skinStart = WaitFrame(controller))
            {
                skinStart.Save(Path.Combine(dir,"skin-a.png"),ImageFormat.Png);
                using var skinEnd = WaitFrame(controller,14);
                skinEnd.Save(Path.Combine(dir,"skin-b.png"),ImageFormat.Png);
                int changed = 0;
                for (int x=345; x<600; x+=2)
                for (int y=130; y<325; y+=2)
                    if (Math.Abs(skinStart.GetPixel(x,y).R-skinEnd.GetPixel(x,y).R)>15) changed++;
                Check(changed>200 && !controller.CustomFailed,"3D · деформация GLB меняет кадр OpenGL");
            }
            controller.SetCustom(null);
            Capture(controller, dir, "water-restored");
            Check(controller.Custom == null, "3D · возврат к водоблоку");
            Check(!controller.HasUsbSession && controller.Delivered == 0, "Физический вывод не запускался");
            CheckOutputs(controller, dir);
            CheckCougarSession(controller, dir);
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
