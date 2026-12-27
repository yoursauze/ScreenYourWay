#if STUDIO_CHECK
using System.Drawing;

namespace JungleScreen;

internal static partial class StudioCheck
{
    private sealed class CorsairSink : MemoryStream
    {
        internal readonly List<byte[]> Reports = [];
        internal readonly PanelClock Clock = new();
        internal JpegHidDevice.HidInfo Info = new(0x1b1c, 0x0c39, 1024, 2);
        internal bool Busy, Stall;
        internal Action? VerifyPath, AfterWrite;

        internal JpegHidDevice Open(CancellationToken token = default) =>
            JpegHidDevice.Start(UsbPanelCatalog.Corsair, this, () => Info, () =>
            {
                PanelAccess.RequireAvailable(Busy);
                VerifyPath?.Invoke();
            }, token, Clock);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            ObjectDisposedException.ThrowIf(!CanWrite, this);
            token.ThrowIfCancellationRequested();
            Reports.Add(buffer.ToArray());
            AfterWrite?.Invoke();
            return Stall ? new ValueTask(Task.Delay(Timeout.Infinite, token)) : ValueTask.CompletedTask;
        }
    }

    // Keep the receiver independent of the sender's constants and block arithmetic.
    private static byte[] ReadCorsairFrame(List<byte[]> reports)
    {
        using var image = new MemoryStream();
        for (int i = 0; i < reports.Count; i++)
        {
            var report = reports[i];
            bool last = i == reports.Count - 1;
            if (report.Length != 1024 || report[0] != 2 || report[1] != 5 || report[2] != 0x40 ||
                report[3] != (last ? 1 : 0) || (report[4] | report[5] << 8) != i)
                throw new InvalidDataException($"Corsair · заголовок отчёта {i}");
            int length = report[6] | report[7] << 8;
            if (length is < 1 or > 1016 || !last && length != 1016 ||
                report.AsSpan(8 + length).ContainsAnyExcept((byte)0))
                throw new InvalidDataException($"Corsair · длина или дополнение отчёта {i}");
            image.Write(report, 8, length);
        }
        return image.ToArray();
    }

    // Insert JPEG comment segments after SOI to exercise exact boundaries with a real frame.
    private static byte[] CorsairJpegOfLength(byte[] jpeg, int length)
    {
        int extra = length - jpeg.Length;
        var result = new byte[length];
        jpeg.AsSpan(0, 2).CopyTo(result);
        int offset = 2;
        while (extra > 0)
        {
            int size = Math.Min(60000, extra);
            if (extra - size is > 0 and < 4) size -= 4;
            if (size < 4) throw new ArgumentOutOfRangeException(nameof(length));
            result[offset] = 0xff;
            result[offset + 1] = 0xfe;
            result[offset + 2] = (byte)((size - 2) >> 8);
            result[offset + 3] = (byte)(size - 2);
            result.AsSpan(offset + 4, size - 4).Fill(0x73);
            offset += size;
            extra -= size;
        }
        jpeg.AsSpan(2).CopyTo(result.AsSpan(offset));
        return result;
    }

    static partial void CheckCorsair(string dir)
    {
        var hid = WindowsDeviceInterfaces.Hid;
        var com = WindowsDeviceInterfaces.ComPort;
        const string prefix = @"\\?\hid#vid_1b1c&pid_0c39";
        string path = prefix + $"#7&abc&0&0000#{hid:B}";
        string other = path.Replace("abc", "def");
        string collection = path.Replace("0c39#", "0c39&col01#");
        string composite = path.Replace("0c39#", "0c39&mi_00#");
        string cougar = path.Replace("1b1c&pid_0c39", "1d6b&pid_0126");
        string thermal = path.Replace("1b1c&pid_0c39", "0416&pid_5302&mi_00");
        var panel = new JungleEndpoint(PanelKind.Corsair, path);
        var choice = new DisplayChoice(panel.Key, 90, Fill: true);
        Check(PanelAccess.Classify(hid, path.ToUpperInvariant()) == PanelKind.Corsair &&
            PanelAccess.Classify(com, path) == null && panel.Name == "Corsair ELITE LCD" &&
            panel.Details.Contains("480 × 480") && panel.WithChoice(choice).Choice == choice &&
            new JungleEndpoint(PanelKind.Corsair, other, choice).Choice != choice,
            "Corsair · только выбранный HID 1B1C:0C39, отдельный ключ и параметры");
        string[] invalid = [prefix, prefix + "#", path + "x", composite, collection, path.Replace("0c39", "0c390"),
            path.Replace("1b1c", "1b1d"), path.Replace("0c39", "0c3a"), path.Replace("7&abc&0&0000", ""),
            path.Replace("abc", @"..\abc"), path.Replace("abc", "a#b"), path.Replace(hid.ToString("B"), com.ToString("B")),
            cougar, thermal];
        Check(invalid.All(p => Rejects<NotSupportedException>(() => new JungleEndpoint(PanelKind.Corsair, p))),
            "Corsair · чужие, составные и повреждённые пути исключены до открытия");
        Check(new[] { path, path.ToUpperInvariant(), other, composite, collection, prefix }.All(extra =>
            PanelAccess.Candidates(hid, [path, extra, cougar, thermal]).Select(p => p.Kind)
                .SequenceEqual([PanelKind.Cougar, PanelKind.Pm128])),
            "Corsair · дубликат, второй экземпляр или другая коллекция исключают всё семейство");
        var screens = PanelAccess.Candidates(hid, [path, cougar, thermal])
            .Select(p => new JungleEndpoint(p.Kind, p.Path)).ToList();
        var busy = DisplayInventory.Build([..screens], [], false, [], d => d.Kind == PanelKind.Corsair);
        Check(screens.Count == 3 && screens[2].Name == "Thermalright LCD" &&
            busy.Panels.SequenceEqual(screens.Skip(1)) && !busy.HostActive && busy.Notes.Count == 1 &&
            DisplayInventory.Build([..screens], [], false, [], d => d.Kind == PanelKind.Cougar).Panels.SequenceEqual([screens[0], screens[2]]) &&
            DisplayInventory.Build([..screens], [], true, []).HostActive,
            "Corsair · iCUE и Corsair.Service блокируют только свою панель, COUGAR и Thermalright сохранены");

        using var blocked = new CorsairSink { Busy = true };
        using var cancelled = new CorsairSink();
        Check(Rejects<DisplayInUseException>(() => blocked.Open()) && !blocked.CanWrite && blocked.Reports.Count == 0 &&
            Rejects<OperationCanceledException>(() => cancelled.Open(new CancellationToken(true))) &&
            !cancelled.CanWrite && cancelled.Reports.Count == 0, "Corsair · занятость и отмена при подключении без записи");
        var good = new JpegHidDevice.HidInfo(0x1b1c, 0x0c39, 1024, 2);
        JpegHidDevice.HidInfo[] wrong = [good with { Vendor = 0x1b1d }, good with { Product = 0x0c3a },
            good with { OutputLength = 1023 }, good with { OutputLength = 1025 }, good with { ReportId = 1 }];
        Check(wrong.All(info =>
        {
            using var refused = new CorsairSink { Info = info };
            return Rejects<NotSupportedException>(() => refused.Open()) && !refused.CanWrite && refused.Reports.Count == 0;
        }), "Corsair · неверный VID, PID, длина или номер выходного отчёта закрывают HID до записи");

        var profile = UsbPanelCatalog.Corsair.Panel;
        using var encoder = new PanelJpeg();
        using var source = new Bitmap(960, 480);
        using (var graphics = Graphics.FromImage(source))
        {
            graphics.Clear(Color.Red);
            graphics.FillRectangle(Brushes.Blue, 480, 0, 480, 480);
        }
        var jpeg = encoder.Encode(source, profile, 0)!;
        var wrongSize = encoder.Encode(source, 85, profile.MaxJpegBytes)!;
        using var wire = new CorsairSink();
        using (var device = wire.Open())
        {
            Check(profile.IsRound && profile.SendOnChange && profile.WireSize == new Size(480, 480) &&
                AdaptiveCanvas.Supports(profile with { Choice = panel.Choice }) &&
                !device.NeedsKeepAlive && wire.Reports.Count == 0,
                "Corsair · круг 480×480, подключение без отправки команд");
            void Send(byte[] frame) => device.SendAsync(frame, default).GetAwaiter().GetResult();
            Check(Rejects<ArgumentException>(() => Send(wrongSize)) && Rejects<ArgumentException>(() => Send(jpeg[..^1])) &&
                Rejects<ArgumentException>(() => Send(new byte[profile.MaxJpegBytes + 1])) && wire.Reports.Count == 0,
                "Corsair · неверные геометрия, граница JPEG и размер отклонены без записи");
            var media = new JungleController.MediaOutput(device);
            bool Update(byte[]? frame) => media.UpdateAsync(frame, default).GetAwaiter().GetResult();
            bool uploaded = Update(jpeg);
            var restored = ReadCorsairFrame(wire.Reports);
            int reports = wire.Reports.Count;
            wire.Clock.Milliseconds += 1000;
            Check(uploaded && jpeg.SequenceEqual(restored) && !Update(jpeg.ToArray()) && !Update(null) &&
                wire.Reports.Count == reports, "Corsair · побайтовое восстановление JPEG, без повтора и служебных отчётов");
            File.WriteAllBytes(Path.Combine(dir, "Corsair-wire.jpg"), restored);

            int aligned = (jpeg.Length + 4 + 1015) / 1016 * 1016;
            foreach (int length in new[] { aligned, aligned + 1, aligned + 1015, 257 * 1016 })
            {
                wire.Reports.Clear();
                byte[] original = CorsairJpegOfLength(jpeg, length);
                Send(original);
                Check(wire.Reports.Count == (length + 1015) / 1016 && original.SequenceEqual(ReadCorsairFrame(wire.Reports)),
                    $"Corsair · {length} байт JPEG, LE16, финальный флаг и нулевой хвост");
            }
            wire.Reports.Clear();
        }
        Check(!wire.CanWrite && wire.Reports.Count == 0, "Corsair · закрытие без сброса и дополнительных записей");
        var one = new byte[1024];
        var payload = Enumerable.Repeat((byte)0x65, 1016).ToArray();
        CorsairProtocol.WriteReport(one, payload, 0);
        Check(payload.SequenceEqual(ReadCorsairFrame([one])) &&
            Rejects<InvalidDataException>(() => CorsairProtocol.WriteReport(one, payload, 1)) &&
            Rejects<InvalidDataException>(() => CorsairProtocol.WriteReport(new byte[1025], payload, 0)) &&
            Rejects<InvalidDataException>(() => CorsairProtocol.WriteReport(one, [], 0)),
            "Corsair · единственный полный блок завершается сразу, пустой и лишний блоки запрещены");

        using var moved = new CorsairSink();
        string selected = path;
        moved.VerifyPath = () => panel.RequirePresent(PanelAccess.Candidates(hid, [selected]));
        using (var device = moved.Open())
        {
            selected = other;
            Check(Rejects<IOException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                moved.Reports.Count == 0 && !moved.CanWrite, "Corsair · другой путь после открытия не подменяет выбранный");
        }
        using var changed = new CorsairSink();
        using (var device = changed.Open())
        {
            changed.Info = good with { OutputLength = 64 };
            Check(Rejects<NotSupportedException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                changed.Reports.Count == 0 && !changed.CanWrite, "Corsair · повторная проверка дескриптора перед кадром");
        }
        using var interrupted = new CorsairSink();
        using (var device = interrupted.Open())
        {
            interrupted.AfterWrite = () => { interrupted.Busy = true; interrupted.Clock.Milliseconds += 1000; };
            Check(Rejects<DisplayInUseException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                !interrupted.CanWrite && interrupted.Reports.Count == 1 && interrupted.Reports[0][3] == 0,
                "Corsair · появление владельца между блоками останавливает передачу и закрывает HID");
        }
        using var idle = new CorsairSink();
        using (var device = idle.Open())
        {
            idle.Busy = true;
            idle.Clock.Milliseconds += 1000;
            Check(Rejects<DisplayInUseException>(() => _ = device.NeedsKeepAlive) && !idle.CanWrite && idle.Reports.Count == 0,
                "Corsair · при потере доступа в простое HID освобождён без записи");
        }
        using var failed = new CorsairSink { AfterWrite = () => throw new IOException("Отключён HID") };
        using (var device = failed.Open())
        {
            Check(Rejects<IOException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                !failed.CanWrite && Rejects<ObjectDisposedException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                failed.Reports.Count == 1, "Corsair · ошибка записи закрывает сеанс и исключает продолжение кадра");
        }
        using var cancelBetween = new CancellationTokenSource();
        using var partialFrame = new CorsairSink { AfterWrite = cancelBetween.Cancel };
        using (var device = partialFrame.Open())
        {
            Check(Rejects<OperationCanceledException>(() => device.SendAsync(jpeg, cancelBetween.Token).GetAwaiter().GetResult()) &&
                !partialFrame.CanWrite && partialFrame.Reports.Count == 1,
                "Corsair · отмена между отчётами без финального блока");
        }
        using var stop = new CancellationTokenSource();
        using var pending = new CorsairSink { Stall = true };
        using (var device = pending.Open())
        {
            Task send = device.SendAsync(jpeg, stop.Token);
            stop.Cancel();
            Check(Rejects<OperationCanceledException>(() => send.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult()) &&
                !pending.CanWrite && pending.Reports.Count == 1, "Corsair · отмена зависшей записи без отправки следующего блока");
        }
        using var stalled = new CorsairSink { Stall = true };
        using (var device = stalled.Open())
        {
            Task send = device.SendAsync(jpeg, default);
            Check(Rejects<TimeoutException>(() => send.WaitAsync(TimeSpan.FromSeconds(7)).GetAwaiter().GetResult()) &&
                send.IsFaulted && !stalled.CanWrite && stalled.Reports.Count == 1,
                "Corsair · таймаут кадра закрывает поток без повторов");
        }
    }
}
#endif
