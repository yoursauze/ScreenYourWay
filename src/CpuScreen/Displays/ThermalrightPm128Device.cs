using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CpuScreen.Displays;

internal sealed class ThermalrightPm128Device(Stream stream, ArrayPool<byte>? pool = null) : IDisplayDevice
{
    private const int InputReportLength = 37;
    private const int OutputReportLength = ThermalrightPm128Protocol.ReportSize;
    private const int HidStatusSuccess = 0x00110000;
    private readonly ArrayPool<byte> buffers = pool ?? ArrayPool<byte>.Shared;
    private readonly Lock gate = new();
    private Task reader = Task.CompletedTask;
    private Task? writer;
    private bool closed;

    public DisplayProfile Profile { get; } = new("Thermalright PM128 SUB1", null, new Size(480, 1280),
        RotateFlipType.Rotate270FlipNone, 22, 256 * 1024, 68);

    internal static async Task<ThermalrightPm128Device> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await StartAsync(OpenDevice(path), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<ThermalrightPm128Device> StartAsync(Stream opened, CancellationToken cancellationToken,
        TimeSpan? listenTimeout = null)
    {
        var device = new ThermalrightPm128Device(opened);
        try
        {
            bool verified = await device.ReadIdentityAsync(true, listenTimeout ?? TimeSpan.FromSeconds(3),
                cancellationToken).ConfigureAwait(false);
            if (!verified)
            {
                using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Task<bool> reply = device.ReadIdentityAsync(false, TimeSpan.FromSeconds(4), exchange.Token);
                try
                {
                    var request = ThermalrightPm128Protocol.CreateHandshakeReport();
                    await device.WriteAsync(token => device.WriteReportsAsync(request, token),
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
            cancellationToken.ThrowIfCancellationRequested();
            if (!verified)
                throw new TimeoutException("Thermalright HID не ответил на запрос модели. Проверьте подключение и закройте другие программы управления экраном.");
            return device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        JpegFrame.Validate(jpeg, Profile);
        await WriteAsync(token => WriteFrameAsync(jpeg, token), TimeSpan.FromSeconds(4), cancellationToken)
            .ConfigureAwait(false);
    }

    // The driver can retain a report long after the caller has stopped waiting.
    private async Task WriteFrameAsync(byte[] jpeg, CancellationToken token)
    {
        int length = ThermalrightPm128Protocol.PackedLength(jpeg.Length);
        byte[] reports = buffers.Rent(length);
        try
        {
            ThermalrightPm128Protocol.Pack(jpeg, reports.AsSpan(0, length));
            await WriteReportsAsync(reports.AsMemory(0, length), token).ConfigureAwait(false);
        }
        finally
        {
            buffers.Return(reports);
        }
    }

    public void Dispose()
    {
        Task writing;
        lock (gate)
        {
            if (closed) return;
            closed = true;
            writing = writer ?? Task.CompletedTask;
        }

        // Keep FileShare.None until both sides of the handshake (or the frame) actually finish.
        if (reader.IsCompletedSuccessfully && writing.IsCompletedSuccessfully)
            stream.Dispose();
        else
            _ = CloseAfterIoAsync(writing);
    }

    private async Task CloseAfterIoAsync(Task writing)
    {
        try { await Task.WhenAll(reader, writing).ConfigureAwait(false); }
        catch (Exception) { } // The caller already received the failure, cancellation or timeout.
        try { stream.Dispose(); }
        catch (Exception error) { System.Diagnostics.Trace.TraceError(error.GetType().Name); }
    }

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
            throw new IOException("Интерфейс Thermalright HID занят или недоступен. Закройте другие программы управления экраном и проверьте USB-подключение.", error);
        }

        try
        {
            if (!HidD_GetPreparsedData(handle, out nint data))
                throw new IOException("Не удалось прочитать описание HID экрана Thermalright.");

            try
            {
                if (HidP_GetCaps(data, out HidCaps caps) != HidStatusSuccess ||
                    caps.InputReportByteLength != InputReportLength ||
                    caps.OutputReportByteLength != OutputReportLength)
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

    private async Task<bool> ReadIdentityAsync(bool unsolicited, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var reading = ReadReportsAsync(unsolicited, deadline.Token);
        reader = reading;
        try
        {
            return await reading.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Cancelled overlapped reads may settle a little later. Never start a second reader in parallel.
            if (!reading.IsCompleted)
                await Task.WhenAny(reading, Task.Delay(150, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!reading.IsCompleted)
                throw new TimeoutException("Thermalright HID не завершил чтение после отмены.");
            if (reading.IsFaulted)
                return await reading.ConfigureAwait(false);
            return false;
        }
    }

    private async Task<bool> ReadReportsAsync(bool unsolicited, CancellationToken token)
    {
        var report = new byte[InputReportLength];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int length = await stream.ReadAsync(report.AsMemory(), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (length == 0)
                throw new IOException("Чтение HID экрана Thermalright прервано.");
            if (ThermalrightPm128Protocol.IsIdentity(report.AsSpan(0, length), unsolicited))
                return true;
        }
    }

    private async Task WriteAsync(Func<CancellationToken, Task> write, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        Task writing;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (writer is not null)
                throw new InvalidOperationException("Предыдущая запись Thermalright HID ещё не завершена.");
            writer = writing = write(deadline.Token);
        }
        try
        {
            await writing.WaitAsync(deadline.Token).ConfigureAwait(false);
            lock (gate) writer = null;
        }
        catch (OperationCanceledException error) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            Dispose();
            throw new TimeoutException("Истекло время записи кадра Thermalright HID.", error);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private async Task WriteReportsAsync(ReadOnlyMemory<byte> reports, CancellationToken token)
    {
        for (int offset = 0; offset < reports.Length; offset += OutputReportLength)
        {
            token.ThrowIfCancellationRequested();
            await stream.WriteAsync(reports.Slice(offset, OutputReportLength), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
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
