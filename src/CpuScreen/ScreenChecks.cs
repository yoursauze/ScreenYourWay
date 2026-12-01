using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;
using CpuScreen.Displays;
using CpuScreen.Telemetry;
using CpuScreen.Visual;

namespace CpuScreen;

internal static class ScreenChecks
{
    public static void Run()
    {
        var reading = new CpuReading(61, 24);
        foreach (var canvas in new[] { ScreenCanvas.Wide, ScreenCanvas.Portrait, ScreenCanvas.Square, ScreenCanvas.Circular })
        {
            using var scene = new CpuScene();
            using var frame = new Bitmap(canvas.Size.Width, canvas.Size.Height, PixelFormat.Format24bppRgb);
            using var graphics = Graphics.FromImage(frame);
            scene.Render(graphics, frame.Size, reading, 2, canvas.Round);
            var first = Hash(frame);
            scene.Render(graphics, frame.Size, reading, 2, canvas.Round);
            Require(first.SequenceEqual(Hash(frame)), $"{canvas} has a non-deterministic frame");
            scene.Render(graphics, frame.Size, reading, 2.45, canvas.Round);
            Require(!first.SequenceEqual(Hash(frame)), $"{canvas} animation did not advance");
            scene.Render(graphics, frame.Size, default, 2, canvas.Round);
            Require(!first.SequenceEqual(Hash(frame)), $"{canvas} missing sensor is indistinguishable");
            if (canvas.Round)
                Require(frame.GetPixel(0, 0).ToArgb() == Color.Black.ToArgb(), "Round preview overscan");
            else
                Require(frame.GetPixel(0, 0).ToArgb() != Color.Black.ToArgb(), $"{canvas} was masked");
        }

        CheckTelemetry();
        CheckSlowTemperature();
        CheckPackets(reading);
        MeasureAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        Console.WriteLine("PASS 4 layouts, deterministic motion, unavailable telemetry, JPEG and USB packet contracts");
    }

    public static async Task MeasureAsync(TimeSpan duration)
    {
        using var lifetime = new CancellationTokenSource(duration);
        using var process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        var startCpu = process.TotalProcessorTime;
        var output = new PanelOutput();
        var device = new TimedDisplay(clock);
        await output.RunAsync(_ => Task.FromResult<IDisplayDevice>(device), () => new CpuReading(61, 24), lifetime.Token);

        process.Refresh();
        var elapsed = clock.Elapsed.TotalSeconds;
        var cpu = 100 * (process.TotalProcessorTime - startCpu).TotalSeconds / elapsed / Environment.ProcessorCount;
        var rate = output.Status.Sent / elapsed;
        var intervals = device.Intervals.Order().ToArray();
        Require(device.Disposed && output.Status.TooLarge == 0 && rate >= 10 && intervals.Length > 0,
            "The synthetic Jungle output could not sustain 10 FPS or dispose cleanly");
        var p95 = intervals[(int)Math.Ceiling(intervals.Length * 0.95) - 1];
        Console.WriteLine(FormattableString.Invariant(
            $"Synthetic Jungle, {elapsed:F1}s: {output.Status.Sent} frames, {rate:F2} FPS, p95 gap {p95:F2} ms, max {intervals[^1]:F2} ms, CPU {cpu:F3}% of {Environment.ProcessorCount} logical cores, WS {process.WorkingSet64 / 1048576d:F1} MiB, high-resolution timer {output.Status.HighResolution}"));
    }

    private static void CheckTelemetry()
    {
        var temperature = HwInfoTemperature.Select([
            new("Motherboard", "CPU Package", "98", "98 °C"),
            new("CPU [#0]: Intel Core", "CPU Package", "51.25", "51,3 °C"),
            new("CPU [#1]: Intel Core", "CPU Package", "59", "59 °F")
        ]);
        Require(temperature == 51.25, "Intel package or locale handling failed");
        Require(HwInfoTemperature.Select([
            new("CPU [#0]: AMD Ryzen", "CPU (Tctl/Tdie)", "71", "71 °C"),
            new("CPU [#0]: AMD Ryzen", "CPU Die (average)", "62", "62 °C")
        ]) == 62, "AMD die selection failed");
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Require(HwInfoTemperature.IsFresh(now.AddSeconds(-15).ToFileTimeUtc(), now), "Temperature freshness boundary");
        Require(!HwInfoTemperature.IsFresh(now.AddSeconds(-16).ToFileTimeUtc(), now), "Stale temperature treated as real");
        Require(Math.Abs(WindowsCpuLoad.GetBusyPercent(new(0, 0, 0), new(45, 80, 20))!.Value - 55) < 0.001, "Windows CPU time calculation");
        Require(WindowsCpuLoad.GetBusyPercent(new(100, 100, 100), new(0, 0, 0)) is null, "CPU counter reset");
    }

    private static void CheckSlowTemperature()
    {
        using var lifetime = new CancellationTokenSource();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var telemetry = new CpuTelemetry(() =>
        {
            started.Set();
            release.Wait();
            return new TemperatureSample(61, "Synthetic", TimeSpan.FromSeconds(1));
        });

        var waiting = telemetry.Status;
        var sampling = telemetry.RunAsync(lifetime.Token);
        try
        {
            Require(started.Wait(TimeSpan.FromSeconds(2)), "The temperature probe did not start");
            Require(SpinWait.SpinUntil(() => telemetry.Status.LoadSource != waiting.LoadSource, TimeSpan.FromSeconds(2)),
                "Temperature probe blocked the Windows load sampler");
            Require(!telemetry.HasSampledTemperature, "A pending temperature probe was treated as complete");
            lifetime.Cancel();
            Require(telemetry.Current == default, "Cancellation kept stale telemetry");
            CpuTelemetry.WaitForStopAsync(sampling).GetAwaiter().GetResult();
            Require(!sampling.IsCompleted, "A blocked probe was expected to remain in its worker");
        }
        finally
        {
            lifetime.Cancel();
            release.Set();
            sampling.GetAwaiter().GetResult();
        }
    }

    private static void CheckPackets(CpuReading reading)
    {
        using var scene = new CpuScene();
        using var encoder = new PanelJpeg();
        var pm = new DisplayProfile("PM128 SUB1", null, ScreenCanvas.Portrait.Size, RotateFlipType.Rotate270FlipNone, 22, 256 * 1024, 68);
        using var frame = new Bitmap(pm.WireSize.Width, pm.WireSize.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(frame))
        using (var orientation = PanelOutput.CreateOrientation(pm))
        {
            graphics.Transform = orientation!;
            var corners = new Point[] { new(0, 0), new(pm.NativeSize.Width, pm.NativeSize.Height) };
            orientation!.TransformPoints(corners);
            Require(corners[0] == new Point(0, pm.WireSize.Height) && corners[1] == new Point(pm.WireSize.Width, 0), "PM128 rotation");
            scene.Render(graphics, pm.NativeSize, reading, 2);
        }

        var jpeg = encoder.Encode(frame, pm.JpegQuality, pm.MaxJpegBytes) ?? throw new InvalidOperationException("PM128 JPEG exceeded limit");
        JpegFrame.Validate(jpeg, pm);
        Require(encoder.Encode(frame, 68, 32) is null, "JPEG size cap was not applied");
        var packet = new byte[ThermalrightPm128Protocol.PackedLength(jpeg.Length)];
        ThermalrightPm128Protocol.Pack(jpeg, packet);
        Require(packet.Length % ThermalrightPm128Protocol.ReportSize == 0, "Invalid HID report count");
        Require(BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(17)) == jpeg.Length, "Invalid HID payload length");
        Require(packet[21] == 0xFF && packet[22] == 0xD8, "Missing JPEG payload in the first report");

        var handshake = ThermalrightPm128Protocol.CreateHandshakeReport();
        Require(handshake[0] == 0 && handshake[13] == 1, "Invalid PM128 handshake");
        handshake[5] = 1;
        handshake[6] = 128;
        Require(ThermalrightPm128Protocol.IsIdentity(handshake, unsolicited: false), "PM128 SUB1 was refused");
        handshake[5] = 2;
        RejectUnsupported(() => ThermalrightPm128Protocol.IsIdentity(handshake, unsolicited: false));

        var command = JungleLeopardProtocol.CreateCommand(JungleLeopardProtocol.IdentityCommand);
        Require(command[0] == 0x55 && command[1] == 0xAA, "Invalid Jungle header");
        var sample = jpeg.AsSpan(0, 1000);
        var envelope = new byte[sample.Length + 6];
        JungleLeopardProtocol.Pack(sample, envelope);
        Require(BinaryPrimitives.ReadInt32LittleEndian(envelope) == sample.Length && sample.SequenceEqual(envelope.AsSpan(4, sample.Length)),
            "Jungle frame envelope");
        Require(BinaryPrimitives.ReadUInt16LittleEndian(envelope.AsSpan(envelope.Length - 2)) ==
            (ushort)envelope.Take(envelope.Length - 2).Sum(value => (int)value), "Jungle frame checksum");

        var v4 = """{"data":{"model":"TXW818-ST7716-1.5inch-hor","region":"fanCoolDevice_v4","version":"3.2","shape":"0AA1","width":360,"height":360,"angle":180}}""";
        InterstellarV4Device.ValidateIdentity(System.Text.Encoding.UTF8.GetBytes(v4));
        RejectUnsupported(() => InterstellarV4Device.ValidateIdentity(System.Text.Encoding.UTF8.GetBytes(v4.Replace("3.2", "3.1"))));
    }

    private static void RejectUnsupported(Action action)
    {
        try { action(); }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Unsupported panel profile was accepted");
    }

    private static byte[] Hash(Bitmap bitmap)
    {
        using var data = new MemoryStream();
        bitmap.Save(data, ImageFormat.Png);
        return SHA256.HashData(data.GetBuffer().AsSpan(0, (int)data.Length));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class TimedDisplay(Stopwatch clock) : IDisplayDevice
    {
        private double? previous;
        public List<double> Intervals { get; } = [];
        public bool Disposed { get; private set; }
        public DisplayProfile Profile { get; } = new("Jungle test", null, ScreenCanvas.Wide.Size, RotateFlipType.RotateNoneFlipNone, 30, 60_000, 78);

        public Task SendAsync(byte[] jpeg, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            JpegFrame.Validate(jpeg, Profile);
            var current = clock.Elapsed.TotalMilliseconds;
            if (previous is double last)
                Intervals.Add(current - last);
            previous = current;
            return Task.CompletedTask;
        }

        public void Dispose() => Disposed = true;
    }
}
