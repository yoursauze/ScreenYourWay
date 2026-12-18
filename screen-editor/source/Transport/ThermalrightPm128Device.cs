using System.Drawing;
using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

internal sealed class ThermalrightPm128Device(Stream stream) : IDisplayDevice
{
    private const int InputReportLength = 37;
    private const int OutputReportLength = ThermalrightPm128Protocol.ReportSize;
    private const int HidStatusSuccess = 0x00110000;

    public DisplayProfile Profile { get; } = new("Thermalright PM128 SUB1", null, new Size(480, 1280),
        RotateFlipType.Rotate270FlipNone, 22, 256 * 1024, 68);

    internal static async Task<ThermalrightPm128Device> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream opened = OpenDevice(path);
        try
        {
            bool verified = await ReadIdentityAsync(opened, true, TimeSpan.FromSeconds(3), cancellationToken)
                .ConfigureAwait(false);
            if (!verified)
            {
                using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task<bool> reply = ReadIdentityAsync(opened, false, TimeSpan.FromSeconds(4), exchange.Token);
                try
                {
                    await WriteReportsAsync(opened, ThermalrightPm128Protocol.CreateHandshakeReport(),
                        TimeSpan.FromSeconds(2), exchange.Token).ConfigureAwait(false);
                }
                catch
                {
                    await exchange.CancelAsync().ConfigureAwait(false);
                    try { await reply.ConfigureAwait(false); }
                    catch (Exception) { } // Preserve the request's failure.
                    throw;
                }
                verified = await reply.ConfigureAwait(false);
            }
            if (!verified)
                throw new TimeoutException("Thermalright HID не ответил на запрос модели. Проверьте подключение и закройте другие программы управления экраном.");
            return new ThermalrightPm128Device(opened);
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    // PM128 drops a static frame if the host stops refreshing it. A JPEG from
    // PanelJpeg belongs to this session and is never mutated after encoding.
    private byte[]? lastJpeg;
    private long refreshAt;
    public bool RepeatsLastFrame => true;
    public bool NeedsKeepAlive => lastJpeg != null && Environment.TickCount64 >= refreshAt;
    public Task KeepAliveAsync(CancellationToken token) =>
        lastJpeg is { } jpeg ? SendAsync(jpeg, token) : Task.CompletedTask;

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        JpegFrame.Validate(jpeg, Profile);
        int length = ThermalrightPm128Protocol.PackedLength(jpeg.Length);
        byte[] reports = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            ThermalrightPm128Protocol.Pack(jpeg, reports.AsSpan(0, length));
            await WriteReportsAsync(stream, reports.AsMemory(0, length), TimeSpan.FromSeconds(4), cancellationToken)
                .ConfigureAwait(false);
            lastJpeg = jpeg;
            refreshAt = Environment.TickCount64 + 1000;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(reports);
        }
    }

    public void Dispose() => stream.Dispose();

    internal static bool SupportsReports(int input, int output) =>
        input == InputReportLength && output == OutputReportLength;

    private static FileStream OpenDevice(string path)
    {
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite,
                FileShare.None, FileOptions.Asynchronous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DisplayInUseException(error);
        }

        try
        {
            if (!HidD_GetPreparsedData(handle, out nint data))
                throw new IOException("Не удалось прочитать описание HID экрана Thermalright.");

            try
            {
                if (HidP_GetCaps(data, out HidCaps caps) != HidStatusSuccess ||
                    !SupportsReports(caps.InputReportByteLength, caps.OutputReportByteLength))
                    throw new NotSupportedException("Формат отчётов этого устройства Thermalright HID не поддерживается.");
            }
            finally
            {
                HidD_FreePreparsedData(data);
            }

            return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 1, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static async Task<bool> ReadIdentityAsync(Stream input, bool unsolicited, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var report = new byte[InputReportLength];
        try
        {
            while (true)
            {
                int length = await input.ReadAsync(report.AsMemory(), deadline.Token).ConfigureAwait(false);
                if (length == 0)
                    throw new IOException("Чтение HID экрана Thermalright прервано.");
                if (ThermalrightPm128Protocol.IsIdentity(report.AsSpan(0, length), unsolicited))
                    return true;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task WriteReportsAsync(Stream output, ReadOnlyMemory<byte> reports, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            for (int offset = 0; offset < reports.Length; offset += OutputReportLength)
                await output.WriteAsync(reports.Slice(offset, OutputReportLength), deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Истекло время записи кадра Thermalright HID.", error);
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(4)] public ushort InputReportByteLength;
        [FieldOffset(6)] public ushort OutputReportByteLength;
    }

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);

    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetCaps(nint data, out HidCaps caps);

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
}
