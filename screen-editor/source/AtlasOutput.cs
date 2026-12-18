using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace JungleScreen;

internal partial class AtlasWindow
{
    private sealed record Destination(string Title, string Description, IUsbSource? Usb = null,
        DisplayMonitor? Desktop = null)
    {
        internal string? Key => Desktop?.Key ?? Usb?.Key;
    }

    private readonly List<Destination> targets = new();
    private readonly DisplayRecovery recovery = new();
    private readonly List<string> displayNotes = new();
    private Destination? selected;
    private DisplayChoice? displayChoice;
    private DisplayStore? displayStore;
    private long nextDisplayScan;
    private bool scanning, pollingDisplays, changing, hostActive;
    private IUsbSource? expectedSource;
    private string? outputError;
    private bool OutputActive => monitor != null || controller.HasUsbSession || changing;
    private bool PreviewOnly => isolated || controller.IsDemo;
    private bool UsbBlocked => hostActive && selected?.Usb is JungleEndpoint;

    private async Task ScanAsync(bool initial = false, bool passive = false)
    {
        if (OutputActive || pollingDisplays || PreviewOnly || closed) return;
        pollingDisplays = true;
        scanning = !passive;
        if (scanning)
        {
            EndHover();
            outputError = null;
            UpdateOutput();
        }
        try
        {
            if (initial && displayStore == null)
            {
                displayStore = DisplayStore.Local();
                displayChoice = displayStore.Load();
            }
            var inventory = await Task.Run(DisplayInventory.Read);
            if (closed || OutputActive) return;
            ApplyInventory(inventory);
            if (recovery.Waiting && hostActive)
            {
                recovery.Stop();
                ReportFailure(new DisplayInUseException());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            targets.Clear();
            selected = null;
            outputError = "Поиск экранов недоступен. Повторите попытку.";
        }
        finally
        {
            nextDisplayScan = Environment.TickCount64 + (recovery.Waiting ? 2000 : 5000);
            scanning = pollingDisplays = false;
            if (!closed) UpdateOutput();
        }
        await ResumeIfReadyAsync(Environment.TickCount64);
    }

    private async Task ResumeIfReadyAsync(long now)
    {
        if (!closed && !OutputActive && !Overlay.IsVisible && recovery.Ready(selected?.Key, now))
            await StartUsbAsync();
    }

    private void ApplyInventory(DisplayInventory inventory)
    {
        targets.Clear();
        displayNotes.Clear();
        displayNotes.AddRange(inventory.Notes);
        hostActive = inventory.HostActive;
        foreach (var panel in inventory.Panels.OrderBy(p => p.Kind).ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            string suffix = inventory.Panels.Count(p => p.Kind == panel.Kind) > 1 ? " · " + panel.Key[..6] : "";
            targets.Add(new(panel.Name + suffix, panel.Details + (hostActive ? " · занят" : " · нужна проверка"), panel));
        }
        foreach (var screen in inventory.Monitors)
            targets.Add(new(screen.Name, $"{screen.Details} · {screen.Screen.DeviceName.Split('\\').Last()} · Esc для выхода", Desktop: screen));
        selected = ResolveDestination(targets, displayChoice);
    }

    private static Destination? ResolveDestination(List<Destination> available, DisplayChoice? remembered)
    {
        if (remembered == null) return available.Count == 1 ? available[0] : null;
        var matches = available.Where(t => t.Key == remembered.Key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    private void Remember(DisplayChoice? choice)
    {
        displayChoice = choice;
        if (!PreviewOnly) displayStore?.Save(choice);
    }

    private DisplayChoice CurrentChoice(string key) =>
        displayChoice?.Key == key ? displayChoice : displayStore?.Find(key) ?? new(key);

    private void UpdateOutput()
    {
        if (closed) return;
        bool usb = controller.HasUsbSession;
        bool sending = monitor != null || usb;
        if (expectedSource is { } lost && !usb && !changing)
        {
            expectedSource = null;
            // A new selection may already have arrived between transport failure and this UI tick.
            if (ReferenceEquals(lost, selected?.Usb) || (lost.Key != null && lost.Key == selected?.Key))
            {
                var failure = controller.OutputFailure;
                ReportFailure(failure);
                recovery.Failed(lost.Key, failure, Environment.TickCount64);
                nextDisplayScan = Environment.TickCount64 + 2000;
            }
        }
        if (usb && controller.Delivered > 0) recovery.Stop();
        if (!OutputActive && !PreviewOnly && displayStore != null && !pollingDisplays &&
            !Overlay.IsVisible && Environment.TickCount64 >= nextDisplayScan)
            _ = ScanAsync(passive: true);

        string state, action;
        bool canCancel = changing && usb && !controller.UsbConnected && controller.UsbBusy;
        if (controller.SceneFailure != null) (state, action) = ("Сцена недоступна", "Нет кадра");
        else if (scanning) (state, action) = ("Идёт поиск…", "Поиск…");
        else if (changing) (state, action) = canCancel ? ("Проверяем профиль…", "Отменить") : ("Завершаем…", "Подождите");
        else if (monitor != null) (state, action) = ("Идёт показ", "Остановить");
        else if (usb) (state, action) = (controller.Delivered > 0 ? "Идёт передача" : "Ждём первый кадр…", "Отключить");
        else if (recovery.Waiting) (state, action) = ("Ждём экран", "Отменить");
        else if (UsbBlocked) (state, action) = ("USB занят", "Выбрать экран");
        else if (selected == null && displayChoice != null) (state, action) = ("Экран отключён", "Выбрать экран");
        else if (outputError != null) (state, action) = (selected == null ? "Нет подключения" : "Ошибка вывода", selected == null ? "Искать снова" : "Повторить");
        else if (selected?.Desktop != null) (state, action) = ("Монитор Windows", "Показать");
        else if (selected == null) (state, action) = (targets.Any(t => t.Usb != null) ? "Выберите экран" : "Предпросмотр", "Выбрать экран");
        else (state, action) = ("Кандидат USB", "Подключить");

        Device.Text = selected?.Title ?? "Водоблок";
        Device.ToolTip = selected?.Description;
        Status.Text = state;
        Status.Foreground = outputError == null && !UsbBlocked ? (sending ? Paint("#90DCB5") : Muted) : Danger;
        ConnectText.Text = action;
        ConnectIcon.Source = Pic(sending || recovery.Waiting ? "CircleStop" : outputError != null ? "RefreshCw" : "Plug", dark: true);
        Connect.IsEnabled = controller.SceneFailure == null && !scanning && (!changing || canCancel);
        Target.IsEnabled = !scanning && !changing;
        AutomationProperties.SetName(Target, Device.Text + " · " + state);
        AutomationProperties.SetName(Connect, action);
        NoticeText.Text = controller.SceneFailure?.Message ?? outputError ?? displayStore?.Error ?? "";
        Notice.Visibility = NoticeText.Text.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
        Target.ToolTip = usb ? controller.UsbStatus : selected?.Description ?? "Выбор экрана";
    }

    private void ReportFailure(Exception? ex)
    {
        outputError = ex switch
        {
            DisplayInUseException or UnauthorizedAccessException or IOException { InnerException: UnauthorizedAccessException or IOException } =>
                "Экран занят или доступ запрещён. Управление остаётся у другой программы.",
            InvalidDataException or NotSupportedException => "Проверьте совместимость модели и прошивки дисплея.",
            TimeoutException => "Экран не ответил. Проверьте подключение USB.",
            OperationCanceledException => null,
            _ => "Передача прервана. Проверьте подключение USB."
        };
    }

    private void TargetClick(object sender, RoutedEventArgs e) => ShowTargets();

    private void ShowTargets()
    {
        OpenPopup("Выберите экран", 540);
        bool locked = OutputActive;
        if (PreviewOnly)
            PopupBody.Children.Add(Paragraph("В демо доступен только предпросмотр. Поиск устройств и вывод отключены."));
        else if (hostActive)
            PopupBody.Children.Add(Paragraph("Запущена другая программа управления. Для USB она имеет приоритет."));
        if (!PreviewOnly && targets.Count == 0)
            PopupBody.Children.Add(Paragraph("Нет подходящих USB-дисплеев или отдельных мониторов в режиме «Расширить»."));
        if (selected == null && displayChoice != null)
            PopupBody.Children.Add(Paragraph("Сохранённый экран отсутствует. Другой экран автоматически не используется."));
        foreach (var target in targets)
        {
            var row = new DockPanel();
            var icon = Glyph(target.Usb != null ? "Usb" : "Monitor", 23);
            icon.Margin = new Thickness(0, 0, 14, 0);
            row.Children.Add(icon);
            if (target == selected)
            {
                var check = Glyph("Check");
                DockPanel.SetDock(check, Dock.Right);
                row.Children.Add(check);
            }
            var detail = new StackPanel();
            detail.Children.Add(Label(target.Title));
            var description = Label(target.Description, 13, Muted);
            description.FontWeight = FontWeights.Normal;
            detail.Children.Add(description);
            row.Children.Add(detail);
            var button = MakeButton(target.Title, () =>
            {
                if (OutputActive) return;
                recovery.Stop();
                selected = target;
                if (target.Key is { } key) Remember(CurrentChoice(key));
                outputError = null;
                ClosePopup();
                UpdateOutput();
                Connect.Focus();
            }, row);
            button.IsEnabled = !locked && !(hostActive && target.Usb is JungleEndpoint);
            button.Padding = new Thickness(15, 9, 15, 9);
            button.Margin = new Thickness(0, 2, 0, 3);
            button.Background = target == selected ? Paint("#403B56") : Sand;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            PopupBody.Children.Add(button);
        }
        if (selected?.Key is { } selectedKey && !PreviewOnly && !UsbBlocked)
        {
            var choice = CurrentChoice(selectedKey);
            PopupBody.Children.Add(Paragraph("Поворот для этого экрана" +
                (selected.Usb != null ? $" · общий поворот USB {Options.Rotation}°" : "")));
            var angles = new UniformGrid { Rows = 1, Columns = 4 };
            foreach (int angle in new[] { 0, 90, 180, 270 })
            {
                var b = MakeButton(angle + "°", () => { Remember(choice with { Rotation = angle }); ShowTargets(); });
                b.IsEnabled = !locked;
                PickMix(b, choice.Rotation == angle);
                angles.Children.Add(b);
            }
            PopupBody.Children.Add(angles);
            bool supportsAuto = selected.Usb is JungleEndpoint { Kind: PanelKind.V4 or PanelKind.Pm128 };
            PopupBody.Children.Add(FormatButtons(choice, supportsAuto, locked, value =>
            {
                Remember(value);
                ShowTargets();
            }));
            if (supportsAuto)
                PopupBody.Children.Add(Paragraph("Адаптация под панель меняет размещение виджетов."));
        }
        foreach (var note in displayNotes) PopupBody.Children.Add(Paragraph(note));
        if (!PreviewOnly)
            PopupBody.Children.Add(Paragraph(locked ? "Остановите вывод, чтобы выбрать другой экран." :
                "Выбор запоминается. Запустите вывод кнопкой в шапке. Основной монитор и дубликаты исключены."));
        var tools = new UniformGrid { Rows = 1, Columns = 2 };
        var settings = MakeButton("Параметры USB", ShowAdvanced);
        var scan = MakeButton("Обновить список", async () =>
        {
            ClosePopup();
            await ScanAsync();
            if (!closed && !Overlay.IsVisible && !OutputActive) ShowTargets();
        });
        settings.Background = scan.Background = Sand;
        settings.Margin = scan.Margin = new Thickness(2);
        scan.IsEnabled = !locked && !PreviewOnly && !pollingDisplays;
        tools.Children.Add(settings);
        tools.Children.Add(scan);
        PopupBody.Children.Add(tools);
        if (displayChoice != null && !locked)
        {
            var forget = MakeButton("Забыть экран", () =>
            {
                recovery.Stop();
                Remember(null);
                selected = null;
                outputError = null;
                UpdateOutput();
                ShowTargets();
            });
            forget.Background = Sand;
            PopupBody.Children.Add(forget);
        }
    }

    private static UniformGrid FormatButtons(DisplayChoice choice, bool supportsAuto, bool locked, Action<DisplayChoice> set)
    {
        bool auto = supportsAuto && choice.Adaptive && !choice.Fill;
        var modes = new UniformGrid { Rows = 1, Columns = supportsAuto ? 3 : 2, Margin = new Thickness(0, 6, 0, 0) };
        void Mode(string caption, bool active, DisplayChoice value)
        {
            var button = MakeButton(caption, () => set(value));
            button.IsEnabled = !locked;
            if (supportsAuto) button.Padding = new Thickness(4, 7, 4, 7);
            PickMix(button, active);
            modes.Children.Add(button);
        }
        if (supportsAuto) Mode("Авто", auto, choice with { Adaptive = true, Fill = false });
        Mode(supportsAuto ? "Вписать" : "Вписать целиком", !auto && !choice.Fill,
            choice with { Adaptive = !supportsAuto && choice.Adaptive, Fill = false });
        Mode(supportsAuto ? "С обрезкой" : "Заполнить с обрезкой", choice.Fill,
            choice with { Adaptive = !supportsAuto && choice.Adaptive, Fill = true });
        return modes;
    }

    private async void ConnectClick(object sender, RoutedEventArgs e) => await SwitchOutputAsync();

    private async Task SwitchOutputAsync()
    {
        if (scanning || closed) return;
        if (changing)
        {
            if (controller.HasUsbSession && !controller.UsbConnected)
                await controller.DisconnectUsbAsync();
            return;
        }
        EndHover();
        if (monitor != null) { monitor.Close(); return; }
        // Until the next status tick the button still means Stop, even if the worker has exited.
        if (controller.HasUsbSession || expectedSource != null)
        {
            changing = true;
            expectedSource = null;
            recovery.Stop();
            UpdateOutput();
            try { await controller.DisconnectUsbAsync(); }
            finally { changing = false; if (!closed) UpdateOutput(); }
            return;
        }
        if (recovery.Waiting)
        {
            recovery.Stop();
            outputError = null;
            UpdateOutput();
            return;
        }
        if (selected == null || UsbBlocked)
        {
            if (selected == null && outputError != null && !PreviewOnly) await ScanAsync();
            else ShowTargets();
            return;
        }
        if (PreviewOnly && (selected.Desktop != null || selected.Usb is JungleEndpoint)) return;
        outputError = null;
        if (selected.Key is { } key) Remember(CurrentChoice(key));
        if (selected.Desktop is { } display)
        {
            var view = new ScreenView(display, outputBuffer, CurrentChoice(display.Key));
            outputFrame = 0;
            monitor = view;
            view.Closed += (_, _) =>
            {
                monitor = null;
                if (closed) return;
                if (view.LostDisplay)
                {
                    selected = null;
                    outputError = "Набор мониторов изменился. Проверьте экран и возобновите показ.";
                    nextDisplayScan = 0;
                }
                UpdateDemand();
                UpdateOutput();
            };
            try { view.Open(); }
            catch (InvalidOperationException)
            {
                monitor = null;
                outputError = "Монитор недоступен. Обновите список экранов.";
            }
            UpdateDemand();
            UpdateOutput();
            return;
        }
        await StartUsbAsync();
    }

    private async Task StartUsbAsync()
    {
        if (closed || OutputActive || selected?.Usb is not { } source || UsbBlocked) return;
        if (source is JungleEndpoint endpoint)
        {
            if (PreviewOnly) return;
            source = endpoint.WithChoice(CurrentChoice(endpoint.Key));
        }
        expectedSource = null;
        changing = true;
        outputError = null;
        UpdateOutput();
        try
        {
            Task connected = controller.ConnectUsbAsync(source);
            UpdateOutput();
            await connected;
            expectedSource = source;
        }
        catch (Exception error)
        {
            if (closed) return;
            ReportFailure(error);
            // Never repeat identity requests for a panel that has not completed a handshake.
            if (recovery.Waiting) recovery.Failed(selected.Key, error, Environment.TickCount64);
            nextDisplayScan = Environment.TickCount64 + 2000;
        }
        finally
        {
            changing = false;
            if (!closed) UpdateOutput();
        }
    }
}
