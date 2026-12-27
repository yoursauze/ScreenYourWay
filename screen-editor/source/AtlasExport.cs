using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using RotateFlipType = System.Drawing.RotateFlipType;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private ExportForm? exporting;

    // The automatic layout uses the same single pending frame as Windows and USB.
    private string? ExportBlock =>
        closed ? "Редактор закрывается." :
        controller.SceneFailure != null ? "Для экспорта нужна работающая сцена." :
        recovery.Waiting ? "Перед экспортом отмените ожидание экрана в шапке." :
        scanning ? "Дождитесь окончания поиска экранов." :
        OutputActive || expectedSource != null ? "Перед экспортом остановите вывод на экран." : null;

    private void ShowExport()
    {
        if (ExportBlock != null) return;
        OpenPopup("Экспорт для ПО СЖО", 540);
        var form = new ExportForm(this);
        PopupBody.Children.Add(form);
        form.Shapes.Children[0].Focus();
    }

    private async Task ChooseExportAsync(ExportForm form)
    {
        if (!form.Save.IsEnabled || form.Profile is not { } profile || exporting != null) return;
        if (ExportBlock is { } reason) { form.Message(reason, true); return; }
        try
        {
            var dialog = form.FileDialog(profile);
            if (dialog.ShowDialog(this) != true) return;
            await SaveExportAsync(form, profile, dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Runtime.InteropServices.COMException or Win32Exception or ArgumentException)
        {
            form.Message("Не удалось выбрать файл. Проверьте имя и доступ к папке.", true);
        }
    }

    private async Task SaveExportAsync(ExportForm form, DisplayProfile profile, string path)
    {
        // The native dialog runs a nested message loop. Recheck ownership before taking a frame.
        if (closed || exporting != null || !PopupBody.Children.Contains(form) || form.Profile != profile) return;
        if (ExportBlock is { } reason) { form.Message(reason, true); return; }
        if (!string.Equals(Path.GetExtension(path), form.Extension, StringComparison.OrdinalIgnoreCase))
        {
            form.Message($"Выберите имя с расширением {form.Extension}.", true);
            return;
        }
        using var stop = new CancellationTokenSource();
        bool closeAfterExport = false;
        var focus = returnFocus;
        var preview = fullscreen;
        void ClosingDuringExport(object? sender, CancelEventArgs e)
        {
            if (e.Cancel) return;
            e.Cancel = true;
            closeAfterExport = true;
            form.Cancel();
        }
        // Keep the renderer awake without changing the user's pause button or preview.
        void KeepRendering(object? sender, EventArgs e) => controller.SetPreviewMinimized(false);

        exporting = form;
        Closing += ClosingDuringExport;
        StateChanged += KeepRendering;
        if (preview != null) preview.Closed += KeepRendering;
        try
        {
            form.SetBusy(stop);
            UpdateOutput();
            controller.SetPreviewMinimized(false);
            int captured = 0;
            await PanelExport.SaveAsync(path, profile, target =>
            {
                var frame = controller.TakeMonitorFrame(target);
                if (frame != null) form.FrameCaptured(++captured);
                return frame;
            }, stop.Token);
            form.Message($"Сохранено · {Path.GetFileName(path)}. Импортируйте файл в программе СЖО.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            form.Message(controller.SceneFailure?.Message ?? "Экспорт отменён.", controller.SceneFailure != null);
        }
        catch (Exception error)
        {
            form.Message(error switch
            {
                TimeoutException => "Не удалось дождаться кадра. Проверьте предпросмотр и повторите экспорт.",
                UnauthorizedAccessException => "Нет доступа для записи. Выберите другую папку.",
                IOException => "Не удалось записать файл. Выберите новое имя и проверьте доступ к папке.",
                _ => "Не удалось создать файл. Проверьте сцену или попробуйте меньший размер."
            }, true);
        }
        finally
        {
            controller.ForgetMonitorFrame();
            if (preview != null) preview.Closed -= KeepRendering;
            StateChanged -= KeepRendering;
            Closing -= ClosingDuringExport;
            exporting = null;
            if (!closed)
            {
                UpdateDemand();
                form.SetBusy(null);
                if (closeAfterExport) _ = Dispatcher.InvokeAsync(Close);
                else
                {
                    UpdateOutput();
                    // The original target may still have been disabled when ClosePopup ran.
                    if (IsActive && !Overlay.IsVisible && !Page.IsKeyboardFocusWithin && focus?.IsVisible == true)
                        focus.Focus();
                }
            }
        }
    }

    private sealed class ExportForm : StackPanel
    {
        private enum Shape { Round, Square, Rectangle }
        private static readonly int[] Sides = [240, 320, 360, 400, 480, 512, 640, 800];
        private static readonly (int Width, int Height)[] Rectangles =
        [
            (320, 240), (480, 320), (640, 480), (800, 480),
            (240, 320), (320, 480), (480, 640), (480, 800)
        ];
        private static readonly DisplayChoice Automatic = new(DisplayChoice.KeyFor("win", "panel-export"));
        private readonly StackPanel options = new();
        private readonly TextBlock status = Label("", 14);
        private readonly ProgressBar progress = new()
        {
            Height = 3, BorderThickness = new Thickness(0), Foreground = Rust, Background = Sand,
            Visibility = Visibility.Hidden
        };
        private readonly TextBlock firstLabel = Label("", 13, Muted);
        private Shape shape;
        private bool gif;
        private string rectangleHeight = "320";
        private CancellationTokenSource? pending;

        internal readonly UniformGrid Shapes, Formats;
        internal readonly UniformGrid Presets = new() { Columns = 4, Rows = 2 };
        internal readonly TextBox PixelsX = new() { Text = "480" }, PixelsY = new() { Text = "480" };
        internal readonly Button Save, Back;
        internal string Extension => gif ? ".gif" : ".png";

        private static bool Dimension(string text, out int value) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value is >= 240 and <= 800;

        internal DisplayProfile? Profile =>
            Dimension(PixelsX.Text, out int w) && Dimension(PixelsY.Text, out int h) &&
            (shape == Shape.Rectangle || w == h)
                ? new DisplayProfile("Windows", null, new(w, h), RotateFlipType.RotateNoneFlipNone,
                    RecommendedFps: 30, MaxJpegBytes: 0, JpegQuality: 0, IsRound: shape == Shape.Round)
                    { Choice = Automatic }
                : null;

        internal ExportForm(AtlasWindow owner)
        {
            Children.Add(options);
            Shapes = Segments(["Круг", "Квадрат", "Прямоугольник"], index =>
            {
                if (shape == Shape.Rectangle) rectangleHeight = PixelsY.Text;
                shape = (Shape)index;
                PixelsY.Text = shape == Shape.Rectangle ? rectangleHeight : PixelsX.Text;
            });
            options.Children.Add(Shapes);
            var sizes = Paragraph("Популярные размеры · от 240 до 800 пикселей на сторону");
            sizes.Margin = new Thickness(3, 6, 3, 6);
            options.Children.Add(sizes);
            for (int i = 0; i < Sides.Length; i++)
            {
                int index = i;
                var button = MakeButton("", () =>
                {
                    if (pending != null) return;
                    var (w, h) = Preset(index);
                    PixelsX.Text = w.ToString();
                    PixelsY.Text = h.ToString();
                });
                button.Margin = new Thickness(2);
                button.Padding = new Thickness(3);
                Presets.Children.Add(button);
            }
            options.Children.Add(Presets);
            var fields = new UniformGrid { Columns = 2, Margin = new Thickness(0, 6, 0, 8) };
            foreach (var (label, field) in new[] { (firstLabel, PixelsX), (Label("Высота", 13, Muted), PixelsY) })
            {
                var column = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
                column.Children.Add(label);
                field.Margin = new Thickness(0, 4, 0, 0);
                field.Height = 34;
                column.Children.Add(field);
                fields.Children.Add(column);
            }
            AutomationProperties.SetName(PixelsY, "Высота в пикселях");
            PixelsX.TextChanged += (_, _) =>
            {
                if (shape != Shape.Rectangle) PixelsY.Text = PixelsX.Text;
                Refresh();
            };
            PixelsY.TextChanged += (_, _) => { if (shape == Shape.Rectangle) Refresh(); };
            options.Children.Add(fields);
            Formats = Segments(["PNG · снимок", "GIF · анимация 2 с"], index => gif = index == 1);
            options.Children.Add(Formats);
            var warning = Paragraph("Показания датчиков и время записываются в кадры. После импорта в ПО СЖО они не обновляются.");
            warning.Margin = sizes.Margin;
            Children.Add(warning);
            Children.Add(progress);
            status.Margin = new Thickness(3, 7, 3, 7);
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            Children.Add(status);
            Back = MakeButton("К выбору экрана", () =>
            {
                if (pending != null) Cancel();
                else owner.ShowTargets();
            });
            Save = MakeButton("", async () => await owner.ChooseExportAsync(this));
            Save.IsDefault = true;
            Save.Background = Rust;
            Save.Foreground = Dark;
            Back.Background = Sand;
            Save.Margin = Back.Margin = new Thickness(2);
            Save.MinHeight = Back.MinHeight = 38;
            Children.Add(new UniformGrid { Columns = 2, Children = { Back, Save } });
            Refresh();
        }

        private UniformGrid Segments(string[] names, Action<int> select)
        {
            var row = new UniformGrid { Rows = 1, Columns = names.Length, Background = Sand };
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var button = MakeButton(names[i], () =>
                {
                    if (pending != null) return;
                    select(index);
                    Refresh();
                });
                button.Padding = new Thickness(4, 6, 4, 6);
                row.Children.Add(button);
            }
            return row;
        }

        private (int, int) Preset(int index) => shape == Shape.Rectangle
            ? Rectangles[index] : (Sides[index], Sides[index]);

        private static void Caption(Button button, string text)
        {
            button.Content = text;
            AutomationProperties.SetName(button, text);
        }

        private void Refresh()
        {
            if (pending != null) return;
            var profile = Profile;
            firstLabel.Text = shape switch { Shape.Round => "Диаметр", Shape.Square => "Сторона", _ => "Ширина" };
            AutomationProperties.SetName(PixelsX, firstLabel.Text + " в пикселях");
            PixelsY.IsEnabled = shape == Shape.Rectangle;
            for (int i = 0; i < Shapes.Children.Count; i++) PickMix((Button)Shapes.Children[i], i == (int)shape);
            for (int i = 0; i < Formats.Children.Count; i++) PickMix((Button)Formats.Children[i], i == (gif ? 1 : 0));
            for (int i = 0; i < Presets.Children.Count; i++)
            {
                var button = (Button)Presets.Children[i];
                var (w, h) = Preset(i);
                Caption(button, $"{w} × {h}");
                bool selected = profile?.NativeSize == new System.Drawing.Size(w, h);
                PickMix(button, selected);
                if (!selected) button.Background = Sand;
            }
            Save.IsEnabled = profile != null;
            Caption(Save, gif ? "Сохранить GIF…" : "Сохранить PNG…");
            if (profile == null) Message("Введите целое число от 240 до 800 для каждой стороны.", true);
            else
            {
                var size = profile.NativeSize;
                string hint = shape == Shape.Round ? "Виджеты останутся внутри круга." : "Сохраните под новым именем.";
                Message($"{(gif ? "GIF" : "PNG")} · {size.Width} × {size.Height}. {hint}");
            }
        }

        internal SaveFileDialog FileDialog(DisplayProfile profile) => new()
        {
            Title = "Сохраните файл под новым именем",
            FileName = $"СЖО-{profile.NativeSize.Width}x{profile.NativeSize.Height}-{DateTime.Now:yyyyMMdd-HHmmss}{Extension}",
            Filter = gif ? "Анимация GIF (*.gif)|*.gif" : "Изображение PNG (*.png)|*.png",
            DefaultExt = Extension, AddExtension = true, OverwritePrompt = false, AddToRecent = false
        };

        internal void Message(string text, bool error = false)
        {
            status.Text = text;
            status.Foreground = error ? Danger : Ink;
        }

        internal void FrameCaptured(int count) =>
            Message(gif ? $"Записываем GIF · кадр {count}" : "Кадр готов. Сохраняем PNG…");

        internal void SetBusy(CancellationTokenSource? stop)
        {
            pending = stop;
            bool busy = stop != null;
            Save.IsEnabled = options.IsEnabled = !busy;
            progress.IsIndeterminate = busy && SystemParameters.ClientAreaAnimation;
            progress.Visibility = progress.IsIndeterminate ? Visibility.Visible : Visibility.Hidden;
            Back.IsEnabled = true;
            Caption(Back, busy ? "Отменить" : "К выбору экрана");
            if (busy)
            {
                Message(gif ? "Записываем анимацию GIF…" : "Сохраняем кадр PNG…");
                Back.Focus();
            }
            else if (IsVisible) Save.Focus();
        }

        internal void Cancel()
        {
            if (pending is not { IsCancellationRequested: false } stop) return;
            Message("Отменяем экспорт…");
            Back.IsEnabled = false;
            stop.Cancel();
        }

        // Esc, the close button and a click outside all remove the form via ClosePopup.
        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            base.OnVisualParentChanged(oldParent);
            if (oldParent != null && VisualTreeHelper.GetParent(this) == null) Cancel();
        }
    }
}
