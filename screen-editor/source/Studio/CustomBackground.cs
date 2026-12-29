using System.Windows;
using JungleScreen.Scenes;

namespace JungleScreen;

internal record SceneSelection(Scene Document, bool Hardware, bool Motion, bool Demo);

// A rejected background has no selection, but still owns the widget visibility policy.
internal sealed record SceneState(SceneSelection? Selection, bool ShowWidgets, bool Failed, long Revision, Scene? Draft = null);

internal partial class AtlasWindow
{
    private void StudioClick(object sender, RoutedEventArgs e)
    {
        var state = controller.SceneState;
        var current = state.Selection;
        if (current != null || state.Failed)
        {
            string question = state.Failed ? "Не удалось показать сцену. Открыть студию 3D?" : "Продолжить редактировать 3D-сцену?";
            var answer = MessageBox.Show(this, question + "\n\n«Нет» — выбрать водоблок с виджетами. «Отмена» — оставить всё как есть.",
                "Сцена на экране", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.No)
            {
                controller.SetCustom(null);
                RefreshBackground();
                return;
            }
        }
        try
        {
            var editor = new StudioWindow(current?.Document.Snapshot() ?? Scene.Read(Scenes.Program.Startup),
                (doc, hardware, motion) =>
                {
                    controller.SetCustom(new(doc, hardware && !isolated, motion, isolated));
                    RefreshBackground();
                }, isolated, current==null ? Scenes.Program.StartupName : "Сцена на экране") { Owner = this, Feed = controller.Feed, Draft = () => controller.AssistantDraft };
            if (current != null) editor.Resume(current.Hardware, current.Motion);
            editor.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Студия 3D"); }
    }
}

internal sealed partial class JungleController
{
    internal SceneState SceneState => scene.State;
    internal SceneSelection? Custom => SceneState.Selection;
    internal bool CustomFailed => scene.CustomFailed;
    internal void SetCustom(SceneSelection? selection)
    {
        if (IsDemo && selection != null) selection = selection with { Demo = true, Hardware = false };
        scene.SetCustom(selection);
    }
}

internal sealed partial class JungleSceneService
{
    private SceneState state = new(null, true, false, 0);
    internal SceneState State => Volatile.Read(ref state);
    internal SceneSelection? Custom => State.Selection;
    internal bool CustomFailed => State.Failed;

    // Called under frameGate. Publish the entire state before advancing the frame epoch.
    private void ChangeBackground(SceneSelection? selection, bool failed)
    {
        bool showWidgets = failed ? state.ShowWidgets : selection?.Document.ShowWidgets ?? true;
        Volatile.Write(ref state, new(selection, showWidgets, failed, state.Revision + 1));
        Interlocked.Increment(ref pauseEpoch);
        ClearPanel();
        latest?.Dispose();
        latest = null;
    }

    internal void SetCustom(SceneSelection? selection)
    {
        selection?.Document.Validate();
        lock (frameGate) ChangeBackground(selection, failed: false);
        RequestOutputFrame();
    }

    private void RejectCustom(SceneSelection failed)
    {
        lock (frameGate)
        {
            if (!ReferenceEquals(failed, state.Selection)) return;
            ChangeBackground(null, failed: true);
        }
        RequestOutputFrame();
    }
}

// The OpenGL context belongs to the scene worker. Dispose its resources before the context.
internal sealed partial class CustomBackground : IDisposable
{
    private SceneSelection? current;
    private GpuScene? gpu;
    private (IDisposable Subscription, Func<Dictionary<string, double?>> Read)? signals;
    private Dictionary<string, double?>? sample;
    private double lastTime, nextSample;

    // Only the GL worker reads current. A replacement must wait for real demand
    // before acquiring a new context resource or sensor subscription.
    internal bool NeedsRelease(SceneSelection? selection) =>
        current != null && !ReferenceEquals(current, selection);

    internal bool TryRender(SceneSelection? selection, double seconds, byte[] rgba)
    {
        bool changed = !ReferenceEquals(selection, current);
        if (changed)
        {
            if (selection == null)
            {
                Dispose();
                return false;
            }
            // Apply compatible snapshots to a running background, but never carry
            // live readings or an old subscription across a sensor policy change.
            if (current == null || gpu == null || current.Demo != selection.Demo ||
                current.Hardware != selection.Hardware || ReferenceEquals(current.Document, selection.Document) ||
                !gpu.TryEdit(current.Document, selection.Document))
            {
                Dispose();
                gpu = new GpuScene(selection.Document);
                if (!selection.Demo)
                {
                    var source = new WindowsSignals();
                    signals = (source, source.Read);
                    source.SetHardware(selection.Hardware);
                }
            }
            current = selection;
            lastTime = seconds;
        }
        if (selection == null || gpu == null) return false;
        bool refresh = sample == null || seconds >= nextSample;
        if (refresh)
        {
            sample = signals?.Read() ?? WindowsSignals.Simulate(50);
            nextSample = seconds + 1;
        }
        bool animate = selection.Motion && (selection.Document.Landscape!="none" || Dynamics.Moving(selection.Document, sample!));
        if (!changed && !refresh && !animate) return true;
        gpu.Render(sample!, animate ? Math.Clamp(seconds - lastTime, 0, 1) : 0, rgba);
        lastTime = seconds;
        return true;
    }

    public void Dispose()
    {
        var source = signals;
        signals = null;
        sample = null;
        current = null;
        try { gpu?.Dispose(); }
        finally
        {
            gpu = null;
            source?.Subscription.Dispose();
        }
    }
}
