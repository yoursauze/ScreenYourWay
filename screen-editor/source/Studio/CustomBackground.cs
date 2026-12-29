using System.Windows;
using JungleScreen.Scenes;

namespace JungleScreen;

internal record SceneSelection(Scene Document, bool Hardware, bool Motion, bool Demo);

internal partial class AtlasWindow
{
    private void StudioClick(object sender, RoutedEventArgs e)
    {
        var current = controller.Custom;
        if (current != null)
        {
            var answer = MessageBox.Show(this, "Продолжить редактировать 3D-сцену?\n\n«Нет» вернёт водоблок. Сохранённые файлы останутся на диске.",
                "Сцена на экране", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.No)
            {
                controller.SetCustom(null);
                Scene3D.Content = "3D";
                return;
            }
        }
        try
        {
            var editor = new StudioWindow(current?.Document.Snapshot() ?? Scene.Read(Scenes.Program.Startup),
                (doc, hardware, motion) =>
                {
                    controller.SetCustom(new(doc, hardware && !isolated, motion, isolated));
                    Scene3D.Content = "3D ✓";
                }, isolated, current==null ? Scenes.Program.StartupName : "Сцена на экране") { Owner = this, Feed = controller.Feed, Draft = () => controller.AssistantDraft };
            if (current != null) editor.Resume(current.Hardware, current.Motion);
            editor.ShowDialog();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Студия 3D"); }
    }
}

internal sealed partial class JungleController
{
    internal SceneSelection? Custom => scene.Custom;
    internal bool CustomFailed => scene.CustomFailed;
    internal void SetCustom(SceneSelection? selection)
    {
        if (IsDemo && selection != null) selection = selection with { Demo = true, Hardware = false };
        scene.SetCustom(selection);
        SceneRevision++;
        AssistantDraft = null;
    }
}

internal sealed partial class JungleSceneService
{
    private SceneSelection? custom;
    private bool customFailed;
    internal bool CustomFailed => Volatile.Read(ref customFailed);
    internal SceneSelection? Custom => Volatile.Read(ref custom);

    internal void SetCustom(SceneSelection? selection)
    {
        selection?.Document.Validate();
        lock (frameGate)
        {
            Volatile.Write(ref customFailed, false);
            Volatile.Write(ref custom, selection);
            Interlocked.Increment(ref pauseEpoch);
            ClearPanel();
        }
        RequestOutputFrame();
    }

    private void RejectCustom(SceneSelection failed)
    {
        lock (frameGate)
        {
            if (!ReferenceEquals(failed, custom)) return;
            Volatile.Write(ref custom, null);
            Volatile.Write(ref customFailed, true);
            Interlocked.Increment(ref pauseEpoch);
            ClearPanel();
        }
        RequestOutputFrame();
    }
}

// The OpenGL context belongs to the scene worker. Dispose its resources before the context.
internal sealed class CustomBackground : IDisposable
{
    private SceneSelection? current;
    private GpuScene? gpu;
    private WindowsSignals? signals;
    private Dictionary<string, double?>? sample;
    private double lastTime, nextSample;

    internal bool TryRender(SceneSelection? selection, double seconds, byte[] rgba)
    {
        if (!ReferenceEquals(selection, current))
        {
            Dispose();
            current = selection;
            if (selection == null) return false;
            gpu = new GpuScene(selection.Document);
            if (!selection.Demo)
            {
                signals = new();
                signals.SetHardware(selection.Hardware);
            }
            sample = null;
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
        if (!refresh && !animate) return true;
        gpu.Render(sample!, animate ? Math.Clamp(seconds - lastTime, 0, 1) : 0, rgba);
        lastTime = seconds;
        return true;
    }

    public void Dispose()
    {
        gpu?.Dispose();
        signals?.Dispose();
        signals = null;
        gpu = null;
        current = null;
    }
}
