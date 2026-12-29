global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Net.Http;
global using System.Threading;
global using System.Threading.Tasks;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Windows;

namespace JungleScreen;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        JungleController? controller = null;
        FileStream? profileLock = null;
        try
        {
            if (args is ["--studio", .. var studioArgs]) return Scenes.Program.Main(studioArgs);
#if STUDIO_CHECK
            if (args is ["--editor-frame", var previewFolder]) return StudioCheck.EditorFrame(previewFolder);
            if (args is ["--frames", var movie, var raw]) return StudioCheck.Frames(movie,raw);
            if (args is ["--cinema", var path, var folder]) return StudioCheck.Cinema(path,folder);
            if (args is ["--qa", var dir]) return StudioCheck.Run(dir);
            if (args is ["--measure", var mode, var duration] && int.TryParse(duration, out int seconds))
                return StudioCheck.Measure(mode, seconds);
#endif
            if (args is ["--mcp"]) return StudioBridge.RunStdio();
            if (args is ["--capture", _] or ["--capture-scene", _, _])
            {
                string file = args[^1];
                var captureScene = args.Length == 3 ? Scenes.Scene.Read(args[1]) : null;
                controller = new JungleController(new SceneOptions());
                if (captureScene != null) controller.SetCustom(new(captureScene, false, false, true));
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(15))
                {
                    using var frame = controller.OutputFrame(0, out _);
                    if (controller.SceneFailure != null || controller.CustomFailed)
                        throw new InvalidOperationException("Сбой отрисовки кадра.", controller.SceneFailure);
                    if (frame != null)
                    {
                        using var codec = new PanelJpeg();
                        var profile = new DisplayProfile("Jungle Leopard", null, JungleSceneService.NativeSize,
                            System.Drawing.RotateFlipType.RotateNoneFlipNone, 30, 60_000, 78);
                        var jpeg = codec.Encode(frame, profile.JpegQuality, profile.MaxJpegBytes)
                            ?? throw new InvalidDataException("JPEG вне лимита.");
                        JpegFrame.Validate(jpeg, profile);
                        JungleLeopardProtocol.Pack(jpeg, new byte[jpeg.Length + 6]);
                        using var stream = new FileStream(file, FileMode.CreateNew);
                        frame.Save(stream, ImageFormat.Png);
                        return 0;
                    }
                    Thread.Sleep(35);
                }
                throw new TimeoutException(controller.SceneStatus);
            }
            bool allowMcp = args.Contains("--allow-mcp");
            var launch = args.Where(a => a != "--allow-mcp").ToArray();
            Scenes.Scene? custom = null;
            if (launch is ["--scene", var scenePath, .. var remaining])
            {
                custom = Scenes.Scene.Read(scenePath);
                if (custom.Objects.Count == 0 && custom.Landscape=="none") throw new InvalidDataException("Пустая сцена.");
                launch = remaining;
            }
            bool scenario = launch is ["--scenario"];
            bool triggers = launch is ["--triggers"];
            bool demo = scenario || triggers || launch is ["--demo"];
            if (!demo && launch.Length != 0 && launch is not ["--live"])
                throw new ArgumentException("ScreenEditor.exe [--scene file.screenscene] [--demo | --scenario | --triggers | --live] [--allow-mcp] | --studio | --capture кадр.png | --mcp");
            if (!demo) profileLock = JungleController.OpenProfileLock();
            controller = new JungleController(demo ? new SceneOptions() : null);
            if (launch is ["--live"]) controller.ApplyOptions(controller.Options with { LiveCpu = true });
            if (custom != null) controller.SetCustom(new(custom, false, SystemParameters.ClientAreaAnimation, demo));
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new AtlasWindow(controller, isolated: controller.IsDemo);
            if (scenario) window.StartScenarioExample();
            if (triggers) window.StartTriggerExample();
            using var bridge = allowMcp ? StudioBridge.Listen(controller) : null;
            return app.Run(window);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            if (args.Length == 0)
                MessageBox.Show(ex.GetBaseException().Message, "Редактор экрана · Не удалось запустить", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            try { controller?.ShutdownAsync().GetAwaiter().GetResult(); }
            finally { profileLock?.Dispose(); }
        }
    }
}
