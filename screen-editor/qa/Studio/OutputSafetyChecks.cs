using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using System.Windows.Input;
using JungleScreen.Scenes;

namespace JungleScreen;

internal static partial class StudioCheck
{
    // Isolated QA build: -p:StudioCheck=true -p:StartupObject=JungleScreen.StudioCheck
    [STAThread]
    private static void Main() => JungleSceneService.CheckOutputSafety(Check);
}

internal sealed partial class JungleSceneService
{
    private Action<CustomBackground>? beforePauseWait;

    private sealed class TestSubscription : IDisposable
    {
        internal int Calls;
        internal int ThreadId;
        public void Dispose()
        {
            Calls++;
            ThreadId = Environment.CurrentManagedThreadId;
        }
    }

    internal static void CheckPausedBackground(Action<bool, string> check)
    {
        var owner = new JungleController(new StudioDocument { Work = new() }, out var service);
        var doc = new Scene(1, [new("box", "box", "Куб", "#C06020")]) { ShowWidgets = false };
        StudioWidget[] widgets = [new("game", "fps", 0, 0, 315, 92), new("song", "music", 0, 100, 368, 116)];
        using var waiting = new AutoResetEvent(false);
        var subscription = new TestSubscription();
        int published = 0, glThread = 0;
        GpuScene? active = null;
        bool released = false;
        // Pause immediately after each commit. Observe the worker as it enters Monitor.Wait,
        // so a late frame or a draft cannot accidentally wake it for this test.
        service.Frames.Published += () =>
        {
            glThread = Environment.CurrentManagedThreadId;
            published++;
            service.SetPaused(true);
        };
        service.beforePauseWait = background =>
        {
            released = background.Empty && active?.WasDisposed == true;
            if (!background.Empty && !ReferenceEquals(active, background.ActiveGpu))
                active = background.TrackSubscription(subscription);
            waiting.Set();
        };
        bool Paused(int frames, bool empty)
        {
            if (!waiting.WaitOne(8000)) return false;
            lock (service.lifecycle)
                return service.paused && !service.frameRequested && service.Failure == null &&
                    service.LastFrameNumber == frames && published == frames && released == empty &&
                    (empty ? subscription.ThreadId == glThread && subscription.Calls == frames
                           : active is { WasDisposed: false } && subscription.Calls == frames - 1);
        }
        try
        {
            owner.SetCustom(new(doc, false, false, true));
            service.Start();
            check(Paused(1, false), "3D · пауза сохраняет текущий фон");
            owner.SetCustom(new(doc.Snapshot(), false, false, true));
            check(Paused(1, true), "3D · замена на паузе освобождает GPU и подписку в потоке GL без публикации");
            service.SetPaused(false);
            check(Paused(2, false), "3D · новый фон загружается при возобновлении");
            // This pulse occurs inside Tick, before the next wait. Only the
            // persistent ownership check can detect that the background is stale.
            owner.Feed.Set(new(Scene.Read(Scenes.Program.Pulse),
                new StudioCheck.SampleOnRead(25, () => owner.SetCustom(new(doc, false, false, true))), false));
            check(Paused(2, true) && ReferenceEquals(owner.Custom?.Document, doc),
                "3D · смена фона внутри черновика не теряется между ожиданиями");
            service.SetPaused(false);
            check(Paused(3, false), "3D · после черновика возобновляется выбранный фон");
            owner.Feed.Set(new(Scene.Read(Scenes.Program.Pulse), new StudioCheck.SampleOnRead(50, () =>
            {
                owner.SetCustom(new(doc.Snapshot(), false, false, true));
                service.SetPaused(false);
            }), false));
            check(Paused(4, false), "3D · немедленное возобновление не переносит старую подписку на замену");
            owner.SetCustom(null);
            check(Paused(4, true), "3D · снятие на паузе освобождает GPU и подписку без нового кадра");

            check(service.ProviderDemand(widgets, false, false) == (true, true, MusicAccess.Artwork),
                "3D · видимые виджеты запрашивают FPS и обложку");
            owner.SetCustom(new(doc, false, false, true));
            check(service.ProviderDemand(widgets, false, false) == (false, false, MusicAccess.Off) &&
                service.ProviderDemand(widgets, true, false) == (true, false, MusicAccess.Off) &&
                service.ProviderDemand(widgets, false, true) == (false, false, MusicAccess.Playback) &&
                service.ProviderDemand(widgets, true, true) == (true, false, MusicAccess.Playback),
                "3D · скрытым виджетам остаются только обнаружение игры и воспроизведение для правил");
            service.RejectCustom(owner.Custom!);
            check(service.ProviderDemand(widgets, false, false) == (false, false, MusicAccess.Off) &&
                service.ProviderDemand(widgets, true, true) == (true, false, MusicAccess.Playback),
                "3D · отказ сцены не возвращает FPS и метаданные скрытых виджетов");
            owner.SetCustom(null);
            check(service.ProviderDemand([widgets[0] with { Opacity = 0 }, widgets[1] with { ShowCover = false }],
                false, false) == (false, false, MusicAccess.Text), "3D · прозрачный FPS отключён, музыка без обложки");
        }
        finally { owner.ShutdownAsync().GetAwaiter().GetResult(); }
    }

    internal static void CheckOutputSafety(Action<bool, string> check)
    {
        var doc = new StudioDocument
        {
            Work = new() { Widgets = [new("note", "text", 20, 20, 280, 64, "QA PRIVATE")] },
            Game = new() { Widgets = [new("sky", "weather", 20, 20, 292, 100)] }
        };
        var owner = new JungleController(doc, out var service);
        using var music = new StudioMusic(true);
        using var game = new StudioGame(true);
        var pixels = new byte[960 * 480 * 4];
        var panel = new DisplayProfile("Windows", null, new(480, 240), RotateFlipType.RotateNoneFlipNone, 30, 0, 0)
            { Choice = new(new string('F', 64)) };
        static bool HasInk(Bitmap image)
        {
            for (int y = 0; y < image.Height; y += 3)
                for (int x = 0; x < image.Width; x += 3)
                    if (image.GetPixel(x, y).R > 100) return true;
            return false;
        }
        bool ShowsText(bool visible, DisplayProfile profile)
        {
            using var pending = owner.TakeMonitorFrame(profile);
            service.PublishFrame(pixels, default, null, false, owner.Layout, music, game,
                owner.Layout, owner.Options, service.pauseEpoch);
            using var preview = owner.CopyLatest(0, out _);
            using var native = owner.OutputFrame(0, out _);
            using var adaptive = owner.TakeMonitorFrame(profile);
            return pending == null && new[] { preview, native, adaptive }.All(b => b != null && HasInk(b) == visible);
        }
        bool Advance(int count = 1)
        {
            long before = service.LastFrameNumber;
            return SpinWait.SpinUntil(() => service.LastFrameNumber >= before + count || service.Failure != null, 15000)
                && service.Failure == null;
        }
        BridgeReply Stage(long revision) => StudioTools.Execute(owner, "qa", "screen_draft_3d",
            JsonSerializer.SerializeToElement(new { session = "qa", expectedRevision = revision, preview = false,
                scene = """{"version":1,"objects":[{"id":"a","shape":"box","name":"A","color":"#AAAAAA"}]}""" }));

        var window = new AtlasWindow(owner, isolated: true);
        try
        {
            using var png = new MemoryStream();
            using (var tile = new Bitmap(1, 1)) tile.Save(png, ImageFormat.Png);
            var part = new Part("a", "box", "A", "#FFFFFF") { Texture = png.ToArray() };
            owner.SetCustom(new(new(1, [part]) { ShowWidgets = false }, false, false, true));
            var failed = owner.Custom!;
            check(Stage(owner.SceneRevision).Ok && owner.AssistantDraft?.Objects[0].Texture == part.Texture,
                "3D · черновик сохраняет исходную текстуру");
            var old = owner.SceneState;
            check(ShowsText(false, panel), "3D · отключённые виджеты скрыты на самой сцене");
            service.RejectCustom(failed);
            check(owner.CustomFailed && owner.Custom == null && owner.SceneRevision == old.Revision + 1 && owner.AssistantDraft == null,
                "3D · отказ аннулирует ревизию и черновик");
            check(Stage(old.Revision).Code == "conflict" && owner.TryStageScene(old, old.Draft) == null &&
                owner.AssistantDraft == null, "3D · устаревшие и начатые до отказа записи отклонены");
            check(ShowsText(false, panel) && ShowsText(false, panel with { Name = "QA" }),
                "3D · после отказа текст скрыт в предпросмотре, обычном и адаптивном выводе");
            window.CheckWidgetVisibility(false, check);
            owner.SetCustom(null);
            check(!owner.CustomFailed && ShowsText(true, panel), "3D · явный возврат водоблока снова показывает текст");
            window.CheckWidgetVisibility(true, check);

            check(window.HidePausedWidgets(failed with { Document = failed.Document.Snapshot() }),
                "3D · при смене фона на паузе прежний текст убран из буфера просмотра");
            owner.SetMode("game");
            // Simulate an unavailable landscape after validation, before starting the offscreen worker.
            owner.Custom!.Document.Landscape = "qa-missing";
            service.Start();
            check(Advance() && owner.CustomFailed && !owner.SceneState.ShowWidgets,
                "3D · InvalidDataException окружения возвращает водоблок без виджетов");
            owner.TryWeather("rain");
            owner.SetCustom(new(new(1, [part]), false, false, true));
            service.RejectCustom(failed);
            using var pending = owner.TakeMonitorFrame(panel);
            check(Advance() && owner.Custom != null && !owner.CustomFailed, "3D · запоздалый отказ не меняет новый фон");
            using var preview = owner.CopyLatest(0, out _);
            using var native = owner.OutputFrame(0, out _);
            using var adaptive = owner.TakeMonitorFrame(panel);
            check(preview != null && native == null && adaptive == null, "3D · примерка с виджетом погоды остаётся локальной");
            owner.TryWeather(null);
            check(Advance(2), "3D · после примерки рендер работает");
            using var resumed = owner.OutputFrame(0, out _);
            using var monitor = owner.TakeMonitorFrame(panel);
            check(resumed != null && monitor != null, "3D · отмена примерки возобновляет оба выхода");

            var screen = MonitorOutput.NewBuffer(NativeSize);
            owner.Feed.Set(new(owner.Custom!.Document, WindowsSignals.Simulate(50), false));
            service.Frames.Published += () => throw new InvalidOperationException("QA");
            check(service.completion.Task.Wait(15000) && service.Failure?.InnerException?.Message == "QA",
                "3D · виртуальный сбой завершил общий рендер");
            check(!owner.Feed.TryRead(screen, out var error) && !string.IsNullOrEmpty(error),
                "3D · при остановке общего рендера студия получает ошибку");
            owner.Feed.Set(null);
            owner.Feed.Set(new(failed.Document, WindowsSignals.Simulate(50), false));
            check(!owner.Feed.TryRead(screen, out var next) && next != null && next == error,
                "3D · новый запрос после остановки тоже получает ошибку");
        }
        finally
        {
            window.Close();
            owner.ShutdownAsync().GetAwaiter().GetResult();
            service.ForgetPanel();
            service.latest?.Dispose();
            service.spare?.Dispose();
            service.translucent?.Dispose();
        }
    }
}

internal sealed partial class CustomBackground
{
    internal bool Empty => gpu == null && current == null && signals == null && sample == null;
    internal GpuScene? ActiveGpu => gpu;
    internal GpuScene TrackSubscription(IDisposable subscription)
    {
        if (gpu == null || signals != null || current?.Demo != true) throw new InvalidOperationException();
        signals = (subscription, () => throw new InvalidOperationException("Чтение датчиков на паузе"));
        return gpu;
    }
}

internal sealed partial class GpuScene
{
    internal bool WasDisposed => disposed;
}

internal partial class AtlasWindow
{
    internal bool HidePausedWidgets(SceneSelection selection)
    {
        var pixels = new int[960 * 480];
        bool HasText()
        {
            previewBuffer.CopyPixels(pixels, 960 * 4, 0);
            return pixels.Any(p => (p & 0xFFFFFF) != 0);
        }
        SetPaused(true);
        bool before = HasText();
        controller.SetCustom(selection);
        RefreshBackground();
        bool cleared = !HasText();
        SetPaused(false);
        return before && cleared;
    }

    internal void CheckWidgetVisibility(bool visible, Action<bool, string> check)
    {
        nextStatus = 0;
        Tick();
        var original = controller.Document;
        if (!visible) AddWidget("clock");
        check(Handles.IsEnabled == visible && WidgetCards.IsEnabled == visible && WidgetList.IsEnabled == visible &&
            SelectionName.Text == $"На экране · {(visible ? 1 : 0)}" && ReferenceEquals(original, controller.Document) &&
            (visible || !HandleWidgetKey(Key.Space, ModifierKeys.None)),
            visible ? "3D · команды и счётчик восстановлены" : "3D · команды заблокированы и счётчик обнулён");
    }
}
