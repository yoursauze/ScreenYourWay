using System.Buffers;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace JungleScreen;

internal static class ThermalrightPm128Protocol
{
    internal const int InputReportSize = 37;
    internal const int ReportSize = 513;
    private const int ChunkSize = ReportSize - 1;
    private const int HeaderSize = 20;
    private static ReadOnlySpan<byte> Magic => [0xDA, 0xDB, 0xDC, 0xDD];

    // PanelJpeg applies Display.Rotation before the device sees the frame. The HID
    // header may differ from both the mounted size and the resulting JPEG size.
    internal sealed record Panel(byte Model, byte Variant, DisplayProfile Display,
        Size Header, bool Jpeg, bool KeepAlive)
    {
        internal int PayloadLength(int jpegLength) => Jpeg ? jpegLength
            : checked(Display.WireSize.Width * Display.WireSize.Height * 2);
    }

    internal static readonly Panel Pm128 = Resolve(128, 1);

    internal static byte[] CreateHandshakeReport()
    {
        var report = new byte[ReportSize];
        Magic.CopyTo(report.AsSpan(1));
        report[13] = 1;
        return report;
    }

    internal static Panel? ParseIdentity(ReadOnlySpan<byte> report, bool unsolicited)
    {
        if (report.Length != InputReportSize || report[0] != 0 || !report.Slice(1, 4).SequenceEqual(Magic))
            return null;

        byte variant = report[5];
        byte model = report[6];
        // A markerless PM58 SUB0 can only be a legacy announcement, even
        // after a query. Never fall back to the full raster on malformed input.
        if (model == 58 && variant == 0 && report[17] == 0)
            return report[7] == 0 && report[8] == 0 && report[13] is 0 or 1
                ? Resolve(model, variant, legacy: true) : null;

        if (report[13] != 1 || (report[17] != 0x10 && (unsolicited || report[17] != 0)))
            return null;
        return Resolve(model, variant);
    }

    private static Panel Resolve(byte model, byte variant, bool legacy = false)
    {
        Panel Create(int width, int height, RotateFlipType rotation = RotateFlipType.RotateNoneFlipNone,
            bool jpeg = true, bool keepAlive = false, Size? header = null)
        {
            var size = new Size(width, height);
            // Editor limits only: keep PM128's budget and start other models at 4 fps.
            // No Thermalright identity here proves circular glass.
            var display = new DisplayProfile($"Thermalright PM{model} SUB{variant}", null, size, rotation,
                model == 128 ? 22 : 4, 256 * 1024, model == 128 ? 68 : 90);
            return new(model, variant, display, jpeg ? header ?? size : new Size(240, 320), jpeg, keepAlive);
        }

        // Exact SUB values identified by PanelProtocol/PanelDevice and the PM128
        // SUB0/1 packing fixtures. A model wildcard or an open range is not a
        // revision list. In particular 5 is the named boundary for PM13/17/18.
        return (model, variant) switch
        {
            (54, 4) => Create(360, 360, jpeg: false),
            (58, 0) when legacy => Create(240, 320, jpeg: false, keepAlive: true),
            (58, 0) => Create(320, 240, RotateFlipType.Rotate90FlipNone, jpeg: false),
            (13 or 17 or 18, 5) => Create(960, 320, RotateFlipType.Rotate180FlipNone),
            (10 or 16, 5 or 7) => Create(960, 540, RotateFlipType.Rotate180FlipNone),
            (63 or 64 or 114, 3) => Create(1600, 720),
            (68 or 128, 2) => Create(480, 1280, keepAlive: model == 128, header: new(1280, 480)),
            (128, 0 or 1) => Create(480, 1280, RotateFlipType.Rotate270FlipNone,
                keepAlive: true, header: new(1280, 480)),
            (65 or 66 or 192, 2 or 3 or 4) => Create(1920, 462),
            (69, 2 or 3 or 4) => Create(1920, 440),
            (1, 49) => Create(1920, 462, RotateFlipType.Rotate180FlipNone),
            _ => throw new NotSupportedException($"Не подтверждён профиль Thermalright PM {model}, SUB {variant}.")
        };
    }

    // Legacy callers only get a boolean and would send PM128 SUB1 packets on success.
    internal static bool IsIdentity(ReadOnlySpan<byte> report, bool unsolicited) =>
        IsPm128(ParseIdentity(report, unsolicited));

    internal static bool IsPm128(Panel? panel) => panel switch
    {
        null => false,
        { Model: 128, Variant: 1 } => true,
        _ => throw new NotSupportedException($"Ожидался Thermalright PM128 SUB1, получен {panel.Display.Name}.")
    };

    internal static int PackedLength(int jpegLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(jpegLength);
        return checked((HeaderSize + jpegLength + ChunkSize - 1) / ChunkSize * ReportSize);
    }

    internal static void Pack(ReadOnlySpan<byte> jpeg, Span<byte> reports) => PackPayload(jpeg, reports, Pm128);

    private static void PackPayload(ReadOnlySpan<byte> payload, Span<byte> reports, Panel panel)
    {
        if (reports.Length < PackedLength(payload.Length))
            throw new ArgumentException("Недостаточно места для отчётов Thermalright.", nameof(reports));
        reports.Clear(); // The first byte and unused tail of each HID report are zero.
        Span<byte> header = reports.Slice(1, HeaderSize);
        Magic.CopyTo(header);
        header[4] = 2;
        header[6] = panel.Jpeg ? (byte)0 : (byte)1;
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)panel.Header.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], (ushort)panel.Header.Height);
        header[12] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], payload.Length);

        int firstLength = Math.Min(ChunkSize - HeaderSize, payload.Length);
        payload[..firstLength].CopyTo(reports[(1 + HeaderSize)..]);
        int payloadOffset = firstLength;
        for (int reportOffset = ReportSize; payloadOffset < payload.Length; reportOffset += ReportSize)
        {
            int length = Math.Min(ChunkSize, payload.Length - payloadOffset);
            payload.Slice(payloadOffset, length).CopyTo(reports[(reportOffset + 1)..]);
            payloadOffset += length;
        }
    }

    // Byte order is known independently of which revisions can be opened.
    internal static bool BigEndian(byte model) => model is 32 or 49 or 100 or 101 or 102;

    // SendAsync validates the JPEG size and byte limit before any allocation or decode.
    internal static void PackValidatedJpeg(byte[] jpeg, Span<byte> reports, Panel panel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (panel.Jpeg)
        {
            PackPayload(jpeg, reports, panel);
            return;
        }

        using var source = new MemoryStream(jpeg, writable: false);
        using var bitmap = new Bitmap(source);
        if (bitmap.Size != panel.Display.WireSize || bitmap.RawFormat.Guid != ImageFormat.Jpeg.Guid)
            throw new ArgumentException("Декодированный JPEG не соответствует профилю Thermalright.", nameof(jpeg));

        int length = panel.PayloadLength(jpeg.Length);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            Span<byte> pixels = buffer.AsSpan(0, length);
            ToRgb565(bitmap, pixels, BigEndian(panel.Model), token);
            PackPayload(pixels, reports, panel);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static void ToRgb565(Bitmap bitmap, Span<byte> pixels, bool bigEndian, CancellationToken token)
    {
        var row = new byte[bitmap.Width * 3];
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly,
            PixelFormat.Format24bppRgb);
        try
        {
            for (int y = 0; y < data.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < row.Length; x += 3)
                {
                    ushort value = (ushort)((row[x + 2] & 0xF8) << 8 | (row[x + 1] & 0xFC) << 3 | row[x] >> 3);
                    if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(pixels, value);
                    else BinaryPrimitives.WriteUInt16LittleEndian(pixels, value);
                    pixels = pixels[2..];
                }
            }
        }
        finally { bitmap.UnlockBits(data); }
    }
}
