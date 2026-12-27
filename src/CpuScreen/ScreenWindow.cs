using System.Diagnostics;
using CpuScreen.Displays;
using CpuScreen.Telemetry;

namespace CpuScreen;

internal sealed class ScreenWindow : Form
{
    private static readonly Color CanvasColor = Color.FromArgb(17, 22, 22);
    private static readonly Color EdgeColor = Color.FromArgb(43, 53, 51);
    private static readonly Color InkColor = Color.FromArgb(225, 233, 230);
    private static readonly Color MutedColor = Color.FromArgb(160, 176, 171);
    private readonly CancellationTokenSource lifetime = new();
    private readonly CpuTelemetry telemetry = new();
    private readonly ScreenPreview preview = new() { Dock = DockStyle.Fill };
    private readonly ComboBox canvas = CreateCombo("Форма экрана", 156);
    private readonly ComboBox devices = CreateCombo("USB-дисплей", 190);
    private readonly Button scan = CreateButton("Найти");
    private readonly Button output = CreateButton("Подключить", primary: true);
    private readonly Button fullScreen = CreateButton("На весь экран");
    private readonly Label diagnostic = CreateLabel("Ожидание данных CPU", 9, MutedColor);
    private readonly Label status = CreateLabel("Поиск дисплеев…", 10, InkColor);
    private readonly TableLayoutPanel layout = new();
    private readonly System.Windows.Forms.Timer statusTimer = new() { Interval = 500 };
    private readonly DisplayOperations displays;
    private Task? telemetryTask;
    private Rectangle previousBounds;
    private FormWindowState previousState;
    private bool isFullScreen;
    private bool closeReady;

    public ScreenWindow()
    {
        Text = "Экран CPU";
        BackColor = CanvasColor;
        ForeColor = InkColor;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1000, 675);
        MinimumSize = new Size(800, 480);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        canvas.Items.AddRange([ScreenCanvas.Wide, ScreenCanvas.Portrait, ScreenCanvas.Square, ScreenCanvas.Circular]);
        canvas.SelectedIndex = 0;
        displays = new DisplayOperations(lifetime.Token, text =>
        {
            status.Text = text;
            UpdateDeviceControls();
        });
        UpdateDeviceControls();
        canvas.SelectedIndexChanged += (_, _) => preview.Canvas = (ScreenCanvas)canvas.SelectedItem!;
        devices.SelectedIndexChanged += (_, _) => UpdateDeviceControls();
        scan.Click += async (_, _) => await ScanAsync();
        output.Click += async (_, _) => await displays.ToggleOutputAsync(devices.SelectedItem as DisplayEndpoint,
            (sender, endpoint, token) => StartOutput(sender, endpoint, telemetry, token));
        fullScreen.Click += (_, _) => ToggleFullScreen();
        statusTimer.Tick += (_, _) => UpdateStatus();
        Shown += async (_, _) =>
        {
            if (lifetime.IsCancellationRequested)
                return;
            telemetryTask = telemetry.RunAsync(lifetime.Token);
            preview.SetAnimating(true);
            statusTimer.Start();
            await ScanAsync();
        };
        Resize += (_, _) =>
        {
            if (IsHandleCreated && !lifetime.IsCancellationRequested)
                preview.SetAnimating(WindowState != FormWindowState.Minimized);
            var textWidth = Math.Max(1, ClientSize.Width - layout.Padding.Horizontal);
            status.MaximumSize = diagnostic.MaximumSize = new Size(textWidth, 0);
        };
        KeyDown += (_, args) =>
        {
            if (args.KeyCode != Keys.F11 && !(args.KeyCode == Keys.Escape && isFullScreen))
                return;
            ToggleFullScreen();
            args.Handled = true;
        };

        layout.Dock = DockStyle.Fill;
        layout.Padding = new Padding(24, 16, 24, 16);
        layout.ColumnCount = 1;
        layout.RowCount = 4;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var title = CreateLabel("Экран CPU", 21, InkColor, FontStyle.Bold);
        title.Margin = new Padding(0, 0, 0, 14);
        layout.Controls.Add(title, 0, 0);
        var border = new Panel { Dock = DockStyle.Fill, BackColor = EdgeColor, Padding = new Padding(1), Margin = Padding.Empty };
        border.Controls.Add(preview);
        layout.Controls.Add(border, 0, 1);

        var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = new Padding(0, 16, 0, 6) };
        controls.Controls.AddRange([canvas, fullScreen, devices, scan, output]);
        layout.Controls.Add(controls, 0, 2);

        var footer = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = Padding.Empty };
        footer.Controls.AddRange([status, diagnostic]);
        layout.Controls.Add(footer, 0, 3);
        Controls.Add(layout);
    }

    // A worker stuck opening a device must not retain the form.
    private static Task StartOutput(PanelOutput sender, DisplayEndpoint endpoint, CpuTelemetry source,
        CancellationToken token) => Task.Run(() => sender.RunAsync(endpoint, source, token), token);

    private void UpdateDeviceControls()
    {
        scan.Enabled = displays.CanScan;
        devices.Enabled = displays.CanScan && devices.Items.Count > 0;
        output.Text = displays.Output is null ? "Подключить" : "Отключить";
        output.Enabled = displays.CanToggle(devices.SelectedItem as DisplayEndpoint);
    }

    private Task ScanAsync() => displays.ScanAsync(
        () => Task.Run(DisplayDevices.Discover, lifetime.Token),
        endpoints =>
        {
            devices.Items.Clear();
            foreach (var endpoint in endpoints)
                devices.Items.Add(endpoint);
            if (devices.Items.Count > 0)
                devices.SelectedIndex = 0;
        });

    private void UpdateStatus()
    {
        displays.CheckStoppedOutput();
        preview.Reading = telemetry.Current;
        if (displays.CanStop && displays.Output?.Status is { } info)
        {
            var firmware = info.Firmware is { Length: > 0 } ? $" · {info.Firmware}" : string.Empty;
            status.Text = info.Sent + info.TooLarge == 0 ? "Подключение…" :
                $"{info.Name}{firmware} · кадров {info.Sent} · подготовка {info.RenderMs:F1} мс · USB {info.WriteMs:F1} мс · шаг {info.IntervalMs:F1} мс" +
                (info.TooLarge > 0 ? $" · пропущено {info.TooLarge}" : string.Empty);
        }

        var state = telemetry.Status;
        diagnostic.Text = $"Температура: {state.TemperatureSource}  ·  Загрузка: {state.LoadSource}";
    }

    private void ToggleFullScreen()
    {
        if (isFullScreen)
        {
            isFullScreen = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = previousBounds;
            WindowState = previousState;
            Controls.Remove(preview);
            layout.GetControlFromPosition(0, 1)!.Controls.Add(preview);
            layout.Visible = true;
            return;
        }

        var monitor = Screen.FromControl(this);
        previousState = WindowState;
        previousBounds = previousState == FormWindowState.Normal ? Bounds : RestoreBounds;
        WindowState = FormWindowState.Normal;
        isFullScreen = true;
        layout.Visible = false;
        Controls.Add(preview);
        preview.BringToFront();
        FormBorderStyle = FormBorderStyle.None;
        Bounds = monitor.Bounds;
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || closeReady)
            return;

        e.Cancel = true;
        if (lifetime.IsCancellationRequested)
            return;

        preview.SetAnimating(false);
        statusTimer.Stop();
        // OutputTask waits for disposal only up to the session's stop deadline.
        try { lifetime.Cancel(); }
        catch (AggregateException error) { Trace.TraceError(error.GetBaseException().GetType().Name); }
        UpdateDeviceControls();
        try
        {
            await Task.WhenAll(displays.OutputTask, CpuTelemetry.WaitForStopAsync(telemetryTask ?? Task.CompletedTask));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { Trace.TraceError(error.GetType().Name); }
        closeReady = true;
        if (IsHandleCreated)
            BeginInvoke(Close);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            statusTimer.Dispose();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    private static Label CreateLabel(string text, int size, Color foreground, FontStyle style = FontStyle.Regular) => new()
    {
        Text = text, AutoSize = true, ForeColor = foreground,
        Font = new Font("Segoe UI", size, style),
        Margin = new Padding(0, 0, 0, 3)
    };

    private static ComboBox CreateCombo(string name, int width)
    {
        var combo = new ComboBox
        {
            AccessibleName = name, Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Color.FromArgb(25, 32, 31), ForeColor = InkColor, FlatStyle = FlatStyle.Flat,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 19,
            Margin = new Padding(0, 4, 8, 0)
        };
        combo.DrawItem += (_, args) =>
        {
            bool selected = (args.State & DrawItemState.Selected) != 0;
            using var background = new SolidBrush(selected ? EdgeColor : combo.BackColor);
            args.Graphics.FillRectangle(background, args.Bounds);
            var item = args.Index >= 0 ? combo.Items[args.Index] : null;
            var label = item is DisplayEndpoint endpoint ? endpoint.Name.Split(" · ", 2)[0] : item?.ToString();
            if (label is not null)
            {
                var bounds = Rectangle.Inflate(args.Bounds, -4, 0);
                TextRenderer.DrawText(args.Graphics, label, combo.Font, bounds, combo.Enabled ? InkColor : MutedColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            args.DrawFocusRectangle();
        };
        return combo;
    }

    private static Button CreateButton(string label, bool primary = false)
    {
        var button = new Button
        {
            Text = label, AutoSize = true, Height = 34, FlatStyle = FlatStyle.Flat,
            ForeColor = primary ? Color.FromArgb(10, 26, 22) : InkColor,
            BackColor = primary ? Color.FromArgb(172, 214, 200) : Color.FromArgb(25, 32, 31),
            UseVisualStyleBackColor = false, Padding = new Padding(9, 0, 9, 0),
            Margin = new Padding(0, 0, 8, 0)
        };
        button.FlatAppearance.BorderColor = EdgeColor;
        return button;
    }
}

// State transitions run on the window's UI thread. Only discovery and output run on workers.
internal sealed class DisplayOperations(CancellationToken lifetime, Action<string> update)
{
    private bool scanning;
    private OutputSession? session;
    internal PanelOutput? Output { get; private set; }
    internal Task OutputTask { get; private set; } = Task.CompletedTask;
    internal Task? PendingRelease { get; private set; }

    internal bool CanScan => !lifetime.IsCancellationRequested && !scanning && session is null && PendingRelease is null;
    internal bool CanStop => !lifetime.IsCancellationRequested && session is { Stop.IsCancellationRequested: false };
    internal bool CanToggle(DisplayEndpoint? selected) => CanStop || (CanScan && selected is not null);

    // Only the live window polls a quarantined worker. No late continuation needs its UI context.
    internal void CheckStoppedOutput()
    {
        if (lifetime.IsCancellationRequested || PendingRelease is not { IsCompleted: true })
            return;

        PendingRelease = null;
        update("Вывод на USB остановлен");
    }

    internal async Task ScanAsync(Func<Task<IReadOnlyList<DisplayEndpoint>>> discover,
        Action<IReadOnlyList<DisplayEndpoint>> setDevices)
    {
        if (!CanScan)
            return;

        scanning = true;
        string message;
        try
        {
            update("Поиск дисплеев…");
            setDevices([]);
            var endpoints = await discover();
            if (lifetime.IsCancellationRequested || session is not null)
                return;

            setDevices(endpoints);
            message = endpoints.Count > 0 ? "Экран найден. Освободите его от другой программы перед подключением."
                : "USB-экран не найден · работает предпросмотр";
        }
        catch (Exception error)
        {
            message = $"Поиск USB: {error.Message}";
        }
        finally
        {
            scanning = false;
        }
        if (CanScan)
            update(message);
    }

    internal Task ToggleOutputAsync(DisplayEndpoint? selected,
        Func<PanelOutput, DisplayEndpoint, CancellationToken, Task> run)
    {
        if (session is { } current)
            return CanStop ? StopAsync(current) : Task.CompletedTask;
        if (!CanScan || selected is null)
            return Task.CompletedTask;

        return OutputTask = RunOutputAsync(selected, run);
    }

    private async Task StopAsync(OutputSession current)
    {
        var limit = current.Deadline.Token;
        current.Cancel();
        if (session == current && !lifetime.IsCancellationRequested)
            update("Отключение…");
        try { await current.Callbacks.WaitAsync(limit); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (session == current && !lifetime.IsCancellationRequested)
                update($"USB: {error.GetBaseException().Message}");
        }
    }

    private async Task RunOutputAsync(DisplayEndpoint selected, Func<PanelOutput, DisplayEndpoint, CancellationToken, Task> run)
    {
        var active = new OutputSession();
        using var deadline = active.Deadline;
        session = active;
        Output = new PanelOutput();
        Task worker = Task.CompletedTask;
        string message = "Вывод на USB остановлен";
        try
        {
            using var closing = lifetime.Register(active.Cancel);
            update("Подключение…");
            worker = run(Output, selected, active.Stop.Token);
            await worker.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (active.Stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            message = $"USB: {error.Message}";
        }

        var release = active.ReleaseAsync(worker);
        try { await release.WaitAsync(deadline.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            // A native call can stall even before the HID session starts. Keep the output slot reserved.
            PendingRelease = release;
            message = "USB: устройство не завершило отключение. Повторное подключение пока недоступно.";
        }
        Output = null;
        session = null;
        if (!lifetime.IsCancellationRequested)
            update(message);
    }

    private sealed class OutputSession
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly CancellationTokenSource Deadline = new();
        internal Task Callbacks { get; private set; } = Task.CompletedTask;

        internal void Cancel()
        {
            if (Stop.IsCancellationRequested)
                return;
            Deadline.CancelAfter(TimeSpan.FromSeconds(2));
            Callbacks = Stop.CancelAsync();
        }

        internal async Task ReleaseAsync(Task worker)
        {
            try { await Task.WhenAll(worker, Callbacks).ConfigureAwait(false); }
            catch (OperationCanceledException) when (Stop.IsCancellationRequested) { }
            catch (Exception error) { Trace.TraceError(error.GetBaseException().GetType().Name); }
            finally { Stop.Dispose(); }
        }
    }
}
