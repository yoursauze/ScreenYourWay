using System.Diagnostics;
using System.Drawing;
using SceneEngine.LiveScenes;

namespace JungleScreen;

internal sealed partial class JungleSceneService(Func<SceneOptions> settings, Func<JungleReading> readCpu, JungleController controller)
{
    internal static readonly Size NativeSize = new(960, 480);

    private readonly object lifecycle = new();
    private readonly object frameGate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Bitmap? latest;
    private Bitmap? spare;
    internal FrameNotifications Frames { get; } = new();
    private long frameNumber;
    private bool started;
    private bool stopping;
    private bool paused;
    private bool resumePending;
    private bool outputOnly;
    private bool frameRequested;
    private string? hover;
    private bool transient;
    private StudioLayout? publishedLayout;
    private SceneOptions? publishedSettings;
    private long pauseEpoch, publishedEpoch;
    private Exception? failure;
    internal Exception? Failure => Volatile.Read(ref failure);

    internal long LastFrameNumber { get { lock (frameGate) return frameNumber; } }

    internal void TryWeather(string? key) => Volatile.Write(ref hover, key);
    private string status = "Запуск сцены…";

    internal string Status => Volatile.Read(ref status);

    internal void Start()
    {
        lock (lifecycle)
        {
            if (started || stopping)
                return;
            Feed.Wake = () =>
            {
                lock (lifecycle)
                    if (paused || outputOnly) Monitor.PulseAll(lifecycle);
            };
            var worker = new Thread(RenderLoop) { IsBackground = true, Name = "Jungle OpenGL" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            started = true;
        }
    }

    internal Bitmap? CopyLatest(long known, out long frame, bool committedOnly = false)
    {
        lock (frameGate)
        {
            frame = frameNumber;
            // A paused or superseded frame may contain the previous song or game.
            if (committedOnly && (transient || publishedEpoch != Volatile.Read(ref pauseEpoch) ||
                Volatile.Read(ref paused) || !ReferenceEquals(controller.Layout, publishedLayout) ||
                !ReferenceEquals(settings(), publishedSettings))) return null;
            return latest is not null && frame != known ? (Bitmap)latest.Clone() : null;
        }
    }

    internal void SetPaused(bool value, bool outputOnly = false)
    {
        lock (lifecycle)
        {
            if (stopping || paused == value && this.outputOnly == outputOnly)
                return;
            this.outputOnly = outputOnly;
            // Serialize the transition with the final bitmap swap, not with GL or callbacks.
            lock (frameGate)
            {
                Volatile.Write(ref paused, value);
                if (value)
                {
                    frameRequested = false;
                    resumePending = true;
                    Interlocked.Increment(ref pauseEpoch);
                    // A cancelled publication cannot advance preparedAt.
                    prepared?.Image.Dispose();
                    prepared = null;
                }
            }
            Monitor.PulseAll(lifecycle);
        }
    }

    internal void RequestOutputFrame()
    {
        lock (lifecycle)
        {
            if (stopping) return;
            // Remember a miss even if the preview is minimized just after it.
            // A paused worker may need to retire a background, never to publish it.
            if (!paused) frameRequested = true;
            if (paused || outputOnly) Monitor.PulseAll(lifecycle);
        }
    }

    internal Task StopAsync()
    {
        lock (lifecycle)
        {
            if (!stopping)
            {
                stopping = true;
                if (started)
                {
                    stop.Cancel();
                    Monitor.PulseAll(lifecycle);
                }
                else
                {
                    stop.Dispose();
                    completion.TrySetResult();
                }
            }
            return completion.Task;
        }
    }

    private void RenderLoop()
    {
        try
        {
            using var renderer = new LiveSceneRenderer(Path.Combine(AppContext.BaseDirectory, "assets", "live-scenes"));
            using var background = new CustomBackground();
            using var studioPreview = new StudioFeed.Worker(Feed);
            using var weatherProvider = new JungleWeatherProvider();
            using var pacer = new FramePacer();
            using var music = new StudioMusic(controller.IsDemo);
            using var game = new StudioGame(controller.IsDemo);
            using var processes = new TriggerProcesses();
            StudioTrigger[]? watched = null;
            bool watchGames = false, watchMusic = false;
            Action<StudioTrigger[]> updateRules = rules =>
            {
                if (ReferenceEquals(watched, rules)) return;
                watched = rules;
                watchGames = rules.Any(t => t.Enabled && t.Event == "game");
                watchMusic = rules.Any(t => t.Enabled && t.Event == "music");
                if (!controller.IsDemo) WatchApplications(processes, rules);
            };
            string? simulated = null;
            var examples = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var incidents = new JungleIncidentTimeline(new Random());
            var thermometer = new SceneTemperatureSmoothing();
            var water = new WaterActivity();
            var pixels = new byte[NativeSize.Width * NativeSize.Height * 4];
            long start = Stopwatch.GetTimestamp();
            long nextFrame = start;
            string? lastEffect = null;
            double effectStartedAt = 0;
            while (!stop.IsCancellationRequested)
            {
                if (WaitWhilePaused(music, game, updateRules, studioPreview, background))
                    nextFrame = Stopwatch.GetTimestamp();
                bool byRequest, draftOnly, releaseBackground;
                long epoch;
                lock (lifecycle)
                {
                    if (stopping) break;
                    epoch = Volatile.Read(ref pauseEpoch);
                    byRequest = outputOnly;
                    draftOnly = paused || byRequest && !frameRequested;
                    // A pause, replacement and resume can all fit inside one draft tick.
                    // Retire that old owner even if the new snapshot could reuse its GPU.
                    releaseBackground = (draftOnly || resumePending) && background.NeedsRelease(Custom);
                    if (draftOnly && !releaseBackground && !studioPreview.HasWork)
                    {
                        if (!paused) Monitor.Wait(lifecycle);
                        nextFrame = Stopwatch.GetTimestamp();
                        continue;
                    }
                    if (!draftOnly) frameRequested = resumePending = false;
                }

                if (releaseBackground)
                {
                    // Never hold lifecycle or frameGate across GL disposal or unsubscribe.
                    background.Dispose();
                    if (draftOnly) continue;
                }
                long now = Stopwatch.GetTimestamp();
                if (draftOnly)
                {
                    // A draft is independent of panel demand. Never read hardware, advance
                    // the live scene or publish an output frame on behalf of the editor.
                    studioPreview.Tick(Stopwatch.GetElapsedTime(start,now).TotalSeconds);
                    lock (lifecycle)
                        if (!stopping && (paused || outputOnly && !frameRequested) && studioPreview.HasWork &&
                            !background.NeedsRelease(Custom))
                            Monitor.Wait(lifecycle,32);
                    nextFrame = Stopwatch.GetTimestamp();
                    continue;
                }
                if (Volatile.Read(ref paused)) continue;
                var options = settings();
                double seconds = Stopwatch.GetElapsedTime(start, now).TotalSeconds;
                JungleReading reading = options.LiveCpu
                    ? readCpu()
                    : new(options.DemoTemperature, 5400f, options.DemoLoad, "Демо");
                var weather = weatherProvider.Read(options, DateTimeOffset.UtcNow, seconds);
                string? preview = byRequest ? null : Volatile.Read(ref hover);
                bool provisional = false;
                if (preview is not null && JungleWeatherState.TryGetPreset(preview, out var preset, out int? code))
                {
                    provisional = true;
                    weather.Frame = JungleWeatherState.AnimatePreset(preset, seconds);
                    weather.Readout = JungleWeatherProvider.PresetReadout(preset, code);
                }
                var doc = controller.Document;
                updateRules(doc.Triggers);
                if (controller.IsDemo && simulated != controller.DemoProcess)
                {
                    simulated = controller.DemoProcess;
                    examples.Clear();
                    if (simulated != null) examples.Add(simulated);
                    game.DemoName = string.Equals(simulated, "cs2", StringComparison.OrdinalIgnoreCase)
                        ? "Counter-Strike 2" : "Drift City";
                }
                bool detectGames = doc.Mode == "auto" || watchGames;
                if (detectGames) game.EnsureDetection();
                var clock = doc.Triggers.Length == 0 ? default : DateTime.Now;
                var selected = controller.EvaluateTriggers(doc, reading, detectGames && game.Detected,
                    watchMusic && music.Playing, clock.Hour * 60 + clock.Minute,
                    controller.IsDemo ? examples : processes.Running);
                var layout = selected.Resolve(reading);
                var demand = ProviderDemand(layout.Widgets, detectGames, watchMusic);
                if (Volatile.Read(ref paused) || epoch != Volatile.Read(ref pauseEpoch)) continue;
                game.SetEnabled(demand.Game, demand.Fps);
                music.SetAccess(demand.Music);
                weather.Frame = StudioWeather.Adjust(weather.Frame, layout);
                var (temperature, waterLevel) = thermometer.Advance(reading.Celsius, options.LiveCpu, now);
                float activity = (float)layout.Value("waterActivity", water.Advance(JungleSceneTuning.Activity(reading.LoadPercent), now));
                float fill = (float)layout.Value("waterLevel", JungleSceneTuning.Thermal(waterLevel).Heat);
                if (options.Effect != lastEffect)
                {
                    effectStartedAt = seconds;
                    lastEffect = options.Effect;
                    if (options.Effect == "auto")
                        incidents = new JungleIncidentTimeline(new Random());
                }
                JungleIncident incident = options.Effect == "auto"
                    ? incidents.Advance(seconds, weather.Frame)
                    : PreviewIncident(options.Effect, seconds - effectStartedAt);
                var (heat, cold, neutral, hot) = JungleSceneTuning.Thermal(temperature);
                var waves = new JungleWaveLevels(options.Direct, options.Reflected, options.CrossSea, options.Chop).Normalize();
                studioPreview.Tick(seconds);
                var selection = Custom;
                if (Volatile.Read(ref paused) || epoch != Volatile.Read(ref pauseEpoch)) continue;
                bool rendered;
                try { rendered = background.TryRender(selection, seconds, pixels); }
                catch (Exception ex) when (selection != null && CanRejectCustom(ex))
                {
                    Debug.WriteLine(ex);
                    background.Dispose();
                    RejectCustom(selection);
                    continue;
                }
                if (!rendered)
                {
                    StudioLayers.Apply(renderer, layout);
                    renderer.Render("jungle", (float)seconds, heat, cold, neutral, hot, 1, activity, pixels, waves,
                        incident, weather.Frame, fill);
                }
                if (!PublishFrame(pixels, reading, weather.Readout, provisional, layout, music, game,
                    selected, options, epoch)) continue;
                string summary = $"CPU · {reading.Source}    |    {weather.Status}";
                if (!summary.Equals(Status, StringComparison.Ordinal))
                    Volatile.Write(ref status, summary);

                // USB already waits for its profile interval after each delivery.
                if (byRequest) continue;
                nextFrame += Stopwatch.Frequency / Math.Clamp(options.Fps, 15, 30);
                long completed = Stopwatch.GetTimestamp();
                if (nextFrame > completed)
                    pacer.Wait(Stopwatch.GetElapsedTime(completed, nextFrame), stop.Token.WaitHandle);
                else
                    nextFrame = completed;
            }
        }
        catch (Exception error)
        {
            ReportRenderFailure(error);
        }
        finally
        {
            ForgetPanel();
            spare?.Dispose();
            spare = null;
            translucent?.Dispose();
            translucent = null;
            lock (frameGate)
            {
                latest?.Dispose();
                latest = null;
            }
            lock (lifecycle)
            {
                stopping = true;
                stop.Dispose();
            }
            completion.TrySetResult();
        }
    }

    private static bool CanRejectCustom(Exception error) =>
        error is InvalidOperationException or ArgumentException or IOException or InvalidDataException;

    private void ReportRenderFailure(Exception error)
    {
        Debug.WriteLine(error);
        var problem = new InvalidOperationException("Сцена недоступна. Передача остановлена.", error);
        Volatile.Write(ref failure, problem);
        Volatile.Write(ref status, "Сцена недоступна · " + error.GetBaseException().Message);
        Feed.Fail(problem.Message);
    }

    private static void WatchApplications(TriggerProcesses processes, StudioTrigger[] rules) =>
        processes.Watch(rules.Where(t => t.Enabled && t.Event == "app")
            .Select(t => TriggerRules.ProcessKey(t.ProcessName)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    private (bool Game, bool Fps, MusicAccess Music) ProviderDemand(StudioWidget[] widgets, bool detectGames, bool watchMusic)
    {
        // A rejected background still controls visibility. Rules and automatic
        // mode need only game detection and the playback bit, never FPS or tags.
        if (!State.ShowWidgets) widgets = [];
        bool fps = Array.Exists(widgets, static w => w.Kind == "fps" && w.Opacity > 0);
        return (detectGames || fps, fps, StudioMusic.Required(watchMusic, widgets));
    }

    private bool WaitWhilePaused(StudioMusic music, StudioGame game, Action<StudioTrigger[]> updateRules,
        StudioFeed.Worker? preview = null, CustomBackground? background = null)
    {
        if (!Volatile.Read(ref paused))
            return false;
        music.SetEnabled(false);
        game.SetEnabled(false);
        // MCP can disable the last application rule without resuming the preview.
        // Re-read under the same lock as the wakeup so no edit can be missed.
        void RulesChanged()
        {
            lock (lifecycle) Monitor.PulseAll(lifecycle);
        }
        controller.DocumentChanged += RulesChanged;
        try
        {
            lock (lifecycle)
            {
                while (paused && !stopping)
                {
                    updateRules(controller.Document.Triggers);
                    if (preview?.HasWork == true || background?.NeedsRelease(Custom) == true) break;
#if STUDIO_CHECK
                    if (background != null) beforePauseWait?.Invoke(background);
#endif
                    Monitor.Wait(lifecycle);
                }
                return true;
            }
        }
        finally { controller.DocumentChanged -= RulesChanged; }
    }

    private bool PublishFrame(byte[] pixels, JungleReading reading, JungleWeatherReadout? weather, bool provisional,
        StudioLayout layout, StudioMusic music, StudioGame game, StudioLayout selected, SceneOptions options, long epoch, bool showWidgets=true)
    {
        var background = State;
        showWidgets &= background.ShowWidgets;
        // On a 3D background a hover can still reach the frame through the weather tile.
        if (provisional && background.Selection != null)
            provisional = showWidgets && layout.Widgets.Any(w => w.Kind == "weather");
        Bitmap frame = JungleFramePixels.CopyBitmap(pixels, NativeSize, spare);
        spare = null;
        try
        {
            if (!provisional)
                PreparePanel(frame, selected, options, epoch, reading, weather, music, game, showWidgets);
            foreach (var widget in showWidgets ? layout.Widgets : Array.Empty<StudioWidget>())
                DrawWidget(frame, widget, new Rectangle(widget.X, widget.Y, widget.Width, widget.Height),
                    reading, weather, music, game);
        }
        catch
        {
            frame.Dispose();
            throw;
        }

        lock (frameGate)
        {
            // A pause followed by resume also invalidates work already in flight.
            if (paused || epoch != pauseEpoch)
            {
                spare = frame;
                return false;
            }
            // Readers clone under frameGate. The retired bitmap now belongs to the renderer.
            spare = latest;
            latest = frame;
            transient = provisional;
            publishedLayout = selected;
            publishedSettings = options;
            publishedEpoch = epoch;
            frameNumber++;
        }
        Frames.Notify(!provisional);
        return true;
    }

    private static JungleIncident PreviewIncident(string effect, double seconds)
    {
        var (kind, duration) = effect switch
        {
            "spark" => (JungleIncidentKind.Spark, 1.5),
            "beetle" => (JungleIncidentKind.Beetle, 30.0),
            "dew" => (JungleIncidentKind.Dew, 3.2),
            _ => (JungleIncidentKind.None, 1.0)
        };
        double phase = seconds % (duration + 1);
        return kind != JungleIncidentKind.None && phase < duration ? new(kind, (float)(phase / duration)) : default;
    }
}
