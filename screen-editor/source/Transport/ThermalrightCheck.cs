#if STUDIO_CHECK
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using TrDevice = JungleScreen.ThermalrightPm128Device;
using TrProtocol = JungleScreen.ThermalrightPm128Protocol;

namespace JungleScreen;

internal static partial class StudioCheck
{
    private static readonly TrDevice.HidInfo ThermalrightHid = new(0x0416, 0x5302, 37, 513);
    private static readonly TrProtocol.Panel Pm128Panel = TrProtocol.ParseIdentity(ThermalrightReply(128, 1), true)
        ?? throw new InvalidOperationException("PM128 SUB1");

    private static byte[] ThermalrightReply(byte model, byte sub, bool full = true)
    {
        var report = new byte[37];
        report[1] = 0xda;
        report[2] = 0xdb;
        report[3] = 0xdc;
        report[4] = 0xdd;
        report[5] = sub;
        report[6] = model;
        report[13] = 1;
        if (full) report[17] = 0x10;
        return report;
    }

    // The input queue and the captured output are independent like the two HID endpoints.
    private sealed class VirtualThermalright(params byte[][] initial) : MemoryStream
    {
        private readonly Queue<byte[]> announced = new(initial);
        private readonly TaskCompletionSource<byte[]> response = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal byte[]? Reply;
        internal Action? OnWrite;
        internal int Reads, Writes;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (buffer.Length != 37) throw new InvalidDataException("Thermalright · размер входного отчёта");
            Reads++;
            var report = announced.TryDequeue(out var first) ? first :
                await response.Task.WaitAsync(token).ConfigureAwait(false);
            report.CopyTo(buffer);
            return report.Length;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            if (buffer.Length != 513 || buffer.Span[0] != 0)
                throw new InvalidDataException("Thermalright · границы выходного отчёта");
            Writes++;
            Write(buffer.Span);
            OnWrite?.Invoke();
            if (Reply != null) response.TrySetResult(Reply);
            return ValueTask.CompletedTask;
        }
    }

    private static void CheckThermalrightIdentity()
    {
        var path = $@"\\?\hid#vid_0416&pid_5302&mi_00#7&abc&0&0000#{WindowsDeviceInterfaces.Hid:B}";
        string[] wrongPaths = [path.Replace("0416", "0417"), path.Replace("5302", "8001"),
            path.Replace("mi_00", "mi_01"), path.Replace("mi_00", "mi_00&col01"),
            path.Replace("7&abc&0&0000", ""), path.Replace("abc", @"..\abc"), path + "x",
            path.Replace(WindowsDeviceInterfaces.Hid.ToString("B"), WindowsDeviceInterfaces.ComPort.ToString("B"))];
        Check(TrDevice.MatchesPath(path.ToUpperInvariant()) && wrongPaths.All(p => !TrDevice.MatchesPath(p)),
            "Thermalright · только HID 0416:5302 MI_00 с одним экземпляром и GUID HID");
        var hid = ThermalrightHid;
        foreach (var bad in new[] { hid with { Vendor = 0 }, hid with { Product = 0x8001 },
            hid with { Input = 36 }, hid with { Input = 38 }, hid with { Output = 512 }, hid with { Output = 514 } })
        {
            using var refused = new VirtualThermalright(ThermalrightReply(128, 1));
            if (!Rejects<NotSupportedException>(() => TrDevice.StartAsync(refused, bad, default).GetAwaiter().GetResult()) ||
                refused.Reads != 0 || refused.Writes != 0 || refused.CanRead)
                throw new InvalidOperationException("Thermalright · проверка HID должна предшествовать обмену");
        }
        Check(TrDevice.SupportsReports(37, 513), "Thermalright · VID/PID и 37/513 проверены до чтения и запроса");

        var pm = ThermalrightReply(128, 1);
        var solicited = ThermalrightReply(128, 1, full: false);
        List<byte[]> malformed = [pm[..36], [.. pm, 0]];
        foreach (int i in new[] { 0, 1, 2, 3, 4, 13, 17 })
        {
            byte[] corrupt = pm.ToArray();
            corrupt[i] ^= 0x80;
            malformed.Add(corrupt);
        }
        using var announcement = new VirtualThermalright(pm);
        using var pmDevice = TrDevice.StartAsync(announcement, hid, default).GetAwaiter().GetResult();
        Check(malformed.All(r => TrProtocol.ParseIdentity(r, false) == null && TrProtocol.ParseIdentity(r, true) == null)
            && TrProtocol.ParseIdentity(solicited, true) is null && TrProtocol.ParseIdentity(solicited, false) == Pm128Panel
            && TrProtocol.ParseIdentity(pm, true) is { Model: 128, Variant: 1 }
            && TrProtocol.ParseIdentity(ThermalrightReply(128, 2), true) is { Model: 128, Variant: 2 } other
            && other != Pm128Panel && pmDevice.Profile == Pm128Panel.Display && announcement.Reads == 1 && announcement.Writes == 0,
            "Thermalright · длина, ID отчёта, сигнатура, команда, маркер и совместимость PM128 SUB1");

        var markerless58 = ThermalrightReply(58, 0, full: false);
        var zeroCommand58 = markerless58.ToArray();
        zeroCommand58[13] = 0;
        var full58 = ThermalrightReply(58, 0);
        var bad58 = new List<byte[]>();
        foreach (int i in new[] { 7, 8, 13, 17 })
        {
            byte[] corrupt = markerless58.ToArray();
            corrupt[i] = 0xfe;
            bad58.Add(corrupt);
        }
        foreach (bool unsolicited in new[] { false, true })
        {
            string mode = unsolicited ? "пассивно" : "по запросу";
            var compactPanel = TrProtocol.ParseIdentity(markerless58, unsolicited);
            Check(compactPanel is { KeepAlive: true, Jpeg: false, Display.NativeSize: { Width: 240, Height: 320 } } &&
                TrProtocol.ParseIdentity(zeroCommand58, unsolicited) == compactPanel &&
                TrProtocol.ParseIdentity(full58, unsolicited) is
                    { KeepAlive: false, Jpeg: false, Display.NativeSize: { Width: 320, Height: 240 } },
                $"Thermalright · PM58 SUB0 {mode}, объявление без маркера и полный ответ");
            Check(bad58.All(r => TrProtocol.ParseIdentity(r, unsolicited) == null) &&
                TrProtocol.ParseIdentity(markerless58[..9], unsolicited) == null,
                $"Thermalright · PM58 SUB0 {mode}, отказ повреждённому и укороченному объявлению");
        }

        (byte Model, byte Sub)[] invalid = [(0, 0), (1, 48), (1, 50), (36, 0), (49, 1), (54, 3), (58, 1),
            (10, 6), (13, 6), (63, 2), (68, 1), (69, 5), (128, 3), (128, 255), (255, 255)];
        foreach (var (model, sub) in invalid)
        {
            using var unknown = new VirtualThermalright(ThermalrightReply(model, sub));
            if (!Rejects<NotSupportedException>(() =>
                TrDevice.StartAsync(unknown, hid, default).GetAwaiter().GetResult()) ||
                unknown.Writes != 0 || unknown.CanRead)
                throw new InvalidOperationException($"Thermalright · не отклонён PM{model} SUB{sub}");
        }
        Check(true, "Thermalright · неподтверждённые PM/SUB отклонены без записи, поток закрыт");

        var expected = new byte[513];
        expected[1] = 0xda;
        expected[2] = 0xdb;
        expected[3] = 0xdc;
        expected[4] = 0xdd;
        expected[13] = 1;
        var wait = TimeSpan.FromMilliseconds(75);
        using var queried = new VirtualThermalright(solicited) { Reply = ThermalrightReply(69, 2, full: false) };
        using var connected = TrDevice.StartAsync(queried, hid, default, listenTimeout: wait).GetAwaiter().GetResult();
        Check(connected.Profile.Name == "Thermalright PM69 SUB2" && queried.Reads == 3 && queried.Writes == 1
            && queried.ToArray().SequenceEqual(expected) && TrProtocol.CreateHandshakeReport().SequenceEqual(expected),
            "Thermalright · неполное объявление, таймаут, один точный запрос и ответ без маркера");
        using var refusedReply = new VirtualThermalright { Reply = ThermalrightReply(128, 99, full: false) };
        Check(Rejects<NotSupportedException>(() => TrDevice.StartAsync(refusedReply, hid, default,
                listenTimeout: wait).GetAwaiter().GetResult()) && !refusedReply.CanRead &&
            refusedReply.ToArray().SequenceEqual(expected), "Thermalright · после отказа по SUB нет кадра");

        using var cancelled = new CancellationTokenSource();
        using var silent = new VirtualThermalright();
        var opening = TrDevice.StartAsync(silent, hid, cancelled.Token);
        cancelled.Cancel();
        using var eof = new VirtualThermalright(Array.Empty<byte>());
        using var failed = new VirtualThermalright { OnWrite = () => throw new IOException("HID") };
        Check(Rejects<OperationCanceledException>(() => opening.GetAwaiter().GetResult()) && !silent.CanRead &&
            silent.Writes == 0 && Rejects<IOException>(() => TrDevice.StartAsync(eof, hid, default)
                .GetAwaiter().GetResult()) && !eof.CanRead && eof.Writes == 0 &&
            Rejects<IOException>(() => TrDevice.StartAsync(failed, hid, default, listenTimeout: wait)
                .GetAwaiter().GetResult()) && !failed.CanRead && failed.Writes == 1,
            "Thermalright · отмена чтения, EOF, ошибка запроса и освобождение HID");
    }

    // Independent wire oracle: build one contiguous message, insert report IDs every 512 bytes.
    private static byte[] ThermalrightPackets(byte[] payload, int width, int height, bool rgb = false)
    {
        var raw = new byte[payload.Length + 20];
        raw[0] = 0xda;
        raw[1] = 0xdb;
        raw[2] = 0xdc;
        raw[3] = 0xdd;
        raw[4] = raw[12] = 2;
        if (rgb) raw[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(8), (ushort)width);
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(10), (ushort)height);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(16), payload.Length);
        payload.CopyTo(raw, 20);
        var result = new byte[(int)Math.Ceiling(raw.Length / 512d) * 513];
        for (int i = 0; i < raw.Length; i++) result[i + i / 512 + 1] = raw[i];
        return result;
    }

    private static void CheckThermalrightPacking()
    {
        foreach (int length in new[] { 1, 491, 492, 493, 1003, 1004, 1005, 256 * 1024 })
        {
            var payload = new byte[length];
            for (int i = 0; i < length; i++) payload[i] = (byte)(13 + i * 7);
            var target = new byte[TrProtocol.PackedLength(length)];
            target.AsSpan().Fill(0xaf);
            TrProtocol.PackValidatedJpeg(payload, target, Pm128Panel, default);
            if (!target.SequenceEqual(ThermalrightPackets(payload, 1280, 480)))
                throw new InvalidOperationException($"PM128 · неверная упаковка {length} байт");
        }
        Check(Rejects<ArgumentException>(() => TrProtocol.PackValidatedJpeg(new byte[493], new byte[513], Pm128Panel, default)) &&
            Rejects<ArgumentOutOfRangeException>(() => TrProtocol.PackedLength(-1)) &&
            Rejects<OverflowException>(() => TrProtocol.PackedLength(int.MaxValue)),
            "Thermalright · упаковка PM128, стыки 492/512, нулевой хвост и проверка длины");

        using var samples = new Bitmap(3, 2, PixelFormat.Format24bppRgb);
        Color[] colors = [Color.Red, Color.Lime, Color.Blue, Color.White, Color.Black, Color.FromArgb(0xA7, 0x54, 0x3D)];
        for (int i = 0; i < colors.Length; i++) samples.SetPixel(i % 3, i / 3, colors[i]);
        byte[] be = [0xf8, 0, 7, 0xe0, 0, 0x1f, 0xff, 0xff, 0, 0, 0xa2, 0xa7];
        byte[] le = [0, 0xf8, 0xe0, 7, 0x1f, 0, 0xff, 0xff, 0, 0, 0xa7, 0xa2];
        var output = new byte[12];
        TrProtocol.ToRgb565(samples, output, true, default);
        bool big = output.SequenceEqual(be);
        TrProtocol.ToRgb565(samples, output, false, default);
        Check(big && output.SequenceEqual(le) && Enumerable.Range(0, 256).Where(i => TrProtocol.BigEndian((byte)i))
            .SequenceEqual([32, 49, 100, 101, 102]),
            "Thermalright · RGB565 BE и LE, порядок строк с выравниванием, точные биты каналов");
    }

    private sealed record ThermalrightCase(byte[] Models, byte[] Subs, int Width, int Height, int Degrees,
        int HeaderWidth, int HeaderHeight, bool Rgb = false, bool Repeat = false, bool Markerless = false);

    private static byte[] ThermalrightPixels(Bitmap image)
    {
        var expected = new byte[image.Width * image.Height * 2];
        int index = 0;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            Color c = image.GetPixel(x, y);
            int word = (c.R / 8) * 2048 + (c.G / 4) * 32 + c.B / 8;
            expected[index++] = (byte)word;
            expected[index++] = (byte)(word >> 8);
        }
        return expected;
    }

    private static void CheckThermalrightFrame(PanelJpeg codec, ThermalrightCase row, byte model, byte sub, byte[] wrongSize)
    {
        var announcement = ThermalrightReply(model, sub, full: !row.Markerless);
        if (row.Markerless) announcement[13] = 0;
        using var hid = new VirtualThermalright(new byte[37], announcement);
        var clock = new PanelClock();
        using var device = TrDevice.StartAsync(hid, ThermalrightHid, default, clock).GetAwaiter().GetResult();
        var profile = device.Profile;
        string name = $"Thermalright PM{model} SUB{sub}";
        var wire = row.Degrees is 90 or 270 ? new Size(row.Height, row.Width) : new Size(row.Width, row.Height);
        if (profile.Name != name || profile.Firmware != null || profile.NativeSize != new Size(row.Width, row.Height) ||
            profile.WireSize != wire || profile.IsRound || 90 * (int)profile.Rotation != row.Degrees ||
            profile.MaxJpegBytes != 256 * 1024 || profile.RecommendedFps != (model == 128 ? 22 : 4) ||
            profile.JpegQuality != (model == 128 ? 68 : 90) ||
            device.RepeatsLastFrame != row.Repeat || device.NeedsKeepAlive || hid.Writes != 0)
            throw new InvalidOperationException($"{name} · профиль");
        device.KeepAliveAsync(default).GetAwaiter().GetResult();
        if (!Rejects<ArgumentException>(() => device.SendAsync(wrongSize, default).GetAwaiter().GetResult()) ||
            !Rejects<ArgumentException>(() => device.SendAsync([0xff, 0xd8, 0xff, 0xd9], default).GetAwaiter().GetResult()) ||
            hid.Writes != 0)
            throw new InvalidOperationException($"{name} · отказ до записи");

        using var frame = new Bitmap(row.Width, row.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(frame))
        {
            g.Clear(Color.White);
            g.FillRectangle(Brushes.Red, 0, 0, row.Width / 2, row.Height / 2);
            g.FillRectangle(Brushes.Lime, row.Width / 2, 0, row.Width / 2, row.Height / 2);
            g.FillRectangle(Brushes.Blue, 0, row.Height / 2, row.Width / 2, row.Height / 2);
        }
        var jpeg = codec.Encode(frame, profile, 0) ?? throw new InvalidOperationException(name + " · JPEG");
        var oversized = new byte[profile.MaxJpegBytes + 1];
        jpeg.CopyTo(oversized, 0);
        oversized[^2] = 0xff;
        oversized[^1] = 0xd9;
        if (!Rejects<ArgumentException>(() => device.SendAsync(oversized, default).GetAwaiter().GetResult()) ||
            hid.Writes != 0)
            throw new InvalidOperationException($"{name} · превышен лимит JPEG");
        using var source = new MemoryStream(jpeg, writable: false);
        using var decoded = new Bitmap(source);
        var corner = decoded.GetPixel(wire.Width / 4, wire.Height / 4);
        bool orientation = row.Degrees switch
        {
            0 => corner is { R: > 230, G: < 25, B: < 25 },
            90 => corner is { R: < 25, G: < 25, B: > 230 },
            180 => corner is { R: > 230, G: > 230, B: > 230 },
            270 => corner is { R: < 25, G: > 230, B: < 25 },
            _ => false
        };
        if (decoded.Size != wire || !orientation)
            throw new InvalidOperationException($"{name} · ориентация {row.Degrees}°");

        var expected = ThermalrightPackets(row.Rgb ? ThermalrightPixels(decoded) : jpeg,
            row.HeaderWidth, row.HeaderHeight, row.Rgb);
        device.SendAsync(jpeg, default).GetAwaiter().GetResult();
        clock.Milliseconds = 999;
        if (!hid.ToArray().SequenceEqual(expected) || device.NeedsKeepAlive)
            throw new InvalidOperationException($"{name} · байты HID или преждевременный повтор");
        clock.Milliseconds++;
        if (device.NeedsKeepAlive != row.Repeat)
            throw new InvalidOperationException($"{name} · удержание");
        device.KeepAliveAsync(default).GetAwaiter().GetResult();
        if (!hid.ToArray().SequenceEqual(row.Repeat ? expected.Concat(expected) : expected) || device.NeedsKeepAlive)
            throw new InvalidOperationException($"{name} · повтор кадра");
        Check(true, $"{name} · {row.Width}×{row.Height}, {row.Degrees}°, {(row.Rgb ? "RGB565" : "JPEG")}, " +
            $"заголовок {row.HeaderWidth}×{row.HeaderHeight}, повтор {(row.Repeat ? "1 с" : "выключен")}");
    }

    private static void CheckThermalrightCancellation(PanelJpeg codec)
    {
        using var hid = new VirtualThermalright(ThermalrightReply(128, 1));
        using var device = TrDevice.StartAsync(hid, ThermalrightHid, default).GetAwaiter().GetResult();
        using var frame = new Bitmap(1280, 480);
        var jpeg = codec.Encode(frame, 68, 256 * 1024) ?? throw new InvalidOperationException("PM128 JPEG");
        using var stop = new CancellationTokenSource();
        hid.OnWrite = stop.Cancel;
        Check(device.Profile == new DisplayProfile("Thermalright PM128 SUB1", null, new(480, 1280),
                RotateFlipType.Rotate270FlipNone, 22, 256 * 1024, 68) &&
            Rejects<OperationCanceledException>(() => device.SendAsync(jpeg, stop.Token).GetAwaiter().GetResult()) &&
            Rejects<OperationCanceledException>(() => device.SendAsync(jpeg, stop.Token).GetAwaiter().GetResult()) &&
            Rejects<OperationCanceledException>(() => device.KeepAliveAsync(stop.Token).GetAwaiter().GetResult()),
            "Thermalright · подключение PM128 SUB1 и отмена до и между отчётами");
        device.KeepAliveAsync(default).GetAwaiter().GetResult();
        Check(hid.Writes == 1 && !device.NeedsKeepAlive, "Thermalright · незавершённый кадр не повторяется");
    }

    // The driver retains the supplied memory even after the caller has cancelled.
    private sealed class StalledHid : MemoryStream, IUsbSource
    {
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Query, FailQuery;
        internal int Reads;
        private int writes;
        internal int Writes => Volatile.Read(ref writes);

        private bool announce;
        public async Task<IDisplayDevice> ConnectAsync(CancellationToken token)
        {
            announce = true;
            return await TrDevice.StartAsync(this, ThermalrightHid, token).ConfigureAwait(false);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (++Reads == 1 && Query) await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
            if (!announce) await Release.Task.ConfigureAwait(false);
            ThermalrightReply(128, 1).CopyTo(buffer);
            return 37;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            Interlocked.Increment(ref writes);
            if (FailQuery) throw new IOException("HID");
            await Release.Task.ConfigureAwait(false);
            throw new IOException("Поздняя ошибка HID");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Closed.TrySetResult();
        }
    }

    private static void CheckThermalrightStalls(PanelJpeg codec)
    {
        var guard = TimeSpan.FromSeconds(2);
        var listen = TimeSpan.FromMilliseconds(60);
        var passive = new StalledHid();
        var opening = TrDevice.StartAsync(passive, ThermalrightHid, default, listenTimeout: listen);
        try
        {
            Check(Rejects<TimeoutException>(() => opening.WaitAsync(guard).GetAwaiter().GetResult()) &&
                opening.IsFaulted && passive.Reads == 1 && passive.Writes == 0 && !passive.Closed.Task.IsCompleted,
                "PM128 · зависшее чтение ограничено, второго чтения и запроса нет");
        }
        finally { passive.Release.TrySetResult(); }
        passive.Closed.Task.WaitAsync(guard).GetAwaiter().GetResult();

        var query = new StalledHid { Query = true, FailQuery = true };
        try
        {
            Check(Rejects<IOException>(() => TrDevice.StartAsync(query, ThermalrightHid, default, listenTimeout: listen)
                .WaitAsync(guard).GetAwaiter().GetResult()) && query.Reads == 2 && query.Writes == 1 &&
                !query.Closed.Task.IsCompleted, "PM128 · зависший ответ не блокирует ошибку запроса");
        }
        finally { query.Release.TrySetResult(); }
        query.Closed.Task.WaitAsync(guard).GetAwaiter().GetResult();

        var duplex = new StalledHid { Query = true };
        try
        {
            var connecting = TrDevice.StartAsync(duplex, ThermalrightHid, default, listenTimeout: listen);
            Check(Rejects<TimeoutException>(() => connecting.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult()) &&
                connecting.IsFaulted && duplex.Reads == 2 && duplex.Writes == 1 && !duplex.Closed.Task.IsCompleted,
                "PM128 · таймаут запроса ограничивает обе зависшие операции");
        }
        finally { duplex.Release.TrySetResult(); }
        duplex.Closed.Task.WaitAsync(guard).GetAwaiter().GetResult();

        using var frame = new Bitmap(1280, 480);
        byte[] jpeg = codec.Encode(frame, 68, 256 * 1024) ?? throw new InvalidOperationException("PM128 JPEG");
        using var stop = new CancellationTokenSource();
        var pending = new StalledHid();
        using var device = pending.ConnectAsync(default).GetAwaiter().GetResult();
        try
        {
            var sending = device.SendAsync(jpeg, stop.Token);
            stop.Cancel();
            Check(Rejects<OperationCanceledException>(() => sending.WaitAsync(guard).GetAwaiter().GetResult()) &&
                sending.IsCanceled && !device.NeedsKeepAlive &&
                Rejects<ObjectDisposedException>(() => device.SendAsync(jpeg, default).WaitAsync(guard).GetAwaiter().GetResult()) &&
                pending.Writes == 1 && !pending.Closed.Task.IsCompleted,
                "PM128 · отмена не ждёт драйвер, зависший сеанс не принимает новые кадры");
        }
        finally { pending.Release.TrySetResult(); }
        pending.Closed.Task.WaitAsync(guard).GetAwaiter().GetResult();
        Check(pending.Writes == 1 && !pending.CanWrite, "PM128 · после поздней ошибки нет продолжения кадра, HID закрыт");
    }

    private static void CheckThermalrightSwitch()
    {
        var editor = new JungleController(new SceneOptions { Effect = "off" });
        var hung = new StalledHid();
        int frames = 0;
        editor.Frames.Published += () => Interlocked.Increment(ref frames);
        var guard = TimeSpan.FromSeconds(3);
        try
        {
            editor.SetPreviewMinimized(true);
            editor.ConnectUsbAsync(hung).WaitAsync(guard).GetAwaiter().GetResult();
            Check(SpinWait.SpinUntil(() => hung.Writes == 1, 15000),
                "PM128 · скрытая сцена начала запись");
            editor.DisconnectUsbAsync().WaitAsync(guard).GetAwaiter().GetResult();
            Check(!editor.HasUsbSession && editor.Delivered == 0 && editor.OutputFailure == null &&
                !hung.Closed.Task.IsCompleted, "PM128 · отключение не ждёт зависшую запись и не засчитывает её");

            var v4 = new TestSink(new DisplayProfile("V4", null, new(360, 360), RotateFlipType.RotateNoneFlipNone,
                4, 60000, 78, true) { Choice = new DisplayChoice(new string('F', 64)) });
            int before = Volatile.Read(ref frames);
            editor.ConnectUsbAsync(v4).WaitAsync(guard).GetAwaiter().GetResult();
            Check(SpinWait.SpinUntil(() => editor.Delivered >= 3, guard) && Volatile.Read(ref frames) - before <= 5,
                "PM128 → V4 · скрытая сцена рисует по запросу новой панели");
            hung.Release.TrySetResult();
            hung.Closed.Task.WaitAsync(guard).GetAwaiter().GetResult();
            Check(SpinWait.SpinUntil(() => editor.Delivered >= 4, guard) && editor.UsbConnected &&
                editor.OutputFailure == null && hung.Writes == 1, "PM128 · поздняя ошибка не прерывает V4");

            before = Volatile.Read(ref frames);
            editor.SetPreviewMinimized(false);
            Check(SpinWait.SpinUntil(() => Volatile.Read(ref frames) - before >= 10, 1000),
                "V4 · восстановленный предпросмотр не ограничен частотой панели");
            editor.SetPreviewMinimized(true);
            editor.DisconnectUsbAsync().WaitAsync(guard).GetAwaiter().GetResult();
            Thread.Sleep(150);
            before = Volatile.Read(ref frames);
            Thread.Sleep(320);
            Check(Volatile.Read(ref frames) == before && !editor.HasUsbSession && v4.Disposed,
                "V4 · скрытая сцена без панели остаётся на паузе");
        }
        finally
        {
            hung.Release.TrySetResult();
            editor.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
        }
    }

    private static void CheckThermalrightRefresh(PanelJpeg codec)
    {
        using var hid = new VirtualThermalright(ThermalrightReply(128, 1));
        var clock = new PanelClock();
        using var device = TrDevice.StartAsync(hid, ThermalrightHid, default, clock).GetAwaiter().GetResult();
        using var portrait = new Bitmap(480, 1280);
        using (var g = Graphics.FromImage(portrait))
        {
            g.Clear(Color.Blue);
            g.FillRectangle(Brushes.Red, 0, 0, 480, 640);
        }
        using var copy = (Bitmap)portrait.Clone();
        byte[] first = codec.Encode(copy, device.Profile, 0) ?? throw new InvalidOperationException("PM128 JPEG");
        byte[] second = codec.Encode(portrait, device.Profile, 180) ?? throw new InvalidOperationException("PM128 JPEG");
        using var decoded = new MemoryStream(second);
        using var image = new Bitmap(decoded);
        device.SendAsync(first, default).GetAwaiter().GetResult();
        clock.Milliseconds = 900;
        device.SendAsync(second, default).GetAwaiter().GetResult();
        hid.SetLength(0);
        clock.Milliseconds = 1000;
        Check(!device.NeedsKeepAlive && !first.SequenceEqual(second) && image.GetPixel(10, 10).B > 230,
            "Thermalright · повороты 270° и 180° дают 90°, новый кадр переносит срок повтора");
        clock.Milliseconds = 1900;
        bool due = device.NeedsKeepAlive;
        device.KeepAliveAsync(default).GetAwaiter().GetResult();
        Check(due && hid.ToArray().SequenceEqual(ThermalrightPackets(second, 1280, 480)) && !device.NeedsKeepAlive,
            "Thermalright · через секунду повторён только последний полностью отправленный JPEG");
    }

    static partial void CheckThermalright(string dir)
    {
        CheckThermalrightIdentity();
        CheckThermalrightPacking();
        using var codec = new PanelJpeg();
        CheckThermalrightCancellation(codec);
        CheckThermalrightStalls(codec);
        CheckThermalrightSwitch();
        JungleSceneService.CheckPausedAppRule(Check);
        CheckThermalrightRefresh(codec);
        using var tiny = new Bitmap(11, 12);
        var wrongSize = codec.Encode(tiny, 85, 8192) ?? throw new InvalidOperationException("Тестовый JPEG");
        ThermalrightCase[] cases =
        [
            new([128], [0, 1], 480, 1280, 270, 1280, 480, Repeat: true),
            new([128], [2], 480, 1280, 0, 1280, 480, Repeat: true),
            new([68], [2], 480, 1280, 0, 1280, 480),
            new([54], [4], 360, 360, 0, 240, 320, Rgb: true),
            new([58], [0], 240, 320, 0, 240, 320, Rgb: true, Repeat: true, Markerless: true),
            new([58], [0], 320, 240, 90, 240, 320, Rgb: true),
            new([13, 17, 18], [5], 960, 320, 180, 960, 320),
            new([10, 16], [5, 7], 960, 540, 180, 960, 540),
            new([63, 64, 114], [3], 1600, 720, 0, 1600, 720),
            new([65, 66, 192], [2, 3, 4], 1920, 462, 0, 1920, 462),
            new([69], [2, 3, 4], 1920, 440, 0, 1920, 440),
            new([1], [49], 1920, 462, 180, 1920, 462)
        ];
        foreach (var row in cases)
        foreach (byte model in row.Models)
        foreach (byte sub in row.Subs)
            CheckThermalrightFrame(codec, row, model, sub, wrongSize);
    }
}

internal sealed partial class JungleSceneService
{
    internal static void CheckPausedAppRule(Action<bool, string> check)
    {
        var doc = new StudioDocument { Triggers = [new("app1", "app", "mode", "game", ProcessName: "test.exe")] };
        var editor = new JungleController(doc, out var scene);
        int scans = 0;
        using var processes = new TriggerProcesses(() =>
        {
            Interlocked.Increment(ref scans);
            return new(IntPtr.Zero, ownsHandle: false);
        });
        using var disabled = new ManualResetEventSlim();
        editor.SetPreviewMinimized(true);
        var waiting = Task.Run(() =>
        {
            using var music = new StudioMusic(true);
            using var game = new StudioGame(true);
            scene.WaitWhilePaused(music, game, rules =>
            {
                WatchApplications(processes, rules);
                if (!rules[0].Enabled) disabled.Set();
            });
        });
        try
        {
            check(SpinWait.SpinUntil(() => Volatile.Read(ref scans) > 0, 3000),
                "Пауза · активное правило запрашивает виртуальный снимок процессов");
            string session = Guid.NewGuid().ToString("N");
            var args = System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                session, version = 1, expectedRevision = doc.Revision, preview = false, id = "app1", enabled = false
            });
            const string tool = "screen_enable_trigger";
            check(StudioTools.Validate(tool, args) == null && StudioTools.Execute(editor, session, tool, args).Ok &&
                disabled.Wait(3000), "Пауза · MCP отключает последнее правило приложения");
            int before = Volatile.Read(ref scans);
            Thread.Sleep(650);
            check(!waiting.IsCompleted && Volatile.Read(ref scans) == before,
                "Пауза · после отключения правила опрос прекратился без возобновления сцены");
        }
        finally
        {
            editor.SetPreviewMinimized(false);
            waiting.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            editor.ShutdownAsync().GetAwaiter().GetResult();
        }
    }
}
#endif
