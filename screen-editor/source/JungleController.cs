using System.Drawing;
using System.Diagnostics;
using System.Text.Json;

namespace JungleScreen;

internal sealed partial class JungleController
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    // Older builds drop extra actions when saving. Import the most recent schema once.
    internal const string ProfileName = "settings-v3.json";
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenEditor");
    private readonly string settingsPath;
    private readonly object stateGate = new();
    private readonly object saveGate = new();
    private CancellationTokenSource? telemetryStop;
    private readonly CpuTelemetry telemetry;
    private readonly JungleSceneService scene;
    private readonly System.Threading.Timer? saveTimer;
    private SceneOptions options;
    private StudioProfile saved;
    private Task? telemetryTask;
    private Task? shutdown;
    private UsbSession? usb;
    private bool previewMinimized;
    private string usbStatus = "USB · отключён";
    private string? saveError;
    private long delivered;
    private Exception? outputFailure;
    internal Exception? OutputFailure => Volatile.Read(ref outputFailure);
    internal Exception? SceneFailure => scene.Failure;
    internal bool HasUsbSession => Volatile.Read(ref usb) is not null;
    internal FrameNotifications Frames => scene.Frames;
    internal long Delivered => Interlocked.Read(ref delivered);
    internal CpuTelemetryStatus Cpu => telemetry.Status;
    internal string? SaveError => Volatile.Read(ref saveError);
    internal void TryWeather(string? key) => scene.TryWeather(key);
    internal Bitmap? OutputFrame(long known, out long frame) => scene.CopyLatest(known, out frame, true);
    internal Bitmap? TakeMonitorFrame(DisplayProfile profile) => scene.TakePanelFrame(profile, Options);
    internal void ForgetMonitorFrame() => scene.ForgetPanel();

    internal JungleController(SceneOptions? temporary = null, CpuTelemetry? sensorSource = null)
        : this(temporary, sensorSource, SettingsDirectory) { }

    // The device test can exercise the real controller without touching the desktop profile.
    internal JungleController(SceneOptions? temporary, CpuTelemetry? sensorSource, string profileDirectory)
    {
        settingsPath = Path.Combine(profileDirectory, ProfileName);
        telemetry = sensorSource ?? new();
        IsDemo = temporary != null;
        saved = temporary == null ? Load() : new(temporary.Normalize() with { LiveCpu = false, Latitude = null, Longitude = null },
            new StudioDocument { Work = StudioLayout.DemoWork() });
        options = saved.Settings;
        document = saved.Document;
        if (temporary is null && saveError == null)
            saveTimer = new(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        if (options.LiveCpu)
            StartSampling();
        scene = new(() => Options, ReadCpu, this);
        scene.Start();
    }

    internal SceneOptions Options => Volatile.Read(ref options);
    internal bool UsbConnected => Volatile.Read(ref usb)?.Connected.Task.IsCompletedSuccessfully == true;
    internal bool UsbBusy
    {
        get
        {
            UsbSession? session = Volatile.Read(ref usb);
            return session is not null && (!session.Connected.Task.IsCompletedSuccessfully || session.Stop.IsCancellationRequested);
        }
    }
    internal string SceneStatus
    {
        get
        {
            string? problem = Volatile.Read(ref saveError);
            return problem is null ? scene.Status : $"{scene.Status} · {problem}";
        }
    }
    internal string UsbStatus => Volatile.Read(ref usbStatus);

    internal Bitmap? CopyLatest(long known, out long frame) => scene.CopyLatest(known, out frame);

    internal void SetPreviewMinimized(bool minimized)
    {
        lock (stateGate)
        {
            if (shutdown is not null || previewMinimized == minimized)
                return;
            previewMinimized = minimized;
            UpdateRenderDemand();
        }
    }

    internal void ApplyOptions(SceneOptions updated)
    {
        updated = updated.Normalize();
        if (IsDemo)
            updated = updated with { LiveCpu = false, Latitude = null, Longitude = null };
        lock (stateGate)
        {
            if (shutdown is not null || updated == options)
                return;
            Volatile.Write(ref options, updated);
            if (updated.LiveCpu && telemetryStop == null) StartSampling();
            else if (!updated.LiveCpu) StopSampling();
            saveTimer?.Change(350, Timeout.Infinite);
        }
    }

    internal Task<IReadOnlyList<JungleEndpoint>> ListUsbAsync() => IsDemo
        ? Task.FromResult<IReadOnlyList<JungleEndpoint>>([])
        : Task.Run(JungleEndpoint.Discover);

    internal Task ConnectUsbAsync(IUsbSource endpoint)
    {
        if (scene.Failure is { } failure) return Task.FromException(failure);
        if (IsDemo && endpoint is JungleEndpoint)
            return Task.FromException(new InvalidOperationException("В демо вывод отключён."));
        lock (stateGate)
        {
            if (shutdown is not null)
                return Task.FromException(new InvalidOperationException("Приложение закрывается."));
            if (usb is { } current)
                return current.Connected.Task;

            var session = new UsbSession();
            TryWeather(null);
            Volatile.Write(ref outputFailure, null);
            Interlocked.Exchange(ref delivered, 0);
            SetUsbSession(session);
            SetUsbStatus("USB · проверка устройства…");
            session.Work = Task.Run(() => SendFramesAsync(endpoint, session));
            return session.Connected.Task;
        }
    }

    internal Task DisconnectUsbAsync()
    {
        lock (stateGate)
        {
            if (usb is not { } session)
                return Task.CompletedTask;
            SetUsbStatus("USB · отключение…");
            session.Stop.Cancel();
            return session.Work;
        }
    }

    internal Task ShutdownAsync()
    {
        lock (stateGate)
            return shutdown ??= StopAsync();
    }

    private void StartSampling()
    {
        telemetryStop = new();
        telemetryTask = SampleAfterAsync(telemetryTask, telemetryStop.Token);
    }

    private async Task SampleAfterAsync(Task? last, CancellationToken token)
    {
        if (last != null) await last.ConfigureAwait(false);
        if (!token.IsCancellationRequested)
            await telemetry.RunAsync(token).ConfigureAwait(false);
    }

    private void StopSampling()
    {
        if (telemetryStop is not { } stop) return;
        telemetryStop = null;
        telemetryTask = FinishSamplingAsync(telemetryTask!, stop);
    }

    private static async Task FinishSamplingAsync(Task sampling, CancellationTokenSource stop)
    {
        using (stop)
            await Task.WhenAll(sampling, stop.CancelAsync()).ConfigureAwait(false);
    }

    private async Task StopAsync()
    {
        saveTimer?.Dispose();
        Save();
        StopSampling();
        await Task.WhenAll(DisconnectUsbAsync(), scene.StopAsync()).ConfigureAwait(false);
        if (telemetryTask is not null)
            await CpuTelemetry.WaitForStopAsync(telemetryTask).ConfigureAwait(false);

    }

    private JungleReading ReadCpu()
    {
        CpuTelemetryStatus sample = telemetry.Status;
        return new((float?)sample.Reading.TemperatureC, (float?)sample.Reading.FrequencyMhz,
            (float?)sample.Reading.LoadPercent, sample.TemperatureSource);
    }

    // A media panel stores the last acknowledged JPEG. Keep that state local to
    // one connection so reconnecting always uploads the scene and clears the OSD.
    internal sealed class MediaOutput(IDisplayDevice device)
    {
        private byte[]? lastUpload;

        internal async Task<bool> UpdateAsync(byte[]? packet, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (packet != null && (lastUpload == null || !packet.AsSpan().SequenceEqual(lastUpload)))
            {
                await device.SendPreparedAsync(packet, token).ConfigureAwait(false);
                lastUpload = packet;
                return true;
            }
            if (device.NeedsKeepAlive) await device.KeepAliveAsync(token).ConfigureAwait(false);
            return false;
        }
    }

    private async Task SendFramesAsync(IUsbSource endpoint, UsbSession session)
    {
        CancellationToken token = session.Stop.Token;
        try
        {
            using var device = await endpoint.ConnectAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            DisplayProfile profile = device.Profile;
            bool adaptive = AdaptiveCanvas.Supports(profile);
            var identity = $"{profile.Name} · {profile.NativeSize.Width} × {profile.NativeSize.Height}";
            if (profile.Firmware is { Length: > 0 }) identity += $" · прошивка {profile.Firmware}";
            SetUsbStatus($"USB · подключён · {identity}");
            session.Connected.TrySetResult();

            using var jpeg = new PanelJpeg();
            using var pacer = new FramePacer();
            var clock = Stopwatch.StartNew();
            TimeSpan next = TimeSpan.Zero;
            long frame = scene.LastFrameNumber, sent = 0, dropped = 0;
            StudioLayout? sentLayout = null;
            SceneOptions? sentSettings = null;
            var media = profile.SendOnChange ? new MediaOutput(device) : null;
            while (!token.IsCancellationRequested)
            {
                // This probe can enumerate other hosts. Read the scene after the probe,
                // and after serial activation, which can take another 100 ms.
                bool refresh = device.NeedsKeepAlive;
                if (scene.Failure is { } failure) throw failure;
                if (refresh && media == null && (!device.RepeatsLastFrame ||
                    ReferenceEquals(sentLayout, Layout) && ReferenceEquals(sentSettings, Options)))
                    await device.KeepAliveAsync(token).ConfigureAwait(false);
                SceneOptions current = Options;
                int fps = Math.Min(current.Fps, profile.RecommendedFps);
                TimeSpan period = TimeSpan.FromSeconds(1d / fps);
                var layout = Layout;
                long number = frame;
                using Bitmap? bitmap = adaptive ? scene.TakePanelFrame(profile, current) : OutputFrame(frame, out number);
                if (bitmap is null)
                {
                    if (media != null) await media.UpdateAsync(null, token).ConfigureAwait(false);
                    // TakePanelFrame has now registered the adaptive request. Consume
                    // any old notification first, otherwise wake the renderer now.
                    // Recheck the media heartbeat at its deadline even if no frame arrives.
                    TimeSpan untilSend = next - clock.Elapsed;
                    var ready = Frames.WaitForOutputAsync(media != null && untilSend >= TimeSpan.FromMilliseconds(1)
                        ? untilSend : period, token);
                    if (!ready.IsCompleted) scene.RequestOutputFrame();
                    await ready.ConfigureAwait(false);
                    continue;
                }
                else
                {
                    if (!ReferenceEquals(current, Options) || !ReferenceEquals(layout, Layout))
                    {
                        if (media != null) await media.UpdateAsync(null, token).ConfigureAwait(false);
                        continue;
                    }
                    frame = number;
                    // Adaptive frames already belong exclusively to this consumer.
                    if (!adaptive) JungleFramePixels.DetachForEncoding(bitmap);
                    byte[]? packet = adaptive ? jpeg.Encode(bitmap, profile.JpegQuality, profile.MaxJpegBytes)
                        : jpeg.Encode(bitmap, profile, current.Rotation);
                    if (packet is null) dropped++;
                    if (media != null)
                    {
                        TimeSpan delay = next - clock.Elapsed;
                        if (delay > TimeSpan.Zero) await pacer.WaitAsync(delay, token).ConfigureAwait(false);
                    }
                    if (scene.Failure is { } fault) throw fault;
                    if (!ReferenceEquals(current, Options) || !ReferenceEquals(layout, Layout))
                    {
                        if (media != null) await media.UpdateAsync(null, token).ConfigureAwait(false);
                        continue;
                    }
                    bool uploaded = false;
                    if (media != null)
                        uploaded = await media.UpdateAsync(packet, token).ConfigureAwait(false);
                    else if (packet != null)
                    {
                        await device.SendPreparedAsync(packet, token).ConfigureAwait(false);
                        uploaded = true;
                    }
                    if (uploaded)
                    {
                        sentLayout = layout;
                        sentSettings = current;
                        sent++;
                        Interlocked.Exchange(ref delivered, sent);
                    }
                    string skipped = dropped == 0 ? "" : $" · JPEG вне лимита {dropped}";
                    SetUsbStatus($"USB · {identity} · цель {fps} кадр/с · отправлено {sent}{skipped}");
                }

                if (media != null) next = clock.Elapsed;
                next += period;
                TimeSpan remaining = next - clock.Elapsed;
                // Allow one preview tick for preparation, but enforce the full
                // interval after the last acknowledged media upload above.
                if (media != null) remaining -= TimeSpan.FromSeconds(1d / current.Fps);
                if (remaining > TimeSpan.Zero)
                    await pacer.WaitAsync(remaining, token).ConfigureAwait(false);
                else
                    next = clock.Elapsed;
            }
            SetUsbStatus("USB · отключён");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            session.Connected.TrySetCanceled(token);
            SetUsbStatus("USB · отключён");
        }
        catch (Exception error)
        {
            Volatile.Write(ref outputFailure, error);
            session.Connected.TrySetException(error);
            SetUsbStatus($"USB · {error.Message}");
        }
        finally
        {
            lock (stateGate)
            {
                scene.ForgetPanel();
                session.Stop.Dispose();
                SetUsbSession(null);
            }
        }
    }

    private void SetUsbSession(UsbSession? session)
    {
        Volatile.Write(ref usb, session);
        UpdateRenderDemand();
    }

    // With no visible preview the sender's pacer is the only frame clock.
    private void UpdateRenderDemand() => scene.SetPaused(previewMinimized && usb is null,
        outputOnly: previewMinimized && usb is not null);

    private void SetUsbStatus(string status) => Volatile.Write(ref usbStatus, status);

    internal static FileStream OpenProfileLock(string? directory = null)
    {
        directory ??= SettingsDirectory;
        Directory.CreateDirectory(directory);
        try
        {
            return new FileStream(Path.Combine(directory, "settings.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == 32)
        {
            throw new IOException("Профиль уже открыт в другом окне редактора. Для отдельного просмотра запустите --demo.");
        }
    }

    internal sealed record StudioProfile(SceneOptions Settings, StudioDocument Document);

    internal static StudioProfile LoadProfile(string path)
    {
        if (File.Exists(path) && new FileInfo(path).Length <= 256 * 1024)
        {
            var profile = JsonSerializer.Deserialize<StudioProfile>(File.ReadAllText(path), JsonOptions);
            if (profile?.Settings != null && StudioCatalog.Validate(profile.Document) == null)
                return profile with { Settings = profile.Settings.Normalize() };
            throw new InvalidDataException("Проверьте файл настроек редактора.");
        }
        if (File.Exists(path)) throw new InvalidDataException("Слишком большой файл настроек.");
        return new(new(), new());
    }

    internal static StudioProfile LoadCurrentProfile(string directory)
    {
        string current = Path.Combine(directory, ProfileName);
        if (File.Exists(current)) return LoadProfile(current);
        string previous = Path.Combine(directory, "settings-v2.json");
        return LoadProfile(File.Exists(previous) ? previous : Path.Combine(directory, "settings.json"));
    }

    private StudioProfile Load()
    {
        try { return LoadCurrentProfile(Path.GetDirectoryName(settingsPath)!); }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            saveError = "Не удалось открыть профиль. Временный сеанс без сохранения.";
            return new(new(), new());
        }
    }

    private void Save()
    {
        if (saveTimer is null)
            return;
        lock (saveGate)
        {
            var latest = new StudioProfile(Options, Document);
            if (latest == saved)
                return;
            SaveLocked(latest);
        }
    }

    private void SaveLocked(StudioProfile latest)
    {
        string temporary = $"{settingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(latest, JsonOptions));
            File.Move(temporary, settingsPath, overwrite: true);
            saved = latest;
            Volatile.Write(ref saveError, null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Volatile.Write(ref saveError, "настройки не сохранены");
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private sealed class UsbSession
    {
        internal CancellationTokenSource Stop { get; } = new();
        internal TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Work { get; set; } = Task.CompletedTask;
    }
}
