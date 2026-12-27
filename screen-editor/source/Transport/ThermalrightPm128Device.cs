using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Protocol = JungleScreen.ThermalrightPm128Protocol;

namespace JungleScreen;

internal sealed class ThermalrightPm128Device : IDisplayDevice
{
    private const string Prefix = @"\\?\hid#vid_0416&pid_5302&mi_00#";
    private static readonly string Suffix = $"#{WindowsDeviceInterfaces.Hid:B}";
    private const int InputReportLength = Protocol.InputReportSize;
    private const int OutputReportLength = Protocol.ReportSize;
    private const int HidStatusSuccess = 0x00110000;
    private readonly HidSession io;
    private readonly Protocol.Panel panel;
    private readonly TimeProvider clock;

    internal ThermalrightPm128Device(Stream stream) : this(new HidSession(stream), Protocol.Pm128, TimeProvider.System) { }

    private ThermalrightPm128Device(HidSession io, Protocol.Panel panel, TimeProvider clock)
    {
        this.io = io;
        this.panel = panel;
        this.clock = clock;
    }

    public DisplayProfile Profile => panel.Display;

    internal static bool MatchesPath(string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ||
            path.Length <= Prefix.Length + Suffix.Length) return false;
        var instance = path.AsSpan(Prefix.Length..^Suffix.Length);
        if (!char.IsAsciiLetterOrDigit(instance[0]) || !char.IsAsciiLetterOrDigit(instance[^1])) return false;
        foreach (char c in instance)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('&' or '_' or '-')) return false;
        return true;
    }

    internal static async Task<ThermalrightPm128Device> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesPath(path)) throw new NotSupportedException("Неизвестный путь HID Thermalright.");
        FileStream opened = OpenDevice(path, out HidInfo info);
        return await StartAsync(opened, info, cancellationToken).ConfigureAwait(false);
    }

    internal readonly record struct HidInfo(int Vendor, int Product, int Input, int Output);

    internal static async Task<ThermalrightPm128Device> StartAsync(Stream opened, HidInfo info,
        CancellationToken cancellationToken, TimeProvider? clock = null, TimeSpan? listenTimeout = null)
    {
        var io = new HidSession(opened);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (info.Vendor != 0x0416 || info.Product != 0x5302 || !SupportsReports(info.Input, info.Output))
                throw new NotSupportedException("Профиль HID Thermalright не соответствует 0416:5302, 37/513.");

            var verified = await io.ReadProfileAsync(true, listenTimeout ?? TimeSpan.FromSeconds(3),
                cancellationToken).ConfigureAwait(false);
            if (verified == null)
            {
                using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var reply = io.ReadProfileAsync(false, TimeSpan.FromSeconds(4), exchange.Token);
                try
                {
                    await io.WriteAsync(token => WriteReportsAsync(opened, Protocol.CreateHandshakeReport(), token),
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
            if (verified == null)
                throw new TimeoutException("Thermalright HID не ответил на запрос модели. Проверьте подключение и закройте другие программы управления экраном.");
            return new ThermalrightPm128Device(io, verified, clock ?? TimeProvider.System);
        }
        catch
        {
            io.Dispose();
            throw;
        }
    }

    // PanelJpeg returns a private, immutable frame for this session. Remember only
    // completed sends, and only for PM128 and the legacy PM58 announcement.
    private byte[]? lastJpeg;
    private long sentAt;
    public bool RepeatsLastFrame => panel.KeepAlive;
    public bool NeedsKeepAlive => lastJpeg != null && clock.GetElapsedTime(sentAt) >= TimeSpan.FromSeconds(1);
    public Task KeepAliveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return lastJpeg is { } jpeg ? SendAsync(jpeg, token) : Task.CompletedTask;
    }

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(io.Closed, this);
        JpegFrame.Validate(jpeg, Profile);
        try
        {
            await io.WriteAsync(token => WriteFrameAsync(jpeg, token),
                TimeSpan.FromSeconds(panel.KeepAlive ? 4 : 10), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // A partial frame cannot be followed by a retry or a keep-alive.
            Dispose();
            throw;
        }
        if (panel.KeepAlive)
        {
            lastJpeg = jpeg;
            sentAt = clock.GetTimestamp();
        }
    }

    // The actual write owns the rental, even if SendAsync stops waiting for it.
    private async Task WriteFrameAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        int length = Protocol.PackedLength(panel.PayloadLength(jpeg.Length));
        byte[] reports = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            Protocol.PackValidatedJpeg(jpeg, reports.AsSpan(0, length), panel, cancellationToken);
            await WriteReportsAsync(io.Stream, reports.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(reports);
        }
    }

    public void Dispose()
    {
        lastJpeg = null;
        io.Dispose();
    }

    internal static bool SupportsReports(int input, int output) =>
        input == InputReportLength && output == OutputReportLength;

    private static FileStream OpenDevice(string path, out HidInfo info)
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
            var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
            if (!HidD_GetAttributes(handle, ref attributes) || !HidD_GetPreparsedData(handle, out nint data))
                throw new IOException("Не удалось прочитать описание HID экрана Thermalright.");

            try
            {
                if (HidP_GetCaps(data, out HidCaps caps) != HidStatusSuccess)
                    throw new NotSupportedException("Формат отчётов этого устройства Thermalright HID не поддерживается.");
                info = new(attributes.Vendor, attributes.Product, caps.InputReportByteLength, caps.OutputReportByteLength);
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

    // There is at most one reader and one writer (both during the handshake).
    // Keep exclusive ownership until the driver releases both buffers. A late
    // completion has no path back to the controller or a replacement session.
    private sealed class HidSession(Stream stream, bool leaveOpen = false) : IDisposable
    {
        internal Stream Stream => stream;
        private Task reader = Task.CompletedTask;
        private Task writer = Task.CompletedTask;
        private int closed;
        internal bool Closed => Volatile.Read(ref closed) != 0;

        internal async Task<Protocol.Panel?> ReadProfileAsync(bool unsolicited, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            var reading = ReadReportsAsync(stream, unsolicited, deadline.Token);
            reader = reading;
            try
            {
                return await reading.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                // A normal overlapped read can settle just after cancellation.
                // Only a settled read permits the active query on this HID.
                if (!reading.IsCompleted)
                    await Task.WhenAny(reading, Task.Delay(150)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!reading.IsCompleted)
                    throw new TimeoutException("Thermalright HID не завершил чтение после отмены.");
                if (reading.IsFaulted) return await reading.ConfigureAwait(false);
                return null;
            }
        }

        internal async Task WriteAsync(Func<CancellationToken, Task> write, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            writer = write(deadline.Token);
            try
            {
                await writer.WaitAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Истекло время записи кадра Thermalright HID.", error);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref closed, 1) != 0) return;
            if (reader.IsCompletedSuccessfully && writer.IsCompletedSuccessfully)
            {
                if (!leaveOpen) stream.Dispose();
            }
            else _ = CloseAfterIoAsync();
        }

        private async Task CloseAfterIoAsync()
        {
            try { await Task.WhenAll(reader, writer).ConfigureAwait(false); }
            catch (Exception) { } // The caller already received cancellation or a timeout.
            if (leaveOpen) return;
            try { stream.Dispose(); }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        }
    }

    internal static async Task<bool> ReadIdentityAsync(Stream input, bool unsolicited, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var probe = new HidSession(input, leaveOpen: true);
        return Protocol.IsPm128(await probe.ReadProfileAsync(unsolicited, timeout, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<Protocol.Panel?> ReadReportsAsync(Stream input, bool unsolicited,
        CancellationToken cancellationToken)
    {
        var report = new byte[InputReportLength];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int length = await input.ReadAsync(report.AsMemory(), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (length == 0)
                throw new IOException("Чтение HID экрана Thermalright прервано.");
            if (Protocol.ParseIdentity(report.AsSpan(0, length), unsolicited) is { } panel)
                return panel;
        }
    }

    private static async Task WriteReportsAsync(Stream output, ReadOnlyMemory<byte> reports, CancellationToken token)
    {
        for (int offset = 0; offset < reports.Length; offset += OutputReportLength)
        {
            token.ThrowIfCancellationRequested();
            await output.WriteAsync(reports.Slice(offset, OutputReportLength), token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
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
        [FieldOffset(4)] public ushort InputReportByteLength;
        [FieldOffset(6)] public ushort OutputReportByteLength;
    }

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref HidAttributes attributes);

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);

    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetCaps(nint data, out HidCaps caps);

    [DllImport("hid.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
}
