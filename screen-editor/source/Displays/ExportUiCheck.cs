#if STUDIO_CHECK
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RotateFlipType = System.Drawing.RotateFlipType;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckExportUi(string dir)
    {
        var work = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            // Same isolated, unstarted renderer as the adaptive layout checks.
            var controller = new JungleController(new StudioDocument(), out var scene);
            var window = new AtlasWindow(controller, isolated: true);
            try
            {
                var sink = new TestSink(new("QA", null, new(320, 240), RotateFlipType.RotateNoneFlipNone, 15, 60000, 78));
                string folder = Directory.CreateDirectory(Path.Combine(dir, "export-ui-" + Guid.NewGuid().ToString("N"))).FullName;
                await window.CheckExportWindowAsync(folder, scene, sink, Check);
            }
            finally
            {
                window.Close();
                await controller.ShutdownAsync();
            }
        }).Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(15));
        while (!work.IsCompleted) { Pump(); Thread.Sleep(1); }
        work.GetAwaiter().GetResult();
    }
}

internal partial class AtlasWindow
{
    internal async Task CheckExportWindowAsync(string folder, JungleSceneService scene, IUsbSource sink,
        Action<bool, string> check)
    {
        static void Click(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Selected(UIElement button) => AutomationProperties.GetItemStatus(button) == "Выбрано";
        Button Entry() => PopupBody.Children.OfType<Button>().Single(b =>
            AutomationProperties.GetName(b).StartsWith("Экспорт", StringComparison.Ordinal));
        ExportForm Open()
        {
            ShowTargets();
            Click(Entry());
            return PopupBody.Children.OfType<ExportForm>().Single();
        }

        const string unsupported = "Не подтверждён профиль Thermalright PM 54, SUB 9.";
        ReportFailure(new NotSupportedException(unsupported));
        bool detailed = outputError == unsupported;
        ReportFailure(new NotSupportedException("другая ошибка"));
        check(detailed && outputError == "Проверьте совместимость модели и прошивки дисплея.",
            "Экран PM · сохранён текст неизвестного профиля, для прочих моделей общая подсказка");
        outputError = null;
        changing = true;
        ShowTargets();
        bool locked = !Entry().IsEnabled;
        changing = false;
        recovery.Failed("qa", new TimeoutException(), 0);
        ShowTargets();
        Click(Entry());
        check(locked && !Entry().IsEnabled && recovery.Waiting,
            "Экспорт · подключение и ожидание восстановления блокируют вход без сброса ожидания");
        recovery.Stop();
        // A non-opened view occupies the Windows output slot without querying any screen.
        monitor = new ScreenView(null!, previewBuffer, external: false);
        ShowTargets();
        check(!Entry().IsEnabled, "Экспорт · занят выход Windows");
        monitor.Close();
        monitor = null;
        await controller.ConnectUsbAsync(sink);
        ShowTargets();
        check(!Entry().IsEnabled && controller.HasUsbSession, "Экспорт · заблокирован при виртуальном выводе USB");
        await controller.DisconnectUsbAsync();

        var form = Open();
        check(PreviewOnly && form.Save.IsEnabled && Selected(form.Shapes.Children[0]) &&
            form.Profile is { IsRound: true, NativeSize: { Width: 480, Height: 480 } } &&
            form.Children.OfType<TextBlock>().Any(t => t.Text.Contains("датчиков") && t.Text.Contains("не обновляются")),
            "Экспорт · в демо доступен круг 480 × 480 и предупреждение о записанных показаниях");
        foreach (int shape in new[] { 0, 1, 2 })
        {
            Click(form.Shapes.Children[shape]);
            var sizes = new HashSet<System.Drawing.Size>();
            foreach (Button button in form.Presets.Children)
            {
                Click(button);
                var profile = form.Profile!;
                var size = profile.NativeSize;
                if (profile is not { Name: "Windows", Choice: { Valid: true, Adaptive: true, Fill: false, Rotation: 0 },
                        Rotation: RotateFlipType.RotateNoneFlipNone } || profile.WireSize != size ||
                    !AdaptiveCanvas.Supports(profile) || profile.IsRound != (shape == 0) ||
                    (size.Width == size.Height) != (shape != 2) || !sizes.Add(size) ||
                    !Selected(button) || !Selected(form.Shapes.Children[shape]) ||
                    !Equals(button.Content, $"{size.Width} × {size.Height}"))
                    throw new InvalidOperationException("Экспорт · несогласованный пресет или профиль");
            }
            check(sizes.Count == 8 && form.PixelsY.IsEnabled == (shape == 2) &&
                (shape == 2 ? sizes.Contains(new(800, 480)) && sizes.Contains(new(240, 320)) :
                    sizes.Contains(new(240, 240)) && sizes.Contains(new(480, 480)) &&
                    sizes.Contains(new(640, 640)) && sizes.Contains(new(800, 800))),
                $"Экспорт · {((Button)form.Shapes.Children[shape]).Content}, пресеты, форма, «Авто» и нулевой поворот");
        }
        foreach (var field in new[] { form.PixelsX, form.PixelsY })
        {
            foreach (string value in new[] { "", "239", "801", "2.5", "3200", "-480", "abc" })
            {
                field.Text = value;
                if (form.Save.IsEnabled || form.Profile != null) throw new InvalidOperationException("Экспорт · неверная сторона");
            }
            field.Text = "240";
        }
        form.PixelsY.Text = "800";
        bool bounds = form.Save.IsEnabled && form.Profile?.NativeSize == new System.Drawing.Size(240, 800);
        Click(form.Shapes.Children[0]);
        form.PixelsX.Text = "379";
        check(bounds && form.PixelsY.Text == "379" && form.Profile is { IsRound: true } &&
            !form.Presets.Children.Cast<UIElement>().Any(Selected),
            "Экспорт · границы 240–800, отказ для неверных размеров, произвольный диаметр без ложного пресета");
        Click(form.Shapes.Children[2]);
        Click(form.Formats.Children[1]);
        var gif = form.FileDialog(form.Profile!);
        Click(form.Formats.Children[0]);
        var png = form.FileDialog(form.Profile!);
        check(form.PixelsY.Text == "800" && gif.FileName.EndsWith(".gif") && gif.Filter.Contains("*.gif") &&
            png.FileName.EndsWith(".png") && png.Filter.Contains("*.png") && !png.OverwritePrompt &&
            !gif.OverwritePrompt && !gif.AddToRecent && !png.AddToRecent,
            "Экспорт · высота прямоугольника сохранена, PNG и GIF предлагают новое имя соответствующего формата");

        void Snapshot(string name, bool compact = false)
        {
            if (compact) PopupBox.Padding = new Thickness(13);
            PopupBox.Measure(new Size(540, compact ? 442 : 720));
            PopupBox.Arrange(new Rect(PopupBox.DesiredSize));
            if (compact) PopupScroll.ScrollToBottom();
            PopupBox.UpdateLayout();
            var image = new RenderTargetBitmap((int)Math.Ceiling(PopupBox.ActualWidth),
                (int)Math.Ceiling(PopupBox.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(PopupBox);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(folder, name));
            encoder.Save(file);
        }
        Click(form.Presets.Children[1]);
        Snapshot("form.png");
        check(form.Save.ActualWidth > 100 && form.PixelsY.ActualWidth > 100 && form.Presets.ActualWidth > 360,
            "Экспорт · поля, пресеты и действия размещены в окне выбора");

        SetPaused(true);
        string path = Path.Combine(folder, "scene.png");
        string wrong = Path.Combine(folder, "other.gif");
        await SaveExportAsync(form, form.Profile!, wrong);
        check(!OutputActive && !File.Exists(wrong) && scene.ExportTestPaused,
            "Экспорт · неверное расширение отклонено до выхода из паузы");
        var saving = SaveExportAsync(form, form.Profile!, path);
        while (!saving.IsCompleted && scene.ExportTestProfile == null) await Task.Delay(5);
        OnStateChanged(EventArgs.Empty);
        selected = new("QA", "QA", sink);
        await SwitchOutputAsync();
        await StartUsbAsync();
        await SaveExportAsync(form, form.Profile!, Path.Combine(folder, "duplicate.png"));
        check(exporting == form && OutputActive && !controller.HasUsbSession && !form.Save.IsEnabled &&
            !form.PixelsX.IsEnabled && form.Back.IsEnabled && paused && !scene.ExportTestPaused &&
            scene.ExportTestProfile == form.Profile, "Экспорт · рендер активен на паузе, повтор и параллельный вывод исключены");
        scene.SupplyExportTestFrame();
        await saving;
        using (var saved = new System.Drawing.Bitmap(path))
            check(saved.Size == new System.Drawing.Size(480, 320) && !OutputActive && form.Save.IsEnabled &&
                scene.ExportTestProfile == null && paused && scene.ExportTestPaused && selected?.Usb == sink,
                "Экспорт · PNG из кадра контроллера, восстановлены пауза, выбор и доступность действий");
        var before = File.ReadAllBytes(path);
        await SaveExportAsync(form, form.Profile!, path);
        check(before.SequenceEqual(File.ReadAllBytes(path)) && !OutputActive && scene.ExportTestPaused &&
            form.Children.OfType<TextBlock>().Any(t => t.Text.Contains("новое имя")),
            "Экспорт · ошибка записи видна, существующий файл сохранён");
        Click(form.Formats.Children[1]);
        Click(form.Shapes.Children[0]);
        var cancelled = SaveExportAsync(form, form.Profile!, wrong);
        while (!cancelled.IsCompleted && scene.ExportTestProfile == null) await Task.Delay(5);
        scene.SupplyExportTestFrame();
        var status = form.Children.OfType<TextBlock>().Last();
        while (!cancelled.IsCompleted && !status.Text.Contains("кадр 1")) await Task.Delay(5);
        Snapshot("compact.png", compact: true);
        var cancelTop = form.Back.TranslatePoint(new Point(), PopupScroll).Y;
        check(!cancelled.IsCompleted && form.Back.IsEnabled && form.Back.ActualWidth > 100 &&
            cancelTop >= 0 && cancelTop + form.Back.ActualHeight <= PopupScroll.ActualHeight + 1 &&
            form.Children.OfType<ProgressBar>().Single().IsIndeterminate == SystemParameters.ClientAreaAnimation,
            "Экспорт · счётчик кадров и доступная отмена при малой высоте с учётом настройки анимации");
        Click(form.Back);
        await cancelled;
        check(!File.Exists(wrong) && !OutputActive && scene.ExportTestProfile == null && scene.ExportTestPaused &&
            form.Save.IsEnabled && form.Back.IsEnabled && form.Extension == ".gif",
            "Экспорт · отмена GIF освобождает запрос и возвращает выбор формата");
        var dismissed = SaveExportAsync(form, form.Profile!, wrong);
        ClosePopup();
        await dismissed;
        check(!File.Exists(wrong) && !OutputActive && Page.IsEnabled && scene.ExportTestPaused,
            "Экспорт · закрытие формы отменяет запись и возвращает управление");
        form = Open();
        var closing = SaveExportAsync(form, form.Profile!, Path.Combine(folder, "close.png"));
        Close();
        await closing;
        await Dispatcher.Yield(DispatcherPriority.Background);
        check(closed && !OutputActive && scene.ExportTestProfile == null && Directory.GetFiles(folder).Length == 3,
            "Экспорт · окно закрывается после отмены без временных файлов");
    }
}

internal sealed partial class JungleSceneService
{
    internal bool ExportTestPaused => paused;
    internal DisplayProfile? ExportTestProfile => request?.Profile;

    internal void SupplyExportTestFrame()
    {
        // This isolated scene never starts a render thread. Simulate one completed publication.
        var target = request ?? throw new InvalidOperationException("Нет запроса кадра");
        var size = target.Profile.NativeSize;
        FinishPanel(target, new(new System.Drawing.Bitmap(size.Width, size.Height), controller.Layout, pauseEpoch));
        frameNumber++;
    }
}
#endif
