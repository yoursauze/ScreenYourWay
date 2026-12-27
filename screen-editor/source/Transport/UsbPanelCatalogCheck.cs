#if STUDIO_CHECK
using System.Drawing;
using System.Buffers.Binary;

namespace JungleScreen;

internal static partial class StudioCheck
{
    private static void CheckUsbCatalog()
    {
        Guid hid = WindowsDeviceInterfaces.Hid;
        var drivers = UsbPanelCatalog.Drivers;
        Check(drivers.Select(d => d.Kind).Order().SequenceEqual(Enum.GetValues<PanelKind>()
            .Where(k => k != PanelKind.Numeric)), "USB · один драйвер для каждой графической модели");
        List<string> notes = [];
        Check(!PanelAccess.Candidates(hid, [@"\\?\hid#vid_2000&pid_3000#x"], notes).Any() &&
            notes.Single().Contains("FX240"), "USB · возможный FX240 только в диагностике");
        notes.Clear();
        string[] candidates = [@"\\?\hid#vid_1e71&pid_3008&mi_01#private", @"\\?\hid#vid_1E71&pid_3008#x",
            @"\\?\hid#vid_0b05&pid_1988#x", @"\\?\hid#vid_0b05&pid_1ada0#x"];
        Check(!PanelAccess.Candidates(hid, candidates, notes).Any() && notes.Count == 2 &&
            notes.Any(n => n.Contains("Kraken")) && notes.Any(n => n.Contains("Ryujin")) &&
            !notes.Any(n => n.Contains("private")), "USB · NZXT и ASUS только в диагностике, без дублей и путей");

        foreach (var (kind, model, pid, size) in new[] {
            (PanelKind.DeckPlus, UsbPanelCatalog.DeckPlus, 0x0084, new Size(800, 100)),
            (PanelKind.DeckPlusXL, UsbPanelCatalog.DeckPlusXL, 0x00c6, new Size(100, 1200)) })
        {
            string prefix = $@"\\?\hid#vid_0fd9&pid_{pid:x4}";
            string path = prefix + $"#7&test&0&00#{hid:B}";
            string composite = path.Replace(prefix, prefix + "&mi_00");
            var endpoint = new JungleEndpoint(kind, path);
            Check(PanelAccess.Candidates(hid, [path]).Single().Kind == kind &&
                !PanelAccess.Candidates(hid, [path, composite]).Any() &&
                !PanelAccess.Candidates(hid, [path, path.ToUpperInvariant()]).Any() &&
                !PanelAccess.Candidates(WindowsDeviceInterfaces.ComPort, [path]).Any() &&
                !PanelAccess.Candidates(hid, [composite, path.Replace("0fd9", "abcd")]).Any() &&
                DisplayInventory.Build([endpoint], [], false, [], d => d.Kind == kind).Panels.Count == 0,
                kind + " · адрес, дубликаты, другая коллекция и занятый выход");

            using var invalid = new CorsairSink();
            Check(Rejects<NotSupportedException>(() => JpegHidDevice.Start(model, invalid,
                () => invalid.Info, () => { }, default)) && !invalid.CanWrite && invalid.Reports.Count == 0,
                kind + " · чужой дескриптор не получает команд");

            using var sink = new CorsairSink { Info = new(0x0fd9, pid, 1024, 2) };
            using var device = JpegHidDevice.Start(model, sink, () => sink.Info, () => { }, default);
            using var codec = new PanelJpeg();
            using var image = new Bitmap(model.Panel.NativeSize.Width, 100);
            using (var g = Graphics.FromImage(image))
            {
                g.Clear(Color.Blue);
                g.FillRectangle(Brushes.Red, 0, 0, 100, 100);
            }
            byte[] jpeg = codec.Encode(image, model.Panel, 0)!;
            device.SendAsync(jpeg, default).GetAwaiter().GetResult();
            using var restored = new MemoryStream();
            bool valid = sink.Reports.Count == (jpeg.Length + 1007) / 1008;
            for (int i = 0; i < sink.Reports.Count; i++)
            {
                var report = sink.Reports[i];
                int Word(int pos) => BinaryPrimitives.ReadUInt16LittleEndian(report.AsSpan(pos));
                int length = Word(13);
                valid &= report.Length == 1024 && report[0] == 2 && report[1] == 12 && Word(2) == 0 &&
                    Word(4) == 0 && Word(6) == size.Width && Word(8) == size.Height && Word(11) == i &&
                    report[10] == (i == sink.Reports.Count - 1 ? 1 : 0) && report[15] == 0 &&
                    length == Math.Min(1008, jpeg.Length - 1008 * i) && report.Skip(16 + length).All(b => b == 0);
                restored.Write(report, 16, length);
            }
            restored.Position = 0;
            using var frame = new Bitmap(restored);
            Check(valid && jpeg.SequenceEqual(restored.ToArray()) && frame.Size == size &&
                frame.GetPixel(40, size.Height - 40).R > 220 && model.Panel.RecommendedFps == 30,
                kind + " · полный JPEG, геометрия, поворот, команда полосы и заполнение");
            sink.Info = sink.Info with { ReportId = 3 };
            int sent = sink.Reports.Count;
            Check(Rejects<NotSupportedException>(() => device.SendAsync(jpeg, default).GetAwaiter().GetResult()) &&
                sink.Reports.Count == sent && !sink.CanWrite, kind + " · остановка при смене отчёта");
        }

        var budget = new UsbFrameBudget(InterstellarV4Device.Panel);
        var raw = new UsbFrameBudget(InterstellarV4Device.Panel with { FixedPayload = true });
        TimeSpan now = TimeSpan.Zero;
        void Record(int ms, bool uploaded = true)
        {
            var start = now;
            now += TimeSpan.FromMilliseconds(ms);
            foreach (var b in new[] { budget, raw }) b.Record(now, start, TimeSpan.FromSeconds(1d / 30), uploaded);
        }
        for (int i = 0; i < 40; i++) Record(50, i % 2 == 0);
        Check(budget.Rate.Contains(10d.ToString("F1")) && budget.Encoding.JpegQuality < 82 &&
            raw.Encoding.JpegQuality == 82, "USB · пропуски не засчитаны, адаптация только для JPEG");
        for (int i = 0; i < 1200; i++) Record(10);
        Check(budget.Encoding.JpegQuality == 82, "USB · восстановление качества после ускорения");
    }
}
#endif
