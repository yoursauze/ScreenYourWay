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
    private CancellationTokenSource? panelLifetime;
    private PanelOutput? panelOutput;
    private Task? panelTask;
    private Task? telemetryTask;
    private Rectangle previousBounds;
    private FormWindowState previousState;
    private bool isFullScreen;
    private bool closing;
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
        output.Enabled = false;
        canvas.SelectedIndexChanged += (_, _) => preview.Canvas = (ScreenCanvas)canvas.SelectedItem!;
        devices.SelectedIndexChanged += (_, _) => output.Enabled = devices.SelectedItem is DisplayEndpoint;
        scan.Click += async (_, _) => await ScanAsync();
        output.Click += async (_, _) => await ToggleOutputAsync();
        fullScreen.Click += (_, _) => ToggleFullScreen();
        statusTimer.Tick += (_, _) => UpdateStatus();
        Shown += async (_, _) =>
        {
            telemetryTask = telemetry.RunAsync(lifetime.Token);
            preview.SetAnimating(true);
            statusTimer.Start();
            await ScanAsync();
        };
        Resize += (_, _) =>
        {
            if (IsHandleCreated && !closing)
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

    private async Task ScanAsync()
    {
        scan.Enabled = false;
        output.Enabled = false;
        try
        {
            status.Text = "Поиск дисплеев…";
            var endpoints = await Task.Run(DisplayDevices.Discover);
            if (closing)
                return;
            devices.Items.Clear();
            foreach (var endpoint in endpoints)
                devices.Items.Add(endpoint);
            if (devices.Items.Count > 0)
                devices.SelectedIndex = 0;
            var count = endpoints.Count;
            status.Text = count > 0 ? "Экран найден. Освободите его от другой программы перед подключением." : "USB-экран не найден · работает предпросмотр";
        }
        catch (Exception error)
        {
            if (!closing)
                status.Text = $"Поиск USB: {error.Message}";
        }
        finally
        {
            if (!closing)
            {
                scan.Enabled = true;
                output.Enabled = devices.SelectedItem is DisplayEndpoint;
            }
        }
    }

    private async Task ToggleOutputAsync()
    {
        if (panelLifetime is not null)
        {
            output.Enabled = false;
            panelLifetime.Cancel();
            return;
        }

        if (devices.SelectedItem is not DisplayEndpoint endpoint)
            return;

        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        panelLifetime = session;
        var sender = new PanelOutput();
        panelOutput = sender;
        scan.Enabled = devices.Enabled = false;
        output.Text = "Отключить";
        status.Text = "Подключение…";

        try
        {
            panelTask = Task.Run(() => sender.RunAsync(endpoint, telemetry, session.Token));
            await panelTask;
            if (!closing)
                status.Text = "Вывод на USB остановлен";
        }
        catch (Exception error)
        {
            if (!closing)
                status.Text = $"USB: {error.Message}";
        }
        finally
        {
            panelOutput = null;
            panelLifetime = null;
            panelTask = null;
            if (!closing)
            {
                scan.Enabled = devices.Enabled = output.Enabled = true;
                output.Text = "Подключить";
            }
        }
    }

    private void UpdateStatus()
    {
        preview.Reading = telemetry.Current;
        if (panelOutput?.Status is { } info)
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
        if (closing)
            return;

        closing = true;
        preview.SetAnimating(false);
        statusTimer.Stop();
        lifetime.Cancel();
        try
        {
            await Task.WhenAll(panelTask ?? Task.CompletedTask, CpuTelemetry.WaitForStopAsync(telemetryTask ?? Task.CompletedTask));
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
