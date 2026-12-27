using System.Buffers.Binary;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

// Experimental ELITE LCD image output. No mode changes, feature reports or keep-alive traffic.
internal sealed class CorsairDevice : IDisplayDevice
{
    internal const string Name = "Corsair ELITE LCD";
    private const string Prefix = @"\\?\hid#vid_1b1c&pid_0c39";
    private static readonly string Suffix = $"#{WindowsDeviceInterfaces.Hid:B}";
    internal static readonly DisplayProfile Panel = new(Name, null, new Size(480, 480),
        RotateFlipType.RotateNoneFlipNone, 10, 512 * 1024, 85, IsRound: true) { SendOnChange = true };
    public DisplayProfile Profile => Panel;

    internal readonly record struct HidInfo(int Vendor, int Product, int OutputLength, int ReportId);
    private readonly Stream output;
    private readonly Func<HidInfo> describe;
    private readonly Action requireSelected;
    private readonly TimeProvider clock;
    private long checkedAt;
    private bool disposed;

    private CorsairDevice(Stream output, Func<HidInfo> describe, Action requireSelected, TimeProvider clock)
    {
        this.output = output;
        this.describe = describe;
        this.requireSelected = requireSelected;
        this.clock = clock;
    }

    internal static bool SameFamily(string path) => path.Equals(Prefix, StringComparison.OrdinalIgnoreCase) ||
        WindowsDeviceInterfaces.PathMatches(path, Prefix);

    internal static bool MatchesPath(string path)
    {
        if (path.Length <= Prefix.Length + 1 + Suffix.Length ||
            !path.StartsWith(Prefix + "#", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)) return false;
        var instance = path.AsSpan((Prefix.Length + 1)..^Suffix.Length);
        foreach (char c in instance)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('&' or '_' or '-')) return false;
        return char.IsAsciiLetterOrDigit(instance[0]) && char.IsAsciiLetterOrDigit(instance[^1]);
    }

    internal static CorsairDevice Connect(string path, Action requireSelected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!MatchesPath(path)) throw new NotSupportedException("Неизвестный путь HID Corsair ELITE LCD.");
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DisplayInUseException(error);
        }
        FileStream output;
        try { output = new FileStream(handle, FileAccess.Write, bufferSize: 1, isAsync: true); }
        catch { handle.Dispose(); throw; }
        return Start(output, () => ReadHid(handle), requireSelected, token);
    }

    internal static CorsairDevice Start(Stream output, Func<HidInfo> describe, Action requireSelected,
        CancellationToken token, TimeProvider? clock = null)
    {
        var device = new CorsairDevice(output, describe, requireSelected, clock ?? TimeProvider.System);
        try
        {
            token.ThrowIfCancellationRequested();
            device.CheckAccess(force: true);
            token.ThrowIfCancellationRequested();
            return device;
        }
        catch { device.Dispose(); throw; }
    }

    private void CheckAccess(bool force = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!force && clock.GetElapsedTime(checkedAt) < TimeSpan.FromMilliseconds(500)) return;
        requireSelected();
        if (describe() is not (0x1b1c, 0x0c39, CorsairProtocol.ReportSize, CorsairProtocol.ReportId))
            throw new NotSupportedException("Неизвестный профиль HID Corsair ELITE LCD.");
        checkedAt = clock.GetTimestamp();
    }

    public bool NeedsKeepAlive
    {
        get
        {
            // The controller polls even when the picture is unchanged.
            try { CheckAccess(); }
            catch { Dispose(); throw; }
            return false;
        }
    }

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JpegFrame.Validate(jpeg, Panel);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        var token = limit.Token;
        try
        {
            var report = new byte[CorsairProtocol.ReportSize];
            int count = (jpeg.Length - 1) / CorsairProtocol.PayloadSize + 1;
            for (int sequence = 0; sequence < count; sequence++)
            {
                token.ThrowIfCancellationRequested();
                CheckAccess(force: sequence == 0);
                CorsairProtocol.WriteReport(report, jpeg, sequence);
                token.ThrowIfCancellationRequested();
                await output.WriteAsync(report, token).AsTask().WaitAsync(token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException error) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            Dispose();
            throw new TimeoutException("Истекло время записи кадра Corsair ELITE LCD.", error);
        }
        catch
        {
            // A partial frame cannot be resumed or followed by a reset.
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        output.Dispose();
    }

    private const int HidSuccess = 0x00110000;
    private const int HidOutput = 1;

    private static HidInfo ReadHid(SafeFileHandle handle)
    {
        var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
        if (!HidD_GetAttributes(handle, ref attributes) || !HidD_GetPreparsedData(handle, out nint data))
            throw new NotSupportedException("Недоступно описание HID Corsair ELITE LCD.");
        try
        {
            // The parser initializes a local buffer only. A matching maximum length
            // alone would not prove that the descriptor defines output report 02.
            var probe = new byte[CorsairProtocol.ReportSize];
            if (HidP_GetCaps(data, out HidCaps caps) != HidSuccess || caps.OutputLength != probe.Length ||
                HidP_InitializeReportForID(HidOutput, CorsairProtocol.ReportId, data, probe, probe.Length) != HidSuccess)
                throw new NotSupportedException("Формат выходного отчёта Corsair ELITE LCD не поддерживается.");
            return new(attributes.Vendor, attributes.Product, caps.OutputLength, probe[0]);
        }
        finally { HidD_FreePreparsedData(data); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HidAttributes
    {
        public int Size;
        public ushort Vendor, Product, Version;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(6)] public ushort OutputLength;
    }

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetCaps(nint data, out HidCaps caps);
    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_InitializeReportForID(int type, byte reportId, nint data, [Out] byte[] report, int length);
}

internal static class CorsairProtocol
{
    internal const byte ReportId = 0x02;
    internal const int ReportSize = 1024;
    internal const int PayloadSize = ReportSize - 8;

    internal static void WriteReport(Span<byte> report, ReadOnlySpan<byte> jpeg, int sequence)
    {
        if (report.Length != ReportSize || sequence is < 0 or > ushort.MaxValue ||
            jpeg.IsEmpty || jpeg.Length > (ushort.MaxValue + 1) * PayloadSize || sequence * PayloadSize >= jpeg.Length)
            throw new InvalidDataException("Некорректный блок Corsair ELITE LCD.");

        var remaining = jpeg[(sequence * PayloadSize)..];
        int length = Math.Min(remaining.Length, PayloadSize);
        report[0] = ReportId;
        report[1] = 0x05;
        report[2] = 0x40;
        report[3] = remaining.Length == length ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(report[4..], (ushort)sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(report[6..], (ushort)length);
        remaining[..length].CopyTo(report[8..]);
        report[(8 + length)..].Clear();
    }
}
