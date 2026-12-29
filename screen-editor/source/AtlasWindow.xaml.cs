using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Image = System.Windows.Controls.Image;
using Brush = System.Windows.Media.Brush;
using Screen = System.Windows.Forms.Screen;

namespace JungleScreen;

internal partial class AtlasWindow : Window
{
    private readonly JungleController controller;
    private readonly bool isolated;
    private readonly PreviewDispatch previewDispatch;
    private readonly DispatcherTimer frameTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(185) };
    private readonly WriteableBitmap previewBuffer = MonitorOutput.NewBuffer(JungleSceneService.NativeSize);
    private long knownFrame, nextStatus;
    private string? pendingHover, activeHover;
    private bool closed, paused, small;
    private SceneOptions Options => controller.Options;
    private ScreenView? fullscreen, monitor;
    private FrameworkElement? returnFocus;
    private static readonly Brush Rust = Paint("#B5A5FF"), Ink = Paint("#F4F5F7"),
        Muted = Paint("#A7ADB9"), Sand = Paint("#292C34"), Line = Paint("#383B45"),
        Dark = Paint("#171421"), Danger = Paint("#FFA2AD");

    internal AtlasWindow(JungleController controller, bool isolated = false)
    {
        this.controller = controller;
        this.isolated = isolated || controller.IsDemo;
        InitializeComponent();
        previewDispatch = new PreviewDispatch(Dispatcher, Tick);
        controller.Frames.Published += previewDispatch.Request;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        Preview.Source = previewBuffer;
        PauseIcon.Source = Pic("Pause");
        SetupStory();
        SetupScenario();
        SetupTriggers();
        SetupWidgets();
        RefreshBackground();
        RefreshStory();
        hoverTimer.Tick += (_, _) =>
        {
            hoverTimer.Stop();
            if (pendingHover == null || paused || OutputActive || Overlay.IsVisible || closed) return;
            controller.TryWeather(activeHover = pendingHover);
            UpdateCaption();
        };
        Body.SizeChanged += (_, _) => ResizeScene();

        SurfaceRoot.SizeChanged += (_, _) => Reflow();
        StateChanged += (_, _) =>
        {
            SurfaceRoot.Margin = WindowState == WindowState.Maximized
                ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            MaximizeWindow.ToolTip = WindowState == WindowState.Maximized ? "Восстановить" : "Развернуть";
            UpdateDemand();
        };
        KeyDown += OnKey;
        Deactivated += (_, _) => CancelGesture();
        Loaded += async (_, _) =>
        {
            Reflow();
            frameTimer.Interval = TimeSpan.FromMilliseconds(250);
            frameTimer.Tick += (_, _) => Tick();
            frameTimer.Start();
            RefreshDocument();
            if (!this.isolated) await ScanAsync(initial:true);
            else UpdateOutput();
        };
        Closed += (_, _) =>
        {
            closed = true;
            StopScenarioTest();
            previewDispatch.Enabled = false;
            controller.Frames.Published -= previewDispatch.Request;
            controller.DocumentChanged -= QueueDocumentRefresh;
            CancelGesture();
            LayerHost.Content = null;
            frameTimer.Stop();
            hoverTimer.Stop();
            if (live != null) StopLive(live);
            fullscreen?.Close();
            monitor?.Close();
        };
    }

    private void MinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void ExitClick(object sender, RoutedEventArgs e) => Close();

    private void Reflow()
    {
        double w = SurfaceRoot.ActualWidth, h = SurfaceRoot.ActualHeight;
        if (w < 1 || h < 1) return;
        bool narrow = w < 1050, tiny = h < 540;
        small = narrow || h < 625;
        Head.Height = new GridLength(tiny ? 49 : narrow ? 54 : 61);
        Sidebar.Width = new GridLength(w < 940 ? 300 : Math.Clamp(w * .255, 320, 360));
        TopBar.Margin = new Thickness(narrow ? 3 : 12, 0, 3, 0);
        Target.Padding = new Thickness(narrow ? 3 : 8, 1, 5, 1);
        Device.MaxWidth = Status.MaxWidth = w < 900 ? 98 : narrow ? 128 : w < 1200 ? 168 : 224;
        Device.FontSize = narrow ? 13 : w >= 1300 ? 18 : 16;
        Status.FontSize = narrow ? 11 : 12;
        double zoom = Math.Clamp(Math.Min((h-58)/676, (Sidebar.Width.Value-26)/286),1,1.14);
        PropertyFields.LayoutTransform = new ScaleTransform(zoom, zoom);
        foreach (var b in new[] { WorkMode, GameMode, AutoMode })
        {
            double padding = w < 900 ? 5 : narrow ? 10 : w < 1200 ? 15 : w < 1390 ? 21 : 29;
            b.Padding = new Thickness(padding, 2, padding, 2);
            b.FontSize = narrow ? 12 : w >= 1300 ? 16 : 14;
            b.MinHeight = narrow ? 28 : 33;
        }
        foreach (Button b in WindowActions.Children) b.Width = narrow ? 29 : 41;
        WindowActions.Margin = new Thickness(narrow ? 3 : 11, 0, 0, 0);
        Connect.FontSize = narrow ? 12 : w >= 1300 ? 15 : 14;
        ConnectIcon.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        Connect.Padding = new Thickness(narrow ? 8 : 13, 3, narrow ? 8 : 13, 3);
        Connect.Height = narrow ? 32 : 36;
        Gallery.Height = new GridLength(Math.Clamp(h * .205, 97, 198));
        Library.Margin = new Thickness(narrow ? 10 : 20, 0, narrow ? 10 : 20, tiny ? 5 : h > 790 ? 19 : 12);
        LibraryTitle.Height = tiny ? 31 : narrow ? 37 : h > 760 ? 56 : 46;
        foreach (var title in new[] { WidgetsTitle, Atmosphere, TriggersTitle })
            title.FontSize = narrow ? 14 : 17;
        foreach (var template in TriggerTemplates.Children.OfType<Button>())
            ((FrameworkElement)template.Content).MaxHeight = tiny ? 53 : 110;
        WeatherSamples.Height = Math.Clamp(h * .32, 174, 237);
        ToolRow.Height = new GridLength(small ? 49 : 59);
        PopupBox.MaxHeight = h - 18;
        PopupBox.MaxWidth = w - 24;
        PopupBox.Padding = small ? new Thickness(13) : new Thickness(20,16,20,20);
        ResizeScene();
    }

    private void ResizeScene()
    {
        double pad = small ? 13 : Math.Clamp(Body.ActualWidth * .032, 18, 40);
        double width = Math.Floor(Math.Min(Body.ActualWidth - pad * 2,
            (Body.ActualHeight - ToolRow.Height.Value - (small ? 20 : 37)) * 2) / 2) * 2;
        if (width < 2) return;
        Photo.Width = width;
        Photo.Height = width / 2;
        Stage.Width = Math.Max(width, Math.Min(400, Body.ActualWidth));
        double radius = small ? 10 : 20;
        Photo.Clip = new RectangleGeometry(new Rect(0,0,width,width/2),radius,radius);
        WidgetHint.Visibility = width < 280 ? Visibility.Collapsed : Visibility.Visible;
    }

    private bool PresentPreview()
    {
        using var bitmap = controller.CopyLatest(knownFrame, out long number);
        if (bitmap == null || !MonitorOutput.WriteFrame(previewBuffer, bitmap)) return false;
        knownFrame = number;
        return true;
    }

    private void Tick()
    {
        if (closed) return;
        long now = Environment.TickCount64;
        if (now >= nextStatus || shownWidgets != controller.SceneState.ShowWidgets) RefreshBackground();
        if (!paused && (WindowState != WindowState.Minimized || fullscreen != null) &&
            PresentPreview()) Loading.Visibility = Visibility.Collapsed;
        monitor?.Tick();
        if (live != null) TickLive(live);
        if (now < nextStatus) return;
        nextStatus = now + 250;
        if (controller.SceneFailure != null)
        {
            monitor?.Close();
            fullscreen?.Close();
            recovery.Stop();
            Loading.Text = "Не удалось запустить сцену. Проверьте драйвер OpenGL 3.3 и папку assets.";
            Loading.Visibility = Visibility.Visible;
        }
        if (lastOptions != Options) RefreshStory();
        else UpdateCpu();
        if (ScenarioOpen) RefreshScenarioReading();
        UpdateOutput();
        UpdateCaption();
    }

    private void RefreshBackground()
    {
        var state = controller.SceneState;
        if (shownWidgets != state.ShowWidgets)
        {
            // The editor and full-screen view can keep the last bitmap indefinitely on pause.
            if (!state.ShowWidgets && knownFrame != 0)
            {
                int width = previewBuffer.PixelWidth, height = previewBuffer.PixelHeight;
                previewBuffer.WritePixels(new Int32Rect(0, 0, width, height), new int[width * height], width * 4, 0);
                knownFrame = 0;
            }
            RefreshDocument();
        }
        Scene3D.ToolTip = state.ShowWidgets ? "Собрать 3D-сцену или вернуть водоблок" :
            "Виджеты скрыты. Выберите водоблок с виджетами или включите «Виджеты поверх сцены» в студии 3D.";
        Scene3D.Content = state.Draft != null ? "3D • ИИ" : state.Selection == null ? "3D" : "3D ✓";
    }

    private void UpdateCaption()
    {
        var state = controller.SceneState;
        string message = Environment.TickCount64 < feedbackUntil ? feedback :
            state.Failed && !state.ShowWidgets ? "Сбой 3D. Виджеты скрыты. Смените фон через «3D»." :
            state.Failed ? "Не удалось показать 3D-сцену. Восстановлен водоблок." :
            activeHover != null ? "Примерка · " + ByKey(activeHover).Name :
            paused ? "Просмотр приостановлен" :
            controller.SaveError != null ? "Не удалось сохранить настройки" :
            Options.Weather == "auto" && controller.SceneStatus.Contains("Open-Meteo · ") ?
                controller.SceneStatus.Split("Open-Meteo · ").Last() switch
                {
                    "нет данных" => "Нет данных о погоде · временно показана ночь",
                    "загрузка" => "Загружаем погоду…",
                    _ => "Последнее наблюдение Open-Meteo"
                } : "";
        Caption.Text = message;
        Caption.Visibility = message == "" ? Visibility.Collapsed : Visibility.Visible;
    }

    private void EndHover()
    {
        pendingHover = activeHover = null;
        hoverTimer.Stop();
        controller.TryWeather(null);
        UpdateCaption();
    }

    private void UpdateDemand()
    {
        bool hidden = closed || (monitor == null && live == null &&
            (paused || (WindowState == WindowState.Minimized && fullscreen == null)));
        previewDispatch.Enabled = !hidden;
        controller.SetPreviewMinimized(hidden);
    }

    private void SetPaused(bool value)
    {
        if (value) StopScenarioTest();
        paused = value;
        CancelGesture();
        RefreshDocument();
        EndHover();
        PauseIcon.Source = Pic(value ? "Play" : "Pause");
        Pause.ToolTip = value ? "Продолжить" : "Пауза предпросмотра";
        AutomationProperties.SetName(Pause, (string)Pause.ToolTip);
        UpdateDemand();
    }

    private void PauseClick(object sender, RoutedEventArgs e) => SetPaused(!paused);
    private void ExpandClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (fullscreen != null) { fullscreen.Close(); return; }
        EndHover();
        var current = Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        fullscreen = new ScreenView(current, previewBuffer, false);
        fullscreen.Closed += (_, _) => { fullscreen = null; UpdateDemand(); };
        try { fullscreen.Open(); }
        catch (InvalidOperationException)
        {
            fullscreen = null;
            UpdateDemand();
            MessageBox.Show(this,"Проверьте доступность монитора и повторите попытку.",
                "Не удалось открыть просмотр",MessageBoxButton.OK,MessageBoxImage.Information);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || (LayerHost.IsKeyboardFocusWithin && e.Key != Key.Escape)) return;
        if (e.Key == Key.Escape)
        {
            if (Overlay.Visibility == Visibility.Visible) ClosePopup();
            else if (gesture != null) CancelGesture();
            else if (live != null) StopLive(live);
            else if (TriggersOpen) BackFromTrigger();
            else if (selectedId != null) SelectWidget(null);
            else if (LayerHost.IsVisible || ScenarioOpen) CloseLayers();
            else if (editorKey != null) ShowEditor(null);
            else if (monitor != null) monitor.Close();
            else return;
        }
        else if (!Overlay.IsVisible && Keyboard.FocusedElement is not TextBox && Keyboard.Modifiers == ModifierKeys.Control &&
                 e.Key is Key.Z or Key.Y) StepHistory(e.Key == Key.Y);
        else if (e.Key == Key.F11 && !Overlay.IsVisible) ToggleFullscreen();
        else if (Overlay.IsVisible || !Handles.IsKeyboardFocused || !HandleWidgetKey(e.Key, Keyboard.Modifiers)) return;
        e.Handled = true;
    }

    private static SolidColorBrush Paint(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static readonly Dictionary<string,ImageSource> Images = new();
    private static ImageSource Pic(string icon, bool raw = false, bool dark = false)
    {
        string name = (raw ? "" : "i-") + icon;
        string key = dark ? name + "-dark" : name;
        if (Images.TryGetValue(key, out var cached)) return cached;
        var bitmap = new BitmapImage(new Uri("pack://application:,,,/Art/" + name + ".png"));
        bitmap.Freeze();
        if (raw) return Images[key] = bitmap;
        var drawing = new DrawingGroup { OpacityMask = new ImageBrush(bitmap) };
        using (var context = drawing.Open()) context.DrawRectangle(dark ? Dark : Ink, null, new Rect(0,0,24,24));
        var image = new DrawingImage(drawing);
        image.Freeze();
        return Images[key] = image;
    }

    private static Image Glyph(string icon, double size = 19) =>
        new() { Source = Pic(icon), Width=size, Height=size, VerticalAlignment=VerticalAlignment.Center };

    private static TextBlock Label(string text, double size = 15, Brush? color = null) =>
        new() { Text=text, Foreground=color ?? Ink, FontSize=size, VerticalAlignment=VerticalAlignment.Center,
            TextWrapping=TextWrapping.Wrap };

    private static Button MakeButton(string name, Action action, object? content = null)
    {
        var b = new Button { Content = content ?? name };
        AutomationProperties.SetName(b,name);
        b.Click += (_, _) => action();
        return b;
    }

    private static void Pick(Button b, bool current)
    {
        b.Background = current ? Paint("#383C46") : Brushes.Transparent;
        b.Foreground = current ? Ink : Muted;
        AutomationProperties.SetItemStatus(b,current ? "Выбрано" : "");
    }
}
