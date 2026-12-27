#if STUDIO_CHECK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Bitmap = System.Drawing.Bitmap;
using Color = System.Drawing.Color;
using PixelSize = System.Drawing.Size;
using Rectangle = System.Drawing.Rectangle;
using RotateFlipType = System.Drawing.RotateFlipType;

namespace JungleScreen;

internal static partial class StudioCheck
{
    // Routed keyboard input without showing a window or sending system keystrokes.
    private sealed class LiveKeySource : PresentationSource
    {
        public override Visual RootVisual { get; set; } = new DrawingVisual();
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    static partial void CheckLiveView(string dir)
    {
        var controller = new JungleController(new StudioDocument(), out _);
        DisplayProfile profile;
        try
        {
            var editor = new AtlasWindow(controller, isolated: true);
            try { profile = editor.CheckLiveForm(dir, Check); }
            finally { editor.Close(); }
        }
        finally { controller.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }

        static bool Placed(PixelSize frame, Rectangle work, double zoom, Point? at, Rectangle expected)
        {
            var rect = LiveView.Placement(frame, work, new DpiScale(zoom, zoom), at);
            return Math.Abs(rect.X * zoom - expected.X) < .001 && Math.Abs(rect.Y * zoom - expected.Y) < .001 &&
                Math.Abs(rect.Width * zoom - expected.Width) < .001 && Math.Abs(rect.Height * zoom - expected.Height) < .001;
        }
        Check(new[] { 1, 1.25, 1.5, 1.75, 2 }.All(zoom =>
            Placed(new(960, 480), new(-1600, 40, 1600, 900), zoom, null, new(-1280, 250, 960, 480)) &&
            Placed(new(319, 241), new(-1600, 40, 1600, 900), zoom, new(1, -30), new(-319, 40, 319, 241)) &&
            Placed(new(1920, 1080), new(40, 0, 1280, 800), zoom, null, new(40, 40, 1280, 720)) &&
            Placed(new(1080, 1920), new(0, -640, 800, 640), zoom, new(-50, 0), new(0, -640, 360, 640))),
            "Живой экран · DPI 100–200 %, физические пиксели, отрицательные координаты и вписывание по обеим осям");

        var view = new LiveView(profile);
        var image = (Image)view.Content;
        bool closed = false;
        view.Closed += (_, _) => closed = true;
        bool Empty() => image.Visibility == Visibility.Hidden && image.Source == null;
        bool Pixel(int x, int y, Color expected)
        {
            if (image.Visibility != Visibility.Visible || image.Source is not WriteableBitmap data) return false;
            byte[] bytes = new byte[4];
            data.CopyPixels(new Int32Rect(x, y, 1, 1), bytes, 4, 0);
            return bytes[0] == expected.B && bytes[1] == expected.G && bytes[2] == expected.R;
        }
        try
        {
            Check(Empty() && view.Title == LiveView.CaptureTitle && view.Title.Length > 0 &&
                view.WindowStyle == WindowStyle.None && view.ResizeMode == ResizeMode.NoResize &&
                image.Stretch == Stretch.Uniform && image.LayoutTransform.Value.IsIdentity,
                "Живой экран · окно захвата без рамки и кнопок, изображение скрыто до первого кадра");
            using var wrong = new Bitmap(160, 160);
            view.Present(wrong);
            bool rejected = Empty();
            using var scene = new Bitmap(960, 480);
            var widget = new StudioDocument().Work.Widgets[0];
            using (var frame = AdaptiveCanvas.Compose(scene, profile, 180, [widget],
                (canvas, _, _) => canvas.SetPixel(0, 0, Color.Red)))
            {
                view.Present(frame);
                var buffer = image.Source;
                frame.SetPixel(318, 0, Color.Lime);
                Check(rejected && frame.Size == new PixelSize(319, 241) && Pixel(318, 0, Color.Red),
                    "Живой экран · неверный размер отклонён, метка повёрнута на 90° один раз, Bitmap сразу доступен владельцу");
                view.Present(frame);
                Check(buffer == image.Source && Pixel(318, 0, Color.Lime),
                    "Живой экран · повторная синхронная копия в тот же буфер");
            }
            bool retained = Pixel(318, 0, Color.Lime);
            view.Present(wrong);
            Check(retained && Empty(), "Живой экран · освобождение исходника безопасно, чужой размер гасит старый кадр");
            using var last = new Bitmap(319, 241);
            view.Present(last);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, new LiveKeySource(), 0, Key.Escape)
                { RoutedEvent = Keyboard.KeyDownEvent };
            view.RaiseEvent(escape);
            view.Present(last);
            Check(escape.Handled && closed && Empty() && last.Width == 319,
                "Живой экран · Esc очищает окно, опоздавший кадр не возвращает изображение");
        }
        finally { if (!closed) view.Close(); }
    }
}

internal partial class AtlasWindow
{
    internal DisplayProfile CheckLiveForm(string dir, Action<bool, string> check)
    {
        static void Click(UIElement element) => element.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Selected(UIElement element) => AutomationProperties.GetItemStatus(element) == "Выбрано";
        var calls = new List<(DisplayProfile Profile, bool Url)>();
        LiveForm Open()
        {
            ShowLiveForm((profile, url) => calls.Add((profile, url)));
            return PopupBody.Children.OfType<LiveForm>().Single();
        }
        void Snapshot(string name, bool compact)
        {
            PopupBox.Padding = compact ? new Thickness(13) : new Thickness(20, 16, 20, 20);
            PopupBox.Measure(new Size(560, compact ? 442 : 720));
            PopupBox.Arrange(new Rect(PopupBox.DesiredSize));
            if (compact) PopupScroll.ScrollToBottom();
            PopupBox.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(PopupBox.ActualWidth),
                (int)Math.Ceiling(PopupBox.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(PopupBox);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(dir, name));
            png.Save(file);
        }

        var form = Open();
        Snapshot("live-window.png", false);
        check(Selected(form.Outputs.Children[0]) && Selected(form.Shapes.Children[0]) &&
            form.Profile is { IsRound: false, NativeSize: { Width: 960, Height: 480 } } &&
            form.Warning.Text.Contains("датчиков") && form.Start.IsEnabled && form.PixelsY.ActualWidth > 100 &&
            form.Presets.ActualWidth > 400 && !Page.IsEnabled && calls.Count == 0,
            "Живой экран · выбор окна, предупреждение о данных и поля в штатном диалоге без автозапуска");
        foreach (int shape in new[] { 0, 1 })
        {
            Click(form.Shapes.Children[shape]);
            var sizes = new HashSet<PixelSize>();
            foreach (Button button in form.Presets.Children)
            {
                Click(button);
                if (form.Profile is not { Name: "Windows", Choice: { Valid: true, Adaptive: true, Fill: false, Rotation: 0 },
                    Rotation: RotateFlipType.RotateNoneFlipNone } profile || !AdaptiveCanvas.Supports(profile) ||
                    profile.NativeSize != profile.WireSize || profile.IsRound != (shape == 1) ||
                    profile.IsRound && profile.NativeSize.Width != profile.NativeSize.Height ||
                    !sizes.Add(profile.NativeSize) || !Selected(button) || !form.Start.IsEnabled)
                    throw new InvalidOperationException("Живой экран · профиль пресета");
            }
            check(sizes.Count == 8 && Selected(form.Shapes.Children[shape]) && (shape == 1
                ? sizes.Contains(new(480, 480)) : sizes.Contains(new(480, 1280)) && sizes.Contains(new(1920, 1080))),
                $"Живой экран · {((Button)form.Shapes.Children[shape]).Content}, восемь пресетов Windows в режиме «Авто»");
        }
        void Invalid(TextBox field)
        {
            foreach (string text in new[] { "", "0", "159", "-400", "320.5", "x", "2147483648" })
            {
                field.Text = text;
                Click(form.Start);
                if (form.Profile != null || form.Start.IsEnabled || form.Status.Foreground != Danger ||
                    field.BorderBrush != Danger || AutomationProperties.GetHelpText(field) != form.Status.Text || calls.Count != 0)
                    throw new InvalidOperationException("Живой экран · недопустимый размер");
            }
            field.Text = "160";
        }
        Invalid(form.Diameter);
        form.Diameter.Text = "379";
        Click(form.Shapes.Children[0]);
        Invalid(form.PixelsX);
        Invalid(form.PixelsY);
        bool lower = form.Profile?.NativeSize == new PixelSize(160, 160);
        form.PixelsX.Text = "6000";
        form.PixelsY.Text = "497";
        Snapshot("live-error.png", true);
        bool blocked = !form.Start.IsEnabled && form.Profile == null &&
            form.PixelsY.BorderBrush == Danger && form.PixelsX.BorderBrush != Danger;
        form.PixelsY.Text = "500";
        bool edge = form.Profile?.NativeSize == new PixelSize(1920, 160) && form.PixelsY.BorderBrush != Danger;
        form.PixelsX.Text = "3840";
        form.PixelsY.Text = "2160";
        check(lower && blocked && edge && form.Profile?.NativeSize == new PixelSize(1920, 1080) &&
            form.Status.Text.Contains("1920 × 1080") && !form.Presets.Children.Cast<UIElement>().Any(Selected),
            "Живой экран · ошибка ввода, минимум 160 после масштабирования, 4K → 1920 × 1080 без ложного пресета");
        form.PixelsX.Text = "319";
        form.PixelsY.Text = "241";
        foreach (int angle in new[] { 90, 180, 270, 0, 90 })
        {
            Click(form.Angles.Children[angle / 90]);
            if (!Selected(form.Angles.Children[angle / 90]) || form.Profile?.Choice?.Rotation != angle ||
                form.Profile.WireSize != new PixelSize(319, 241) || form.Profile.Rotation != RotateFlipType.RotateNoneFlipNone)
                throw new InvalidOperationException("Живой экран · поворот сцены изменил геометрию транспорта");
        }
        Click(form.Shapes.Children[1]);
        Click(form.Outputs.Children[1]);
        Snapshot("live-url-compact.png", true);
        var top = form.Start.TranslatePoint(new Point(), PopupScroll).Y;
        check(form.Profile is { IsRound: true, NativeSize: { Width: 379, Height: 379 }, Choice.Rotation: 90 } &&
            Selected(form.Outputs.Children[1]) && form.Warning.Text.Contains("URL") && form.Warning.Text.Contains("датчиков") &&
            top >= 0 && top + form.Start.ActualHeight <= PopupScroll.ActualHeight + 1 && form.Start.ActualWidth > 100,
            "Живой экран · возврат к своему диаметру, предупреждение URL и доступный запуск при малой высоте");
        Click(form.Outputs.Children[0]);
        Click(form.Shapes.Children[0]);
        Click(form.Start);
        Click(form.Start);
        check(calls.Count == 1 && !calls[0].Url && calls[0].Profile.NativeSize == new PixelSize(319, 241) &&
            calls[0].Profile.Choice?.Rotation == 90 && Page.IsEnabled && Overlay.Visibility == Visibility.Collapsed,
            "Живой экран · четыре угла, восстановлены размеры прямоугольника, окно передано один раз с false");
        form = Open();
        Click(form.Outputs.Children[1]);
        Click(form.Shapes.Children[1]);
        Click(form.Start);
        check(calls.Count == 2 && calls[1].Url && calls[1].Profile is { IsRound: true, Choice.Rotation: 0 },
            "Живой экран · новый выбор сбрасывает поворот, локальный URL передан с true");
        form = Open();
        Click(form.Back);
        Click(form.Start);
        bool back = !PopupBody.Children.Contains(form) && Overlay.Visibility == Visibility.Visible;
        form = Open();
        ClosePopup();
        Click(form.Start);
        check(back && calls.Count == 2 && Page.IsEnabled && !OutputActive,
            "Живой экран · возврат и закрытие не запускают вывод, старые кнопки неактивны");
        return calls[0].Profile;
    }
}
#endif
