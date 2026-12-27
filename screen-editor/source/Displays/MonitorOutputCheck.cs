#if STUDIO_CHECK
using System.Drawing;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using Stretch = System.Windows.Media.Stretch;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckMonitorOutput(string dir)
    {
        string key = DisplayChoice.KeyFor("win", "synthetic-monitor");
        var choice = new DisplayChoice(key);
        var desktop = new MonitorCatalog.Desktop("left", false, new Rectangle(-320, -80, 320, 240));
        static Bitmap? NoCommitted(long known, out long number) => throw new InvalidOperationException("Подмена кадра «Авто»");
        static Bitmap? NoAdaptive(DisplayProfile profile) => throw new InvalidOperationException("Подмена ручного режима");
        static void NoReset() => throw new InvalidOperationException("Сброс чужого запроса");
        static Bitmap? Read(long known, out long number)
        {
            number = 7;
            return known == number ? null : new Bitmap(960, 480);
        }

        Check(AtlasWindow.SupportsAuto(true, null) && !AtlasWindow.SupportsAuto(false, null) &&
            AtlasWindow.SupportsAuto(false, PanelKind.V4) && AtlasWindow.SupportsAuto(false, PanelKind.Pm128) &&
            AtlasWindow.SupportsAuto(false, PanelKind.Cougar) && AdaptiveCanvas.Supports(CougarDevice.Panel with { Choice = choice }) &&
            !AtlasWindow.SupportsAuto(false, PanelKind.Flow) && !AtlasWindow.SupportsAuto(false, PanelKind.Numeric),
            "Выбор «Авто» на Windows и графических USB, кроме Flow");

        string path = Path.Combine(dir, "work", "monitor-choice.json");
        var store = new DisplayStore(path);
        var (angles, modes) = AtlasWindow.FormatButtons(choice, true, false, store.Save);
        static void Click(Panel panel, int index) =>
            ((Button)panel.Children[index]).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
        static bool Selected(Panel panel, int index) => panel.Children.OfType<Button>()
            .Single(button => AutomationProperties.GetItemStatus(button) == "Выбрано") == panel.Children[index];

        Click(modes, 1);
        Click(angles, 1);
        Check(new DisplayStore(path).Load() == choice with { Adaptive = false, Rotation = 90 } &&
            Selected(modes, 1) && Selected(angles, 1), "Монитор · «Вписать» и последующий поворот запомнены");
        Click(angles, 3);
        Click(modes, 2);
        Check(new DisplayStore(path).Load() == choice with { Adaptive = false, Fill = true, Rotation = 270 },
            "Монитор · обрезка сохраняет угол");
        Click(modes, 0);
        Click(modes, 0);
        var saved = choice with { Rotation = 270 };
        var other = new DisplayChoice(DisplayChoice.KeyFor("usb", "other"), 180, true, false);
        store.Save(other);
        var loaded = new DisplayStore(path);
        var locked = AtlasWindow.FormatButtons(saved, true, true, _ => throw new InvalidOperationException());
        Click(locked.Modes, 1);
        Check(loaded.Load() == other && loaded.Find(key) == saved && Selected(modes, 0) && Selected(angles, 3) &&
            locked.Angles.Children.OfType<Button>().Concat(locked.Modes.Children.OfType<Button>()).All(b => !b.IsEnabled) &&
            AtlasWindow.FormatButtons(choice, false, false, store.Save).Modes.Children.Count == 2,
            "Монитор · повторный выбор «Авто», независимые настройки, блокировка на время показа и два режима Flow");

        byte[] before = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Check(loaded.Load() == null && loaded.ReadFailed && loaded.Error != null && loaded.Find(key) == null,
                "Экраны · отказ чтения не выдаёт прежние параметры за загруженные");
        // The lock is already gone. Neither a default choice nor Forget may replace the unread file.
        loaded.Save(choice);
        loaded.Save(null);
        Check(loaded.Error != null && loaded.Find(key) == null && File.ReadAllBytes(path).SequenceEqual(before),
            "Экраны · выбор и забывание заблокированы до успешного чтения обоих профилей");
        var reselected = AtlasWindow.CheckDisplayReselection(path, loaded, choice, Check);
        Check(reselected == saved && !loaded.ReadFailed && loaded.Error == null && loaded.Find(other.Key) == other,
            "Экраны · повторный выбор восстановил оба профиля до сохранения");
        loaded.Save(reselected);
        var verified = new DisplayStore(path);
        Check(verified.Load() == saved && verified.Find(other.Key) == other,
            "Экраны · повторный выбор сохранил параметры соседнего дисплея");

        string legacy = Path.Combine(dir, "work", "legacy-choice.json");
        string damaged = Path.Combine(dir, "work", "invalid-choice.json");
        File.WriteAllText(legacy, JsonSerializer.Serialize(other));
        var inaccessible = new DisplayStore(Path.GetDirectoryName(path)!, legacy);
        Check(inaccessible.Load() == null && inaccessible.ReadFailed && inaccessible.Find(other.Key) == null,
            "Экраны · недоступный путь к файлу не разрешает переход на старый профиль");
        string duplicate = JsonSerializer.Serialize(new { Version = 2, SelectedKey = key, Screens = new[] { saved, saved } });
        File.WriteAllText(damaged, duplicate);
        var invalid = new DisplayStore(damaged, legacy);
        invalid.Save(choice);
        Check(invalid.ReadFailed && invalid.Find(key) == null && invalid.Find(other.Key) == null &&
            invalid.Load() == null && invalid.ReadFailed && File.ReadAllText(damaged) == duplicate,
            "Экраны · повреждённый файл не заменяется первым сохранением, частичным списком или старой копией");
        new DisplayStore(path).Save(null);
        Check(verified.Load() == null && verified.Error == null && verified.Find(key) == null && verified.Find(other.Key) == other,
            "Экраны · забывание при первом обращении удаляет только выбранный профиль");

        foreach (var (w, h) in new[]
        {
            (128, 64), (159, 240), (240, 159), (497, 6000), (6000, 497), (1, 8192), (int.MaxValue, 1)
        })
        {
            var target = desktop with { Bounds = new Rectangle(-w, 0, w, h) };
            bool reset = false;
            using (var fit = new MonitorOutput(target, key, saved, Read, NoAdaptive, () => reset = true))
                Check(fit.Profile == null && fit.ViewRotation == saved.Rotation && fit.Scaling == Stretch.Uniform &&
                    fit.Buffer.PixelWidth == 960 && fit.Buffer.PixelHeight == 480 && fit.Tick() && !fit.Tick(),
                    $"Монитор · {w}×{h}, сторона кадра меньше 160 → «Вписать» с сохранением поворота");
            using var crop = new MonitorOutput(target, key, saved with { Fill = true }, Read, NoAdaptive, NoReset);
            Check(!reset && crop.Scaling == Stretch.UniformToFill && crop.Tick(),
                $"Монитор · {w}×{h}, без сброса чужого кадра, явная обрезка сохранена");
        }

        using var background = new Bitmap(960, 480);
        using (var g = Graphics.FromImage(background)) g.Clear(Color.White);
        Bitmap Scene(DisplayProfile profile) =>
            AdaptiveCanvas.Compose(background, profile, 0, [], (_, _, _) => throw new InvalidOperationException());
        foreach (var (w, h, width, height) in new[]
        {
            (160, 160, 160, 160), (319, 241, 319, 241), (480, 1280, 480, 1280), (1920, 1920, 1920, 1920),
            (3840, 2160, 1920, 1080), (2160, 3840, 1080, 1920), (3440, 1440, 1920, 804),
            (500, 6000, 160, 1920), (6000, 500, 1920, 160), (int.MaxValue, int.MaxValue, 1920, 1920)
        })
        {
            var target = desktop with { Bounds = new Rectangle(-w, 0, w, h) };
            using var output = new MonitorOutput(target, key, saved, NoCommitted, Scene, () => { });
            Check(output.Profile is { Name: "Windows", Rotation: RotateFlipType.RotateNoneFlipNone } profile &&
                ReferenceEquals(profile.Choice, saved) && profile.NativeSize == new Size(width, height) &&
                profile.WireSize == profile.NativeSize && output.Buffer.PixelWidth == width &&
                output.Buffer.PixelHeight == height && output.Buffer.DpiX == 96 && output.Buffer.DpiY == 96 &&
                output.ViewRotation == 0 && output.Scaling == Stretch.Fill && output.Tick(),
                $"Монитор · физические границы {w}×{h} → кадр {width}×{height}");
        }

        bool Refused(MonitorCatalog.Desktop target, DisplayChoice selection) =>
            Rejects<InvalidOperationException>(() =>
            {
                using var output = new MonitorOutput(target, key, selection, NoCommitted, NoAdaptive, () => { });
            });
        Check(Refused(desktop with { Primary = true }, choice) &&
            Refused(desktop with { Bounds = new(-5, -5, 10, 10) }, choice) &&
            Refused(desktop with { Bounds = Rectangle.Empty }, choice) &&
            Refused(desktop, other) && Refused(desktop, choice with { Rotation = 45 }),
            "Монитор · исключены основной экран, начало координат, пустая область, чужой выбор и неверный угол");

        foreach (int angle in new[] { 0, 90, 180, 270 })
        {
            var mounted = choice with { Rotation = angle };
            Bitmap Take(DisplayProfile profile) => AdaptiveCanvas.Compose(background, profile, 180,
                [new StudioDocument().Work.Widgets[0]], (canvas, _, _) => canvas.SetPixel(0, 0, Color.Red));
            using var output = new MonitorOutput(desktop, key, mounted, NoCommitted, Take, () => { });
            int x = angle is 90 or 180 ? 319 : 0, y = angle is 180 or 270 ? 239 : 0;
            byte[] pixel = new byte[4];
            bool shown = output.Tick();
            output.Buffer.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixel, 4, 0);
            Check(shown && output.ViewRotation == 0 && pixel[2] == 255 && pixel[1] == 0 && pixel[0] == 0,
                $"Монитор · метка повёрнута на {angle}° один раз, общий угол USB проигнорирован");

            foreach (bool fill in new[] { false, true })
            {
                // Older saved monitor choices can have both Fill and Adaptive set.
                using var manual = new MonitorOutput(desktop, key, mounted with { Adaptive = fill, Fill = fill },
                    Read, NoAdaptive, NoReset);
                Check(manual.Profile == null && manual.ViewRotation == angle &&
                    manual.Scaling == (fill ? Stretch.UniformToFill : Stretch.Uniform) && manual.Tick() && !manual.Tick(),
                    $"Монитор · {(fill ? "обрезка" : "вписывание")} {angle}° в WPF, только новый подтверждённый кадр");
            }
        }

        int reads = 0, resets = 0;
        Bitmap? pending = null;
        Bitmap? Next(DisplayProfile profile) { reads++; return Interlocked.Exchange(ref pending, null); }
        void Reset() { resets++; pending?.Dispose(); pending = null; }
        using var first = new MonitorOutput(desktop, key, choice, NoCommitted, Next, Reset);
        pending = new Bitmap(240, 320);
        bool wrongSize = first.Tick();
        pending = new Bitmap(320, 240);
        first.Dispose();
        first.Dispose();
        using var next = new MonitorOutput(desktop, key, choice, NoCommitted, Next, Reset);
        Check(!wrongSize && !first.Tick() && !next.Tick() && reads == 2 && resets == 1 && first.Buffer != next.Buffer,
            "Монитор · неверный размер отклонён, повторный стоп и быстрый перезапуск не возвращают старый кадр");
        next.Dispose();
        MonitorOutput? interrupted = null;
        interrupted = new MonitorOutput(desktop, key, choice, NoCommitted, _ =>
        {
            if (interrupted!.Tick()) throw new InvalidOperationException();
            interrupted.Dispose();
            return new Bitmap(320, 240);
        }, Reset);
        using (interrupted)
            Check(!interrupted.Tick() && !interrupted.Tick() && resets == 3,
                "Монитор · вложенный Tick и поздний ответ после остановки не публикуются");
    }
}

internal partial class AtlasWindow
{
    internal static DisplayChoice CheckDisplayReselection(string path, DisplayStore store, DisplayChoice fallback,
        Action<bool, string> check)
    {
        var controller = new JungleController(new StudioDocument(), out _);
        var window = new AtlasWindow(controller, isolated: true) { displayStore = store };
        try
        {
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                window.RememberTarget(fallback.Key);
                window.UpdateOutput();
                string notice = window.NoticeText.Text;
                check(window.displayChoice == fallback && store.ReadFailed && store.Error != null &&
                    notice.StartsWith(store.Error, StringComparison.Ordinal) && notice.Contains("не сохраняется") &&
                    notice.Contains("«Обновить список»"),
                    "Экраны · при повторном отказе Atlas предупреждает о временном выборе");
            }
            window.RememberTarget(fallback.Key);
            window.UpdateOutput();
            check(window.NoticeText.Text.Length == 0, "Экраны · при успешном чтении Atlas снимает предупреждение");
            return window.displayChoice ?? throw new InvalidOperationException("Нет повторного выбора экрана");
        }
        finally
        {
            window.Close();
            controller.ShutdownAsync().GetAwaiter().GetResult();
        }
    }
}
#endif
