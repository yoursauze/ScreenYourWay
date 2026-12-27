using System.Buffers.Binary;

namespace CpuScreen.Displays;

internal static class ThermalrightPm128Protocol
{
    private const int InputReportSize = 37;
    internal const int ReportSize = 513;
    private const int ChunkSize = ReportSize - 1;
    private const int HeaderSize = 20;
    private static ReadOnlySpan<byte> Magic => [0xDA, 0xDB, 0xDC, 0xDD];

    internal static byte[] CreateHandshakeReport()
    {
        var report = new byte[ReportSize];
        Magic.CopyTo(report.AsSpan(1));
        report[13] = 1;
        return report;
    }

    internal static bool IsIdentity(ReadOnlySpan<byte> report, bool unsolicited)
    {
        if (report.Length != InputReportSize || report[0] != 0 || !report.Slice(1, 4).SequenceEqual(Magic) ||
            report[13] != 1 || (report[17] != 0x10 && (unsolicited || report[17] != 0)))
            return false;

        byte variant = report[5];
        byte model = report[6];
        if (model != 128 || variant != 1)
            throw new NotSupportedException($"Определён Thermalright PM {model}, SUB {variant}. В этом модуле поддерживается PM128 SUB1.");
        return true;
    }

    internal static int PackedLength(int jpegLength) =>
        (HeaderSize + jpegLength + ChunkSize - 1) / ChunkSize * ReportSize;

    internal static void Pack(ReadOnlySpan<byte> jpeg, Span<byte> reports)
    {
        reports.Clear(); // The first byte and unused tail of each HID report are zero.
        Span<byte> header = reports.Slice(1, HeaderSize);
        Magic.CopyTo(header);
        header[4] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], 1280);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], 480);
        header[12] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], jpeg.Length);

        int firstLength = Math.Min(ChunkSize - HeaderSize, jpeg.Length);
        jpeg[..firstLength].CopyTo(reports[(1 + HeaderSize)..]);
        int payloadOffset = firstLength;
        for (int reportOffset = ReportSize; payloadOffset < jpeg.Length; reportOffset += ReportSize)
        {
            int length = Math.Min(ChunkSize, jpeg.Length - payloadOffset);
            jpeg.Slice(payloadOffset, length).CopyTo(reports[(reportOffset + 1)..]);
            payloadOffset += length;
        }
    }
}
