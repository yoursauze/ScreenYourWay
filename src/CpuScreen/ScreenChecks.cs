using System.Buffers;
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
        var jpeg = CheckPackets(reading);
        CheckDisplayOperationsAsync().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Task.WhenAll(CheckBoundedStopAsync(true), CheckBoundedStopAsync(false), CheckPm128HandshakeAsync(jpeg),
            CheckPm128StopAsync(jpeg)).WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        MeasureAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        Console.WriteLine("PASS 4 layouts, deterministic motion, unavailable telemetry, JPEG, USB packets, display controls and stalled PM128 I/O");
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

    private static async Task CheckDisplayOperationsAsync()
    {
        using var lifetime = new CancellationTokenSource();
        string status = "";
        var controls = new DisplayOperations(lifetime.Token, text => status = text);
        var old = new DisplayEndpoint(DisplayKind.JungleLeopard, "old");
        var current = new DisplayEndpoint(DisplayKind.ThermalrightPm128, "current");
        DisplayEndpoint? selected = old;
        bool enabledDuringSelection = false;
        void SelectFirst(IReadOnlyList<DisplayEndpoint> results)
        {
            selected = results.FirstOrDefault();
            enabledDuringSelection |= controls.CanToggle(selected);
        }

        var output = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DisplayEndpoint? connected = null;
        CancellationToken session = default;
        Task Run(PanelOutput _, DisplayEndpoint endpoint, CancellationToken token)
        {
            connected = endpoint;
            session = token;
            return output.Task;
        }

        var search = new TaskCompletionSource<IReadOnlyList<DisplayEndpoint>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scan = controls.ScanAsync(() => search.Task, SelectFirst);
        await controls.ToggleOutputAsync(old, Run);
        await controls.ScanAsync(() => throw new InvalidOperationException("duplicate"), SelectFirst);
        Require(!controls.CanScan && !controls.CanToggle(old) && connected is null && selected is null,
            "Selection or repeated click bypassed discovery");
        search.SetResult([current]);
        await scan;
        Require(!enabledDuringSelection && selected == current && controls.CanToggle(selected), "Discovery published too early");

        var running = controls.ToggleOutputAsync(selected, Run);
        string connecting = status;
        await controls.ScanAsync(() => Task.FromResult<IReadOnlyList<DisplayEndpoint>>([]), SelectFirst);
        Require(connected == current && !controls.CanScan && selected == current && status == connecting &&
            controls.CanToggle(null) && controls.CanStop, "An empty scan or lost selection disabled disconnect");
        using (session.Register(() => throw new IOException("cancel failed")))
            await controls.ToggleOutputAsync(null, Run);
        Require(status.Contains("cancel failed"), "Cancellation failure was lost");
        await controls.ToggleOutputAsync(current, Run);
        Require(session.IsCancellationRequested && !controls.CanScan && !controls.CanToggle(current),
            "Repeated click restarted output during cancellation");
        output.SetCanceled(session);
        await running;
        Require(controls.CanScan && !controls.CanToggle(null) && controls.Output is null, "Stop kept a stale session");

        await controls.ToggleOutputAsync(current, (_, _, _) => Task.FromException(new IOException("connect failed")));
        Require(controls.CanToggle(current) && status.Contains("connect failed"), "Connection failure blocked retry");
        await controls.ScanAsync(() => Task.FromException<IReadOnlyList<DisplayEndpoint>>(new IOException("scan failed")), SelectFirst);
        Require(controls.CanScan && selected is null && !controls.CanToggle(selected) && status.Contains("scan failed"),
            "Failed discovery kept a stale endpoint");

        var late = new TaskCompletionSource<IReadOnlyList<DisplayEndpoint>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closingScan = controls.ScanAsync(() => late.Task, SelectFirst);
        string beforeClose = status;
        lifetime.Cancel();
        late.SetResult([old]);
        await closingScan;
        Require(!controls.CanScan && !controls.CanToggle(old) && selected is null && status == beforeClose,
            "Late discovery updated a closing window");

        using var exit = new CancellationTokenSource();
        var closing = new DisplayOperations(exit.Token, text => status = text);
        var opening = new TaskCompletionSource<IDisplayDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TimedDisplay(Stopwatch.StartNew());
        var panel = closing.ToggleOutputAsync(current, (sender, _, token) =>
            sender.RunAsync(_ => opening.Task, () => default, token));
        string beforeExit = status;
        exit.Cancel();
        Require(!closing.CanToggle(current) && !closing.OutputTask.IsCompleted, "Exit lost the pending connection");
        opening.SetResult(device);
        await panel;
        Require(device.Disposed && closing.Output is null && !closing.CanScan && status == beforeExit,
            "Late connection survived exit or updated a closing window");
    }

    private static async Task CheckBoundedStopAsync(bool closing)
    {
        using var lifetime = new CancellationTokenSource();
        var endpoint = new DisplayEndpoint(DisplayKind.ThermalrightPm128, "stalled");
        var worker = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unblock = new ManualResetEventSlim();
        int updates = 0, attempts = 0;
        var controls = new DisplayOperations(lifetime.Token, _ => updates++);
        Task Run(PanelOutput panel, DisplayEndpoint selected, CancellationToken token)
        {
            attempts++;
            if (!closing)
                token.Register(() => unblock.Wait(TimeSpan.FromSeconds(5)));
            return worker.Task;
        }
        var running = controls.ToggleOutputAsync(endpoint, Run);
        var output = controls.OutputTask;
        var clock = Stopwatch.StartNew();
        try
        {
            if (closing) lifetime.Cancel();
            else await controls.ToggleOutputAsync(null, Run);
            await Task.WhenAll(output, running).WaitAsync(TimeSpan.FromSeconds(3));
            await controls.ToggleOutputAsync(endpoint, Run);
            Require(clock.Elapsed < TimeSpan.FromSeconds(3) && !worker.Task.IsCompleted && attempts == 1 &&
                !controls.CanToggle(endpoint) && !controls.CanScan, "A stalled worker blocked stop or allowed a second connection");
        }
        finally
        {
            worker.TrySetException(new IOException("Late open failure"));
            unblock.Set();
        }
        var release = controls.PendingRelease ?? throw new InvalidOperationException("Lost the pending worker");
        await release.WaitAsync(TimeSpan.FromSeconds(1));
        controls.CheckStoppedOutput();
        if (closing)
            Require(updates == 1 && !controls.CanScan, "Late output changed a closed window");
        else
            Require(controls.CanToggle(endpoint), "Settled worker still blocked reconnect");
    }

    private static async Task CheckPm128HandshakeAsync(byte[] jpeg)
    {
        var listen = TimeSpan.FromMilliseconds(50);
        var guard = TimeSpan.FromSeconds(1);
        var passive = new StalledHid();
        var opening = ThermalrightPm128Device.StartAsync(passive, default, listen);
        try { await opening.WaitAsync(guard); }
        catch (TimeoutException) when (opening.IsFaulted) { }
        Require(opening.IsFaulted && passive.Reads == 1 && passive.Writes == 0 && !passive.Closed.Task.IsCompleted,
            "Stalled passive read allowed an overlapping query or closed its handle");
        passive.ReleaseRead.SetResult();
        await passive.Closed.Task.WaitAsync(guard);
        Require(passive.Reads == 1 && passive.Writes == 0, "Late identity resumed the handshake");

        var failed = new StalledHid(query: true);
        failed.ReleaseWrite.SetException(new IOException("Query failed"));
        var request = ThermalrightPm128Device.StartAsync(failed, default, listen);
        try { await request.WaitAsync(guard); }
        catch (IOException error) when (error.Message == "Query failed") { }
        Require(request.IsFaulted && !failed.Closed.Task.IsCompleted, "Failed query lost its pending read");
        failed.ReleaseRead.SetResult();
        await failed.Closed.Task.WaitAsync(guard);

        var duplex = new StalledHid(query: true);
        var query = ThermalrightPm128Device.StartAsync(duplex, default, listen);
        try { await query.WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException) when (query.IsFaulted) { }
        Require(query.IsFaulted && duplex.Reads == 2 && duplex.Writes == 1 && !duplex.Closed.Task.IsCompleted,
            "Duplex timeout did not isolate both pending reports");
        duplex.ReleaseRead.SetResult();
        await duplex.ReadFinished.Task.WaitAsync(guard);
        Require(!duplex.Closed.Task.IsCompleted, "Reader closed the pending writer");
        duplex.ReleaseWrite.SetException(new IOException("Late write failure"));
        await duplex.Closed.Task.WaitAsync(guard);
        Require(duplex.Closes == 1 && duplex.Reads == 2 && duplex.Writes == 1, "Late handshake resumed I/O");

        var ready = new StalledHid(query: true);
        ready.ReleaseRead.SetResult();
        ready.ReleaseWrite.SetResult();
        using (var device = await ThermalrightPm128Device.StartAsync(ready, default, listen).WaitAsync(guard))
        {
            await device.SendAsync(jpeg, default).WaitAsync(guard);
            await device.SendAsync(jpeg, default).WaitAsync(guard);
        }
        int reports = ThermalrightPm128Protocol.PackedLength(jpeg.Length) / ThermalrightPm128Protocol.ReportSize;
        Require(ready.Reads == 2 && ready.Writes == 1 + 2 * reports && ready.Closes == 1,
            "Cooperative listen, active query or repeated frame transfer failed");
    }

    private static async Task CheckPm128StopAsync(byte[] jpeg)
    {
        var guard = TimeSpan.FromSeconds(1);
        var endpoint = new DisplayEndpoint(DisplayKind.ThermalrightPm128, "virtual");
        using var lifetime = new CancellationTokenSource();
        int updates = 0;
        var controls = new DisplayOperations(lifetime.Token, _ => updates++);
        var stream = new StalledHid();
        var pool = new ReportPool();
        using var device = new ThermalrightPm128Device(stream, pool);
        var running = controls.ToggleOutputAsync(endpoint, (panel, _, token) =>
            panel.RunAsync(_ => Task.FromResult<IDisplayDevice>(device), () => default, token));
        var first = controls.Output!;
        Require(stream.Writes == 1 && pool.Rents == 1, "The synthetic frame never reached HID");
        var concurrent = device.SendAsync(jpeg, default);
        try { await concurrent.WaitAsync(guard); }
        catch (InvalidOperationException) { }
        Require(concurrent.IsFaulted && pool.Rents == 1, "Overlapping writes shared a HID session");
        await controls.ToggleOutputAsync(null, (_, _, _) => throw new InvalidOperationException("duplicate"));
        await running.WaitAsync(guard);
        Require(first.Status.Sent == 0 && !stream.Closed.Task.IsCompleted && pool.Returns == 0 && controls.CanToggle(endpoint),
            "Cancelled send waited on HID, counted a frame or released a live report");
        var retry = device.SendAsync(jpeg, default);
        try { await retry.WaitAsync(guard); }
        catch (ObjectDisposedException) { }
        Require(retry.IsFaulted && pool.Rents == 1, "Retired HID accepted another frame");

        var next = new StalledHid();
        var replacement = controls.ToggleOutputAsync(endpoint, (_, _, token) => ThermalrightPm128Device.StartAsync(next, token));
        var second = controls.Output;
        int before = updates;
        stream.ReleaseWrite.SetResult();
        await stream.Closed.Task.WaitAsync(guard);
        Require(stream.BufferIntact && pool.Returns == 1 && stream.Writes == 1 && stream.Closes == 1 &&
            controls.CanStop && controls.Output == second && second != first && updates == before,
            "Late write reused a buffer, continued the frame or changed the replacement session");
        lifetime.Cancel();
        await replacement.WaitAsync(guard);
        Require(!next.Closed.Task.IsCompleted && !controls.CanToggle(endpoint), "Closing reclaimed a pending read");
        next.ReleaseRead.SetResult();
        await next.Closed.Task.WaitAsync(guard);
        Require(updates == before && next.Reads == 1 && next.Writes == 0 && next.Closes == 1,
            "Late read reached the closed window or restarted output");
    }

    private sealed class ReportPool : ArrayPool<byte>
    {
        internal int Rents, Returns;
        public override byte[] Rent(int minimumLength)
        {
            Rents++;
            return new byte[minimumLength];
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            Array.Fill(array, (byte)0xCC);
            Returns++;
        }
    }

    // Apart from the first cooperative listen in query mode, ignore cancellation like a stalled driver.
    private sealed class StalledHid(bool query = false) : MemoryStream
    {
        internal readonly TaskCompletionSource ReleaseRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReleaseWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource ReadFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Reads, Writes, Closes;
        internal bool BufferIntact;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (++Reads == 1 && query)
                await Task.Delay(Timeout.Infinite, token);
            await ReleaseRead.Task;
            Pm128Reply().CopyTo(buffer);
            ReadFinished.SetResult();
            return 37;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Writes++;
            var original = buffer.ToArray();
            await ReleaseWrite.Task;
            BufferIntact = buffer.Span.SequenceEqual(original);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Closes++;
            Closed.TrySetResult();
        }
    }

    private static byte[] CheckPackets(CpuReading reading)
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

        CheckPm128Identity();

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
        return jpeg;
    }

    private static ReadOnlySpan<byte> Pm128Signature => [0xDA, 0xDB, 0xDC, 0xDD];

    private static byte[] Pm128Reply()
    {
        var reply = new byte[37];
        Pm128Signature.CopyTo(reply.AsSpan(1));
        reply[5] = 1;
        reply[6] = 128;
        reply[13] = 1;
        reply[17] = 0x10;
        return reply;
    }

    private static void CheckPm128Identity()
    {
        var request = ThermalrightPm128Protocol.CreateHandshakeReport();
        Require(request.Length == 513 && request[0] == 0 && request[13] == 1 &&
            request.AsSpan(1, 4).SequenceEqual(Pm128Signature), "Invalid PM128 handshake");

        var reply = Pm128Reply();
        foreach (bool unsolicited in new[] { false, true })
        {
            Require(ThermalrightPm128Protocol.IsIdentity(reply, unsolicited), "PM128 SUB1 was refused");
            foreach (int length in new[] { 21, 36, 38, 513 })
            {
                var invalid = new byte[length];
                reply.AsSpan(0, Math.Min(reply.Length, length)).CopyTo(invalid);
                Require(!ThermalrightPm128Protocol.IsIdentity(invalid, unsolicited), $"Accepted {length}-byte PM128 reply");
            }
            foreach (int index in new[] { 0, 1, 2, 3, 4, 13, 17 })
            {
                var corrupt = reply.ToArray();
                corrupt[index] ^= 0x80;
                Require(!ThermalrightPm128Protocol.IsIdentity(corrupt, unsolicited), $"Accepted corrupt PM128 byte {index}");
            }
            foreach (var (model, variant) in new (byte, byte)[] { (128, 0), (128, 2), (68, 1) })
            {
                var unsupported = reply.ToArray();
                unsupported[5] = variant;
                unsupported[6] = model;
                RejectUnsupported(() => ThermalrightPm128Protocol.IsIdentity(unsupported, unsolicited));
            }
        }

        reply[17] = 0;
        Require(ThermalrightPm128Protocol.IsIdentity(reply, unsolicited: false) &&
            !ThermalrightPm128Protocol.IsIdentity(reply, unsolicited: true), "PM128 zero marker requires a query");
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
