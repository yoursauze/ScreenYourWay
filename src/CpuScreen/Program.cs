using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CpuScreen.Displays;
using CpuScreen.Telemetry;
using CpuScreen.Visual;

namespace CpuScreen;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--self-test"])
            {
                ScreenChecks.Run();
                return 0;
            }

            if (args is ["--measure", var duration])
            {
                if (!int.TryParse(duration, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 2 or > 300)
                    throw new ArgumentException("Укажите длительность замера от 2 до 300 секунд.");
                ScreenChecks.MeasureAsync(TimeSpan.FromSeconds(seconds)).GetAwaiter().GetResult();
                return 0;
            }

            if (args is ["--diagnose"])
            {
                using var lifetime = new CancellationTokenSource();
                var telemetry = new CpuTelemetry();
                var sampling = telemetry.RunAsync(lifetime.Token);
                try
                {
                    var clock = Stopwatch.StartNew();
                    while ((!telemetry.HasSampledTemperature || telemetry.Current.LoadPercent is null) &&
                        !sampling.IsCompleted && clock.Elapsed < TimeSpan.FromSeconds(10))
                        Thread.Sleep(100);

                    Console.OutputEncoding = Encoding.UTF8;
                    Console.WriteLine($"Windows NT {Environment.OSVersion.Version} / {RuntimeInformation.ProcessArchitecture}");
                    Console.WriteLine(telemetry.Status);
                    var endpoints = DisplayDevices.Discover();
                    Console.WriteLine(endpoints.Count == 0 ? "Совместимые USB ID не найдены." : "Обнаруженные USB-устройства:");
                    foreach (var endpoint in endpoints)
                        Console.WriteLine($"  {endpoint.Name}");
                    return 0;
                }
                finally
                {
                    lifetime.Cancel();
                    CpuTelemetry.WaitForStopAsync(sampling).GetAwaiter().GetResult();
                }
            }

            if (args is ["--capture", ..] && Console.IsErrorRedirected)
                Console.OutputEncoding = Encoding.UTF8;

            if (args is ["--capture", var path, var shape, var phase])
            {
                var canvas = ScreenCanvas.ByName(shape);
                if (!double.TryParse(phase, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                    !double.IsFinite(seconds) || seconds is < 0 or > 86_400)
                    throw new ArgumentException("Укажите время сцены в секундах от 0 до 86400.");

                using var scene = new CpuScene();
                using var bitmap = new Bitmap(canvas.Size.Width, canvas.Size.Height, PixelFormat.Format24bppRgb);
                using (var graphics = Graphics.FromImage(bitmap))
                    scene.Render(graphics, canvas.Size, new CpuReading(61, 24), seconds, canvas.Round);
                FileStream output;
                try
                {
                    output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                }
                catch (IOException) when (File.Exists(path))
                {
                    Console.Error.WriteLine($"Файл «{path}» уже существует. Выберите другое имя для PNG.");
                    return 1;
                }
                using (output)
                    bitmap.Save(output, ImageFormat.Png);
                return 0;
            }

            if (args.Length != 0)
                throw new ArgumentException("Команды: --self-test, --diagnose, --measure <секунды>, --capture <путь.png> <wide|portrait|square|round> <секунды>.");

            ApplicationConfiguration.Initialize();
            Application.Run(new ScreenWindow());
            return 0;
        }
        catch (Exception error) when (args is ["--capture", ..])
        {
            Console.Error.WriteLine($"Не удалось сохранить PNG. {error.Message}");
            return 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
