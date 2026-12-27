using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
#if STUDIO_CHECK
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Bitmap = System.Drawing.Bitmap;
#endif

namespace JungleScreen;

internal partial class AtlasWindow
{
    // The dispatcher owns the session, including the time spent opening and closing its window.
    private sealed class LiveOutput(DisplayProfile profile)
    {
        internal DisplayProfile Profile { get; } = profile;
        internal LiveView? View;
        internal LocalScene? Server;
        internal bool HasFrame, Reading, Stopping;
        internal string Mode => Server == null ? "Окно захвата" : "Локальный URL";
        internal string Description => $"{Mode} · {Profile.NativeSize.Width} × {Profile.NativeSize.Height} · {Profile.Choice?.Rotation}°";
    }

    private LiveOutput? live;
    private string? liveError;
    private string? LiveBlock =>
        closed ? "Редактор закрывается." :
        controller.SceneFailure != null ? "Для показа и экспорта нужна работающая сцена." :
        recovery.Waiting ? "Для показа или экспорта отмените ожидание экрана в шапке." :
        scanning ? "Дождитесь окончания поиска экранов." :
        OutputActive || expectedSource != null ? "Для показа или экспорта остановите текущий вывод." : null;

    private void OpenLiveForm()
    {
        if (LiveBlock == null) ShowLiveForm(StartLive);
    }

    private void StartLive(DisplayProfile profile, bool url)
    {
        // The form may have stayed open through a status tick. Never steal the panel request.
        if (LiveBlock != null) return;
        EndHover();
        liveError = outputError = null;
        var session = live = new LiveOutput(profile);
        try
        {
            if (url)
            {
                session.Server = new LocalScene();
                if (session.Server.Failed) throw new InvalidOperationException();
            }
            else
            {
                // No Owner: minimizing the editor must not hide the capture window.
                var view = session.View = new LiveView(profile);
                view.Closed += (_, _) =>
                {
                    session.View = null;
                    StopLive(session);
                };
#if STUDIO_CHECK
                // Isolated QA drives Present and Closed without opening a window on the user's desktop.
                if (IsLoaded)
#endif
                    view.Show();
            }
            if (live != session) return;
            UpdateDemand();
            TickLive(session);
            if (live != session) return;
            UpdateOutput();
            if (url) ShowLiveSession(session, reveal: true);
        }
        catch (Exception)
        {
            StopLive(session, url ? "Не удалось открыть локальную страницу. Повторите запуск или выберите окно захвата."
                : "Не удалось открыть окно захвата. Проверьте размер кадра и повторите запуск.");
        }
    }

    private void TickLive(LiveOutput session)
    {
        if (session.Stopping || session.Reading) return;
        if (controller.SceneFailure != null) { StopLive(session); return; }
        if (session.Server?.Failed == true)
        {
            StopLive(session, "Локальная страница недоступна. Запустите показ заново и скопируйте новый адрес.");
            return;
        }

        session.Reading = true;
        try
        {
            var frame = controller.TakeLiveFrame(session.Profile, session.Server);
            if (frame == null) return;
            try
            {
                if (session.Server is { } server)
                {
                    if (!server.TrySubmit(frame)) return;
                    frame = null; // Only an accepted frame belongs to the encoder.
                }
                else session.View!.Present(frame);
                session.HasFrame = true;
            }
            finally { frame?.Dispose(); }
        }
        catch (Exception)
        {
            StopLive(session, "Не удалось показать кадр. Проверьте сцену и запустите «Живой экран» заново.");
        }
        finally { session.Reading = false; }
    }

    private void StopLive(LiveOutput session, string? error = null)
    {
        if (live != session || session.Stopping) return;
        session.Stopping = true;
        try
        {
            session.Server?.Dispose();
            session.View?.Close();
        }
        catch (Exception)
        {
            error = "Не удалось завершить показ. Закройте редактор перед повторным запуском.";
        }
        finally
        {
            controller.ForgetMonitorFrame();
            live = null;
            UpdateDemand();
        }
        if (PopupBody.Children.OfType<LivePanel>().Any()) ClosePopup();
        if (closed) return;
        liveError = error;
        UpdateOutput();
    }

    private void ShowLiveSession(LiveOutput session, bool reveal = false, Action<string>? copy = null)
    {
        if (live != session || session.Stopping) return;
        OpenPopup("Живой экран", 540);
        var panel = new LivePanel();
        PopupBody.Children.Add(panel);
        panel.Children.Add(Label(session.Description, 16, Rust));
        if (session.Server is { } server)
        {
            panel.Children.Add(Paragraph("Адрес действует только на этом ПК и только в текущем сеансе. " +
                "Не передавайте ссылку другим. После остановки понадобится новый адрес."));
            var hidden = Label("Адрес скрыт", 14, Muted);
            panel.Address.FontFamily = new FontFamily("Consolas");
            panel.Address.LineHeight = 20;
            panel.Children.Add(new Border
            {
                Background = Dark, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5, 10, 5),
                Child = new Grid { MinHeight = 40, Children = { hidden, panel.Address } }
            });
            var result = Label("", 14);
            AutomationProperties.SetLiveSetting(result, AutomationLiveSetting.Polite);
            result.MinHeight = 24;
            bool Current() => live == session && !session.Stopping && !server.Failed && PopupBody.Children.Contains(panel);
            var toggle = new Button { Background = Sand };
            var copyButton = MakeButton("Копировать URL", () =>
            {
                if (!Current() || panel.Address.Text.Length == 0) return;
                try
                {
                    (copy ?? Clipboard.SetText)(server.Url);
                    result.Foreground = Ink;
                    result.Text = "Адрес скопирован";
                }
                catch (Exception)
                {
                    result.Foreground = Danger;
                    result.Text = "Не удалось скопировать адрес. Повторите попытку.";
                }
            });
            void ShowAddress(bool show)
            {
                if (!Current()) return;
                result.Text = "";
                panel.Address.Text = show ? server.Url : "";
                hidden.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
                copyButton.IsEnabled = show;
                string caption = show ? "Скрыть URL" : "Показать URL";
                toggle.Content = caption;
                AutomationProperties.SetName(toggle, caption);
            }
            toggle.Click += (_, _) => ShowAddress(panel.Address.Text.Length == 0);
            copyButton.Background = Rust;
            copyButton.Foreground = Dark;
            toggle.Margin = copyButton.Margin = new Thickness(2, 6, 2, 4);
            panel.Children.Add(new UniformGrid { Columns = 2, Children = { toggle, copyButton } });
            panel.Children.Add(result);
            // Only the explicit “Получить URL” action reveals it immediately. Reopening starts hidden.
            ShowAddress(reveal);
            toggle.Focus();
        }
        else panel.Children.Add(Paragraph("Выберите окно в программе захвата. Чтобы завершить показ, закройте окно или нажмите Esc в нём."));
        panel.Children.Add(Paragraph("Чтобы сменить экран или экспортировать файл, остановите показ."));
        var stop = MakeButton("Остановить", () => StopLive(session));
        stop.Background = Sand;
        stop.Foreground = Danger;
        panel.Children.Add(stop);
    }

    private sealed class LivePanel : StackPanel
    {
        internal readonly TextBlock Address = Label("", 14);

        protected override void OnVisualParentChanged(DependencyObject oldParent)
        {
            base.OnVisualParentChanged(oldParent);
            if (VisualTreeHelper.GetParent(this) == null) Address.Text = "";
        }
    }
}

#if STUDIO_CHECK
internal static partial class StudioCheck
{
    static partial void CheckLiveOutput(string dir)
    {
        var work = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            var controller = new JungleController(new StudioDocument(), out var scene);
            var window = new AtlasWindow(controller, isolated: true);
            try
            {
                var sink = new TestSink(new("QA", null, new(320, 240), System.Drawing.RotateFlipType.RotateNoneFlipNone,
                    15, 60000, 78));
                await window.CheckLiveSessionAsync(dir, scene, sink, new LiveKeySource(), Check);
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
    internal async Task CheckLiveSessionAsync(string dir, JungleSceneService scene, IUsbSource sink,
        PresentationSource keys, Action<bool, string> check)
    {
        static void Click(UIElement element) => element.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Escape(Window window)
        {
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, keys, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent };
            window.RaiseEvent(key);
            return key.Handled;
        }
        static bool Disposed(Bitmap frame)
        {
            try { _ = frame.Width; return false; }
            catch (ArgumentException) { return true; }
        }
        static bool Stopped(LocalScene server)
        {
            var probe = new Bitmap(1, 1);
            if (server.TrySubmit(probe)) return false;
            probe.Dispose();
            return true;
        }
        Button Entry() => PopupBody.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Живой экран");
        LiveForm Open(bool url)
        {
            ShowTargets();
            Click(Entry());
            var form = PopupBody.Children.OfType<LiveForm>().Single();
            Click(form.Outputs.Children[url ? 1 : 0]);
            Click(form.Presets.Children[0]);
            return form;
        }

        ShowTargets();
        check(PreviewOnly && Entry().IsEnabled && !controller.HasUsbSession,
            "Живой экран · доступен в демо без поиска устройств");
        var stale = Open(false);
        var profile = stale.Profile!;
        ClosePopup();
        Click(stale.Start);
        bool Blocked()
        {
            ShowTargets();
            var entry = Entry();
            Click(entry);
            StartLive(profile, true);
            return !entry.IsEnabled && live == null && !PopupBody.Children.OfType<LiveForm>().Any();
        }
        changing = true;
        bool blocked = Blocked();
        changing = false;
        scanning = true;
        blocked &= Blocked();
        scanning = false;
        expectedSource = sink;
        blocked &= Blocked();
        expectedSource = null;
        recovery.Failed("qa", new TimeoutException(), 0);
        blocked &= Blocked() && recovery.Waiting;
        recovery.Stop();
        monitor = new ScreenView(null!, previewBuffer, external: false);
        blocked &= Blocked();
        monitor.Close();
        monitor = null;
        await controller.ConnectUsbAsync(sink);
        blocked &= Blocked() && controller.HasUsbSession;
        await controller.DisconnectUsbAsync();
        ShowExport();
        exporting = PopupBody.Children.OfType<ExportForm>().Single();
        StartLive(profile, false);
        check(blocked && live == null && scene.ExportTestProfile == null,
            "Живой экран · поиск, подключение, ожидание, монитор, виртуальный USB и экспорт блокируют старт");
        exporting = null;
        ClosePopup();

        var previous = selected = new("QA", "QA", sink);
        SetPaused(true);
        var form = Open(false);
        Click(form.Start);
        var capture = live!;
        var view = capture.View!;
        Click(form.Start);
        StartLive(profile, true);
        await StartUsbAsync();
        ShowExport();
        check(live == capture && OutputActive && ExportBlock != null && !controller.HasUsbSession &&
            !PopupBody.Children.OfType<ExportForm>().Any() && paused && !scene.ExportTestPaused &&
            previewDispatch.Enabled && scene.ExportTestProfile == profile && !capture.HasFrame &&
            ConnectText.Text == "Остановить", "Живой экран · пауза предпросмотра не прерывает показ, второй вывод и экспорт исключены");
        scene.SupplyExportTestFrame();
        var first = scene.LiveTestFrame;
        Tick();
        check(capture.HasFrame && Disposed(first) && scene.ExportTestProfile == profile,
            "Живой экран · Tick передал кадр окну и освободил оригинал после копирования");
        scene.SupplyExportTestFrame();
        var pending = scene.LiveTestFrame;
        check(Escape(view) && live == null && !OutputActive && Disposed(pending) && scene.ExportTestProfile == null &&
            scene.ExportTestPaused && !previewDispatch.Enabled && selected == previous,
            "Живой экран · Esc в окне захвата освобождает ожидающий кадр и возвращает паузу и выбор экрана");

        SetPaused(false);
        WindowState = WindowState.Minimized;
        OnStateChanged(EventArgs.Empty);
        var urlForm = Open(true);
        Click(urlForm.Start);
        var local = live!;
        var server = local.Server!;
        var panel = PopupBody.Children.OfType<LivePanel>().Single();
        check(local.View == null && panel.Address.Text == server.Url &&
            panel.Children.OfType<TextBlock>().Any(label => label.Text.Contains("сеансе")) &&
            !scene.ExportTestPaused && previewDispatch.Enabled && scene.ExportTestProfile == urlForm.Profile &&
            !Device.Text.Contains(server.Url) && !Status.Text.Contains(server.Url) && !NoticeText.Text.Contains(server.Url),
            "Живой экран · явный запрос адреса сеанса, в шапке и уведомлениях адреса нет");
        scene.SupplyExportTestFrame();
        Tick();
        check(local.HasFrame && Escape(this) && live == local && panel.Address.Text.Length == 0 &&
            Page.IsEnabled && !scene.ExportTestPaused && Connect.IsEnabled,
            "Живой экран · кадр принят при сворачивании, Esc скрывает адрес без остановки показа");
        ShowTargets();
        check(PopupBody.Children.OfType<LivePanel>().Single().Address.Text.Length == 0,
            "Живой экран · повторное открытие выбора экрана не раскрывает адрес");
        int copied = 0;
        ShowLiveSession(local, copy: text =>
        {
            if (text == server.Url && ++copied == 1) throw new InvalidOperationException();
        });
        var controls = PopupBody.Children.OfType<LivePanel>().Single();
        var buttons = controls.Children.OfType<UniformGrid>().Single().Children;
        var reveal = (Button)buttons[0];
        var copy = (Button)buttons[1];
        var stop = controls.Children.OfType<Button>().Single();
        double Layout()
        {
            PopupBox.Measure(new Size(540, 442));
            PopupBox.Arrange(new Rect(PopupBox.DesiredSize));
            PopupBox.UpdateLayout();
            return copy.TranslatePoint(new Point(), PopupScroll).Y;
        }
        double y = Layout();
        // Never render a session address into the QA artifacts.
        if (controls.Address.Text.Length == 0)
        {
            var image = new RenderTargetBitmap((int)Math.Ceiling(PopupBox.ActualWidth),
                (int)Math.Ceiling(PopupBox.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(PopupBox);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(dir, "live-session-hidden.png"));
            encoder.Save(file);
        }
        Click(copy);
        bool hidden = !copy.IsEnabled && copied == 0;
        Click(reveal);
        bool visible = copy.IsEnabled && controls.Address.Text == server.Url && copied == 0;
        check(Math.Abs(Layout() - y) < 1 && y > 0 && copy.ActualWidth > 100 && controls.Address.ActualHeight > 0 &&
            stop.TranslatePoint(new Point(), PopupScroll).Y + stop.ActualHeight <= PopupScroll.ActualHeight + 1,
            "Живой экран · раскрытие адреса не сдвигает кнопки, остановка видна при малой высоте");
        Click(copy);
        bool failure = controls.Children.OfType<TextBlock>().Any(label => label.Text.Contains("Не удалось скопировать"));
        Click(copy);
        bool success = controls.Children.OfType<TextBlock>().Any(label => label.Text == "Адрес скопирован");
        Click(reveal);
        Click(copy);
        check(hidden && visible && failure && success && copied == 2 && controls.Address.Text.Length == 0,
            "Живой экран · копирование только по команде, ошибка и повтор без системного буфера");
        Click(reveal);
        Click(stop);
        Click(copy);
        check(Stopped(server) && copied == 2 && controls.Address.Text.Length == 0 && live == null &&
            scene.ExportTestProfile == null && scene.ExportTestPaused && !previewDispatch.Enabled,
            "Живой экран · остановка закрывает локальный выход и блокирует устаревшие действия");

        WindowState = WindowState.Normal;
        OnStateChanged(EventArgs.Empty);
        StartLive(profile, true);
        var retry = live!;
        StopLive(local);
        retry.Server!.Dispose();
        scene.SupplyExportTestFrame();
        var rejected = scene.LiveTestFrame;
        Tick();
        check(live == retry && !retry.HasFrame && Disposed(rejected) && !scene.ExportTestPaused &&
            Escape(this) && Escape(this) && !OutputActive && scene.ExportTestProfile == null,
            "Живой экран · отказ кодировщика освобождает кадр, поздняя остановка старого сеанса безопасна, Esc завершает показ");

        StartLive(profile, true);
        var failed = live!.Server!;
        var invalid = new Bitmap(1, 1);
        invalid.Dispose();
        bool broken = failed.TrySubmit(invalid) && SpinWait.SpinUntil(() => failed.Failed, 3000);
        Tick();
        check(broken && live == null && scene.ExportTestProfile == null && Page.IsEnabled &&
            liveError != null && NoticeText.Text == liveError && !liveError.Contains(failed.Url) &&
            !recovery.Waiting && ConnectText.Text == "Выбрать экран",
            "Живой экран · ошибка кодирования закрывает страницу без раскрытия адреса и без перехода на USB");

        Click(Open(false).Start);
        bool closedView = false;
        live!.View!.Closed += (_, _) => closedView = true;
        await SwitchOutputAsync();
        check(closedView && !OutputActive && scene.ExportTestProfile == null && ExportBlock == null && selected == previous,
            "Живой экран · после ошибки окно запускается, кнопка остановки освобождает выход для экспорта");
        Click(Open(true).Start);
        var last = live!.Server!;
        Close();
        StartLive(profile, false);
        check(closed && !OutputActive && Stopped(last) && scene.ExportTestProfile == null && !previewDispatch.Enabled,
            "Живой экран · закрытие редактора завершает локальный сеанс и запрещает повторный запуск");

        var closing = new AtlasWindow(controller, isolated: true);
        bool released = false;
        try
        {
            closing.StartLive(profile, false);
            closing.live!.View!.Closed += (_, _) => released = true;
            scene.SupplyExportTestFrame();
        }
        finally { closing.Close(); }
        check(released && !closing.OutputActive && scene.ExportTestProfile == null && !closing.previewDispatch.Enabled,
            "Живой экран · закрытие редактора закрывает и независимое окно захвата");

        var faulted = new AtlasWindow(controller, isolated: true);
        try
        {
            faulted.StartLive(profile, true);
            var endpoint = faulted.live!.Server!;
            scene.FailLiveTest();
            faulted.Tick();
            faulted.StartLive(profile, false);
            check(Stopped(endpoint) && !faulted.OutputActive && scene.ExportTestProfile == null &&
                !faulted.Connect.IsEnabled && faulted.Page.IsEnabled && !faulted.recovery.Waiting,
                "Живой экран · сбой рендера останавливает сеанс и блокирует повторный старт");
        }
        finally { faulted.Close(); }
    }
}

internal sealed partial class JungleSceneService
{
    internal Bitmap LiveTestFrame => prepared!.Image;
    internal void FailLiveTest() => Volatile.Write(ref failure, new InvalidOperationException("Сцена недоступна."));
}
#endif
