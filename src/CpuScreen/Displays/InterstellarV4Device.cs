using System.Buffers;
using System.Text.Json;

namespace CpuScreen.Displays;

internal sealed class InterstellarV4Device(Stream stream) : IDisplayDevice
{
    private static readonly byte[] IdentityRequest = JungleLeopardProtocol.CreateCommand(JungleLeopardProtocol.IdentityCommand);
    private static readonly byte[] LiveRequest = JungleLeopardProtocol.CreateCommand(JungleLeopardProtocol.LiveCommand);
    private bool live;

    public DisplayProfile Profile { get; } = new("Interstellar V4 LCD", "3.2", new Size(360, 360),
        RotateFlipType.RotateNoneFlipNone, 4, 80_000, 82, IsRound: true);

    internal static async Task<InterstellarV4Device> ConnectAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        FileStream opened = SerialDisplayPort.Open(path, "Interstellar V4");
        try
        {
            await IdentifyAsync(opened, cancellationToken).ConfigureAwait(false);
            return new InterstellarV4Device(opened);
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    private static async Task IdentifyAsync(Stream input, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            await Task.Delay(500, deadline.Token).ConfigureAwait(false);
            await input.WriteAsync(IdentityRequest, deadline.Token).ConfigureAwait(false);
            ReadOnlyMemory<byte> payload = await JungleLeopardProtocol.ReadIdentityPayloadAsync(input, deadline.Token)
                .ConfigureAwait(false);
            ValidateIdentity(payload);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Interstellar V4 не ответил на запрос профиля.", error);
        }
    }

    internal static void ValidateIdentity(ReadOnlyMemory<byte> payload)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
                HasValue(data, "model", "TXW818-ST7716-1.5inch-hor") &&
                HasValue(data, "region", "fanCoolDevice_v4") && HasValue(data, "version", "3.2") &&
                HasValue(data, "shape", "0AA1") && HasNumber(data, "width", 360) &&
                HasNumber(data, "height", 360) && HasNumber(data, "angle", 180))
                return;
        }
        catch (JsonException error)
        {
            throw new IOException("Interstellar V4 вернул повреждённое описание профиля.", error);
        }

        throw new NotSupportedException("Этот профиль Interstellar не поддерживается. Ожидается V4 LCD 360 × 360 с прошивкой 3.2.");
    }

    private static bool HasValue(JsonElement data, string key, string expected) =>
        data.TryGetProperty(key, out var value) && string.Equals(value.ToString(), expected, StringComparison.Ordinal);

    private static bool HasNumber(JsonElement data, string key, int expected) =>
        data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int actual) && actual == expected;

    public async Task SendAsync(byte[] jpeg, CancellationToken cancellationToken)
    {
        JpegFrame.Validate(jpeg, Profile);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        int length = jpeg.Length + 6;
        byte[] packet = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            if (!live)
            {
                await stream.WriteAsync(LiveRequest, deadline.Token).ConfigureAwait(false);
                await Task.Delay(100, deadline.Token).ConfigureAwait(false);
                live = true;
            }

            JungleLeopardProtocol.Pack(jpeg, packet.AsSpan(0, length));
            await stream.WriteAsync(packet.AsMemory(0, length), deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Истекло время записи кадра Interstellar V4.", error);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packet);
        }
    }

    public void Dispose() => stream.Dispose();
}
