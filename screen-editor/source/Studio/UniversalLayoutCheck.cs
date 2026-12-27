#if STUDIO_CHECK
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckUniversalLayout(string dir)
    {
        var choice = new DisplayChoice(new string('A', 64));
        DisplayProfile Panel(int w, int h, bool round = false, string name = "LCD") =>
            new DisplayProfile(name, null, new Size(w, h), RotateFlipType.RotateNoneFlipNone,
                15, 128000, 82, round) { Choice = choice };

        var layout = StudioLayout.DemoWork();
        var demo = layout.Widgets;
        foreach (var kind in new[] { "weather", "fps", "freq", "load", "text" })
            layout = layout with { Widgets = [..layout.Widgets, StudioCatalog.Create(kind, layout)] };
        StudioWidget[] full = [..layout.Widgets, ..layout.Widgets.Select(w =>
            w with { Id = w.Id + "2", Opacity = 75, ShowCover = w.Kind != "music" })];
        var noCpu = full.Select(w => w.Kind == "cpu" ? w with { Kind = "load" } : w).ToArray();
        var sample = Panel(320, 240);
        var cougar = CougarDevice.Panel with { Choice = choice };
        Check(StudioCatalog.Validate(new StudioDocument { Work = layout with { Widgets = full } }) == null &&
            !AdaptiveCanvas.Supports(Panel(960, 480, name: "Jungle Leopard Pro Flow 360")) &&
            !AdaptiveCanvas.Supports(Panel(960, 480, name: "Flow")) &&
            AdaptiveCanvas.Supports(Panel(960, 480, name: "Windows")) &&
            !AdaptiveCanvas.Supports(sample with { Choice = null }) &&
            !AdaptiveCanvas.Supports(sample with { Choice = choice with { Adaptive = false } }) &&
            !AdaptiveCanvas.Supports(sample with { Choice = choice with { Fill = true } }) &&
            !AdaptiveCanvas.Supports(Panel(159, 240)) && !AdaptiveCanvas.Supports(Panel(240, 2561)),
            "Авто · границы профиля, Flow и ручные режимы");

        DisplayProfile[] shapes = [
            Panel(160, 160, true), Panel(160, 160), Panel(161, 239), Panel(240, 240, true),
            Panel(240, 240), Panel(360, 360, true), Panel(480, 480), Panel(480, 480, true),
            Panel(320, 240), Panel(240, 320), Panel(480, 1280), Panel(1280, 480), Panel(960, 320),
            cougar, Panel(1080, 1920, name: "Windows"), Panel(1920, 1080, name: "Windows"),
            Panel(160, 2560), Panel(2560, 160), Panel(2560, 2560, true), Panel(801, 799, true)
        ];
        foreach (var profile in shapes)
        for (int count = 0; count <= full.Length; count++)
        {
            VerifyCards(profile, full[..count]);
            VerifyCards(profile, noCpu[..count]);
        }
        Check(shapes.All(AdaptiveCanvas.Supports),
            "Авто · 0–16 карточек, границы круга, пропорции, крупный CPU без дублей и пересечений");

        using var field = new Bitmap(960, 480);
        using (var g = Graphics.FromImage(field))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Red, 656, 200, 80, 80); // Square at the center of the chamber.
        }
        bool Covered(DisplayProfile profile)
        {
            using var frame = AdaptiveCanvas.Compose(field, profile, 0, [], (_, _, _) => throw new InvalidOperationException());
            bool Blank(int x, int y) => frame.GetPixel(x, y).GetBrightness() < .25;
            bool Red(int x, int y) => frame.GetPixel(x, y) is { R: > 200, G: < 128 };
            var plan = new UniversalLayout(profile.NativeSize, profile.IsRound, []);
            int cx = plan.Scene.X + (int)((696 - plan.Source.X) * plan.Scene.Width / plan.Source.Width);
            int cy = plan.Scene.Y + plan.Scene.Height / 2;
            int width = Enumerable.Range(0, frame.Width).Count(x => Red(x, cy));
            int height = Enumerable.Range(0, frame.Height).Count(y => Red(cx, y));
            return frame.Size == profile.NativeSize && Math.Abs(width - height) <= 2 &&
                width >= Math.Min(frame.Width, frame.Height) / 6 - 1 &&
                !Enumerable.Range(0, frame.Width).Any(x => Blank(x, 0) || Blank(x, frame.Height - 1)) &&
                !Enumerable.Range(0, frame.Height).Any(y => Blank(0, y) || Blank(frame.Width - 1, y));
        }
        Check(shapes.All(Covered), "Авто · все четыре края заполнены без виджетов, квадрат на CPU не растянут");

        int[] angles = [0, 90, 180, 270];
        foreach (int mount in angles)
        foreach (int usb in new[] { 0, 180 })
        {
            var mounted = sample with { Choice = choice with { Rotation = mount } };
            Check(angles.All(wire => CorrectRotation(field, mounted with { Rotation = (RotateFlipType)(wire / 90) },
                    demo[0], usb, mount + usb, wire)) &&
                CorrectRotation(field, mounted with { Name = "Windows" }, demo[0], usb, mount, 0),
                $"Авто · монтаж {mount}°, USB {usb}°, транспорт 0/90/180/270 по пикселям, Windows без поворота USB");
        }

        using var background = new Bitmap(Path.Combine(AppContext.BaseDirectory, "assets", "live-scenes", "jungle", "base.png"));
        using var music = new StudioMusic(true);
        using var game = new StudioGame(true);
        music.SetEnabled(true);
        game.SetEnabled(true);
        JungleSceneService.CheckPanelDelivery(choice, sample, music, game, Check);
        Bitmap? scratch = null;
        try
        {
            Save(Panel(240, 240, true), demo);
            Save(Panel(240, 240), demo);
            Save(Panel(480, 480, true), layout.Widgets);
            Save(Panel(480, 480), full);
            Save(Panel(320, 240), StudioLayout.Default("game").Widgets);
            Save(cougar, demo);
            Save(cougar, layout.Widgets);
            Save(Panel(1080, 1920, name: "Windows"), layout.Widgets);
            Save(Panel(1920, 1080, name: "Windows"), full);
            Save(Panel(160, 160, true), full);
        }
        finally { scratch?.Dispose(); }

        void Save(DisplayProfile profile, StudioWidget[] widgets)
        {
            string name = $"Auto-{profile.NativeSize.Width}x{profile.NativeSize.Height}" +
                (profile.IsRound ? "-round" : "") + $"-{widgets.Length}";
            var seen = new HashSet<string>();
            using var frame = AdaptiveCanvas.Compose(background, profile, 0, widgets, (canvas, widget, bounds) =>
            {
                using var before = canvas.Clone(bounds, PixelFormat.Format32bppRgb);
                JungleSceneService.RenderWidget(canvas, widget, bounds, new(64, 5400, 32, "qa"),
                    JungleWeatherReadout.FromCode(18, 2), music, game, ref scratch);
                int changed = 0;
                for (int y = 0; y < bounds.Height; y += Math.Max(1, bounds.Height / 32))
                for (int x = 0; x < bounds.Width; x += Math.Max(1, bounds.Width / 64))
                    if (Math.Abs(before.GetPixel(x, y).GetBrightness() -
                        canvas.GetPixel(bounds.X + x, bounds.Y + y).GetBrightness()) > .05) changed++;
                if (!seen.Add(widget.Id) || changed < 3)
                    throw new InvalidOperationException($"{name} · {widget.Id} пропущен или нарисован повторно");
            });
            if (profile == cougar)
            {
                using var jpeg = new PanelJpeg();
                var bytes = jpeg.Encode(frame, profile.JpegQuality, profile.MaxJpegBytes)
                    ?? throw new InvalidDataException(name);
                JpegFrame.Validate(bytes, profile);
                Check(profile.SendOnChange && frame.Size == new Size(1920, 462),
                    $"COUGAR · Авто, JPEG 1920×462, SendOnChange, число виджетов — {widgets.Length}");
            }
            using var visible = new Bitmap(frame.Width, frame.Height);
            using (var g = Graphics.FromImage(visible))
            {
                using var circle = new GraphicsPath();
                if (profile.IsRound)
                {
                    circle.AddEllipse(0, 0, frame.Width, frame.Height);
                    g.SetClip(circle);
                }
                g.DrawImageUnscaled(frame, 0, 0);
            }
            visible.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
            Check(seen.SetEquals(widgets.Select(w => w.Id)), name + " · видны все виджеты");
        }
    }

    private static void VerifyCards(DisplayProfile profile, StudioWidget[] widgets)
    {
        var size = profile.NativeSize;
        var plan = new UniversalLayout(size, profile.IsRound, widgets);
        var scene = plan.Scene;
        var source = plan.Source;
        var screen = new Rectangle(Point.Empty, size);
        int d = Math.Min(size.Width, size.Height);
        if (!screen.Contains(scene) || Math.Abs(scene.Width / source.Width - scene.Height / source.Height) > .001 ||
            source.Left < -.01 || source.Top < -.01 || source.Right > 960.01 || source.Bottom > 480.01)
            throw new InvalidOperationException($"Обрезка сцены · {size}");
        var remaining = widgets.ToHashSet();
        var occupied = new List<Rectangle>();
        foreach (var (widget, box) in plan.Cards)
        {
            int dx = Math.Max(Math.Abs(2 * box.Left - size.Width), Math.Abs(2 * box.Right - size.Width));
            int dy = Math.Max(Math.Abs(2 * box.Top - size.Height), Math.Abs(2 * box.Bottom - size.Height));
            if (!remaining.Remove(widget) || box.Width < 2 || box.Height < 2 || !screen.Contains(box) ||
                occupied.Any(box.IntersectsWith) || profile.IsRound && dx * dx + dy * dy >= d * d ||
                widget.Kind == "cpu" && widget.Id == "cpu" && (box.Width >= 2 * box.Height || box.Width < d * .3))
                throw new InvalidOperationException($"Геометрия · {size}, {widgets.Length}, {widget.Id}, {box}");
            occupied.Add(box);
        }
        if (remaining.Count != 0) throw new InvalidOperationException("Потерян виджет");
    }

    private static bool CorrectRotation(Bitmap field, DisplayProfile profile, StudioWidget widget,
        int usb, int expectedMount, int expectedWire)
    {
        Color[] colors = [Color.Red, Color.Lime, Color.Blue, Color.Yellow];
        static Point[] Corners(Bitmap bitmap) =>
            [new(0, 0), new(bitmap.Width - 1, 0), new(bitmap.Width - 1, bitmap.Height - 1), new(0, bitmap.Height - 1)];
        using var frame = AdaptiveCanvas.Compose(field, profile, usb, [widget], (canvas, _, _) =>
        {
            if (canvas.Size != (expectedMount % 180 == 0 ? new Size(320, 240) : new Size(240, 320)))
                throw new InvalidOperationException("Ориентация до передачи");
            var points = Corners(canvas);
            for (int i = 0; i < 4; i++) canvas.SetPixel(points[i].X, points[i].Y, colors[i]);
        });
        var corners = Corners(frame);
        for (int i = 0; i < 4; i++)
        {
            var p = corners[(i + (expectedMount + expectedWire) / 90) % 4];
            if (frame.Size != profile.WireSize || frame.GetPixel(p.X, p.Y).ToArgb() != colors[i].ToArgb())
                return false;
        }
        return true;
    }
}

// Drive the real publication path synchronously, without a render thread, sensors or a profile on disk.
internal sealed partial class JungleController
{
    internal JungleController(StudioDocument testDocument, out JungleSceneService renderer)
    {
        IsDemo = true;
        settingsPath = string.Empty;
        telemetry = new();
        document = testDocument;
        options = new();
        saved = new(options, document);
        renderer = scene = new(() => Options, ReadCpu, this);
    }
}

internal sealed partial class JungleSceneService
{
    internal static void CheckPanelDelivery(DisplayChoice choice, DisplayProfile usb, StudioMusic music,
        StudioGame game, Action<bool, string> check)
    {
        var owner = new JungleController(new StudioDocument { Work = new() }, out var scene);
        var desktop = new MonitorCatalog.Desktop("test", false, new Rectangle(-320, 0, 320, 240));
        MonitorOutput Open() => new(desktop, choice.Key, choice, owner.OutputFrame,
            owner.TakeMonitorFrame, owner.ForgetMonitorFrame);
        Bitmap Prepared() => scene.prepared?.Image ?? throw new InvalidOperationException("Нет кадра Windows");
        var pixels = new byte[NativeSize.Width * NativeSize.Height * 4];
        void Publish(byte marker, bool provisional = false)
        {
            // RGBA before PublishFrame, BGRX in the monitor buffer.
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(0xff000000u | marker);
            var layout = owner.Layout;
            scene.PublishFrame(pixels, default, null, provisional, layout, music, game,
                layout, owner.Options, scene.pauseEpoch);
        }
        static bool Shows(MonitorOutput output, byte marker)
        {
            if (!output.Tick()) return false;
            byte[] pixel = new byte[4];
            output.Buffer.CopyPixels(new System.Windows.Int32Rect(160, 120, 1, 1), pixel, 4, 0);
            return pixel[2] == marker;
        }
        static bool Disposed(Bitmap image)
        {
            try { _ = image.Width; return false; }
            catch (Exception e) when (e is ArgumentException or ObjectDisposedException) { return true; }
        }

        try
        {
            using var first = Open();
            check(!first.Tick(), "Авто · Windows ждёт первую публикацию");
            Publish(1);
            var superseded = Prepared();
            Publish(2);
            check(Shows(first, 2), "Авто · Windows получает второй из двух кадров между Tick");
            check(Disposed(superseded), "Авто · вытесненный кадр освобождён");
            for (byte i = 3; i <= 32; i++) Publish(i);
            check(Shows(first, 32) && !first.Tick(), "Авто · Windows получает последний из 30 кадров один раз");
            Publish(33);
            Publish(34, provisional: true);
            check(Shows(first, 33) && !first.Tick(), "Авто · пробная погода не заменяет подтверждённый кадр");

            Publish(35);
            // Stop between PreparePanel and the scene commit, then close with a frame in flight.
            using (var blank = new Bitmap(NativeSize.Width, NativeSize.Height))
                scene.PreparePanel(blank, owner.Layout, owner.Options, scene.pauseEpoch, default, null, music, game);
            var unfinished = Prepared();
            using var held = owner.TakeMonitorFrame(first.Profile!);
            check(held?.GetPixel(160, 120).R == 35 && !first.Tick(),
                "Авто · до завершения публикации доступен только предыдущий кадр");
            var oldRequest = scene.request!;
            first.Dispose();
            Publish(36);
            using var next = Open();
            check(!next.Tick() && Disposed(unfinished) && held?.GetPixel(160, 120).R == 35,
                "Авто · перезапуск очищает очередь и сохраняет переданный потребителю кадр");
            // A composition started before ForgetPanel can finish after the same profile reopens.
            using var late = new Bitmap(320, 240);
            scene.FinishPanel(oldRequest, new(late, owner.Layout, scene.pauseEpoch));
            Publish(0, provisional: true);
            check(Disposed(late) && !next.Tick(), "Авто · поздний ответ старого запроса отброшен после сброса");
            Publish(37);
            scene.SetPaused(true);
            scene.SetPaused(false);
            check(!next.Tick(), "Авто · после паузы нет кадра предыдущей эпохи");
            Publish(38);
            owner.ApplyOptions(owner.Options with { DemoTemperature = 70 });
            check(!next.Tick(), "Авто · смена настроек сбрасывает готовый кадр");
            Publish(39);
            check(owner.EditLayout(l => l.WithValue("waterLevel", .5)) && !next.Tick(),
                "Авто · после правки раскладки прежний кадр недоступен");
            Publish(40);
            check(Shows(next, 40), "Авто · после сбросов приходит свежий кадр");

            Publish(41);
            var previous = Prepared();
            Publish(42);
            var newest = Prepared();
            scene.ForgetPanel();
            check(Disposed(previous) && Disposed(newest) && !next.Tick(),
                "Авто · ForgetPanel освобождает оба кадра и исключает повторную выдачу");

            Publish(43);
            using var stale = owner.TakeMonitorFrame(usb);
            Publish(44);
            Publish(45);
            using var ready = owner.TakeMonitorFrame(usb);
            Publish(46);
            using var unsolicited = owner.TakeMonitorFrame(usb);
            check(stale == null && ready?.GetPixel(160, 120).R == 44 && unsolicited == null,
                "Авто · смена профиля очищает ответ, USB готовит один кадр на запрос");
        }
        finally
        {
            scene.ForgetPanel();
            scene.latest?.Dispose();
            scene.spare?.Dispose();
            owner.ShutdownAsync().GetAwaiter().GetResult();
        }
    }
}
#endif
