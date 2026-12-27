using System.Buffers.Binary;
using System.Drawing;

namespace JungleScreen;

// Full touchscreen only. Command 0C never addresses the keys or dials.
internal static class DeckStripProtocol
{
    internal const int PayloadSize = JpegHidDevice.ReportSize - 16;

    internal static void WriteReport(Span<byte> report, ReadOnlySpan<byte> jpeg, int sequence, Size wire)
    {
        if (report.Length != JpegHidDevice.ReportSize || sequence is < 0 or > ushort.MaxValue ||
            jpeg.Length > (ushort.MaxValue + 1) * PayloadSize || sequence * PayloadSize >= jpeg.Length ||
            wire is not ({ Width: 800, Height: 100 } or { Width: 100, Height: 1200 }))
            throw new InvalidDataException("Некорректный блок Stream Deck.");

        var remaining = jpeg[(sequence * PayloadSize)..];
        int length = Math.Min(remaining.Length, PayloadSize);
        report.Clear();
        report[0] = JpegHidDevice.ReportId;
        report[1] = 0x0C;
        BinaryPrimitives.WriteUInt16LittleEndian(report[6..], (ushort)wire.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(report[8..], (ushort)wire.Height);
        report[10] = remaining.Length == length ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(report[11..], (ushort)sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(report[13..], (ushort)length);
        remaining[..length].CopyTo(report[16..]);
    }
}
