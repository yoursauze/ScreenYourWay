using System.Buffers;

namespace CpuScreen.Displays;

internal sealed class JungleLeopardDevice : IDisplayDevice
{
    private static readonly byte[] IdentityRequest = JungleLeopardProtocol.CreateCommand(JungleLeopardProtocol.IdentityCommand);
    private static readonly byte[] KeepAlive = JungleLeopardProtocol.CreateCommand(JungleLeopardProtocol.LiveCommand);
    private readonly FileStream stream;
    private long nextKeepAlive;

    private JungleLeopardDevice(FileStream stream, Size size, string firmware)
    {
        this.stream = stream;
        Profile = new("Jungle Leopard Pro Flow 360", firmware, size,
            RotateFlipType.RotateNoneFlipNone, 30, 60_000, 78);
    }

    public DisplayProfile Profile { get; }

    internal static async Task<JungleLeopardDevice> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileStream stream = SerialDisplayPort.Open(path, "Jungle Leopard");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await Task.Delay(500, deadline.Token).ConfigureAwait(false);
                await stream.WriteAsync(new byte[] { 0xFF, 0xD9, 0xFF, 0xD9 }, deadline.Token).ConfigureAwait(false);
                await stream.WriteAsync(new byte[4], deadline.Token).ConfigureAwait(false);
                await Task.Delay(200, deadline.Token).ConfigureAwait(false);
                await stream.WriteAsync(IdentityRequest, deadline.Token).ConfigureAwait(false);
                var (_, firmware, size) = await JungleLeopardProtocol.ReadIdentityAsync(stream, deadline.Token)
                    .ConfigureAwait(false);
                return new JungleLeopardDevice(stream, size, firmware);
            }
            catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Экран Jungle Leopard не ответил на запрос профиля.", error);
            }
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        JpegFrame.Validate(jpeg, Profile);
        int length = jpeg.Length + 6;
        byte[] packet = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            JungleLeopardProtocol.Pack(jpeg, packet.AsSpan(0, length));
            await WriteAsync(packet.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    private async Task WriteAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            long now = Environment.TickCount64;
            if (now >= nextKeepAlive)
            {
                await stream.WriteAsync(KeepAlive, deadline.Token).ConfigureAwait(false);
                if (nextKeepAlive == 0 || now - nextKeepAlive >= 500)
                    await Task.Delay(100, deadline.Token).ConfigureAwait(false);
                nextKeepAlive = Environment.TickCount64 + 1000;
            }

            await stream.WriteAsync(frame, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Истекло время отправки кадра экрану Jungle Leopard.", error);
        }
    }

    public void Dispose() => stream.Dispose();
}
