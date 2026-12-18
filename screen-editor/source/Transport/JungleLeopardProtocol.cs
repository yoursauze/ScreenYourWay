using System.Drawing;
using System.Buffers.Binary;
using System.Text.Json;

namespace JungleScreen;

internal static class JungleLeopardProtocol
{
    internal const byte IdentityCommand = 0x06;
    internal const byte LiveCommand = 0x11;
    internal static readonly Size NativeSize = new(960, 480);

    internal static byte[] CreateCommand(byte command)
    {
        byte[] packet = [0x55, 0xAA, 7, 0, command, 0, 0];
        WriteChecksum(packet);
        return packet;
    }

    internal static async Task<(string Model, string Firmware, Size Size)> ReadIdentityAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> payload = await ReadIdentityPayloadAsync(stream, cancellationToken).ConfigureAwait(false);
        return ParseIdentity(payload);
    }

    internal static async Task<ReadOnlyMemory<byte>> ReadIdentityPayloadAsync(
        Stream stream, CancellationToken cancellationToken)
    {
        var marker = new byte[1];
        bool seenFirst = false;
        while (true)
        {
            await stream.ReadExactlyAsync(marker, cancellationToken).ConfigureAwait(false);
            if (!seenFirst || marker[0] != 0xAA)
            {
                seenFirst = marker[0] == 0x55;
                continue;
            }

            var lengthBytes = new byte[2];
            await stream.ReadExactlyAsync(lengthBytes, cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(lengthBytes);
            seenFirst = false;
            if (length is < 7 or > 4096)
                continue;

            var packet = new byte[length];
            packet[0] = 0x55;
            packet[1] = 0xAA;
            lengthBytes.CopyTo(packet, 2);
            await stream.ReadExactlyAsync(packet.AsMemory(4), cancellationToken).ConfigureAwait(false);
            if (packet[4] != IdentityCommand ||
                BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(length - 2)) != Checksum(packet.AsSpan(0, length - 2)))
                continue;

            return packet.AsMemory(5, length - 7);
        }
    }

    private static (string Model, string Firmware, Size Size) ParseIdentity(ReadOnlyMemory<byte> payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            JsonElement info = document.RootElement.GetProperty("data");
            string? model = info.GetProperty("model").GetString();
            string firmware = info.GetProperty("version").ToString();
            var size = new Size(info.GetProperty("width").GetInt32(), info.GetProperty("height").GetInt32());
            if (model != "TXW818-ST7701S-5.5inch-hor" || size != NativeSize ||
                !Version.TryParse(firmware, out Version? version) || version < new Version(2, 8))
                throw new NotSupportedException($"Этот профиль Jungle Leopard не поддерживается ({model}, {size.Width} × {size.Height}, версия {firmware}).");

            return (model, firmware, size);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Экран Jungle Leopard вернул неполные данные профиля.", error);
        }
    }

    internal static void Pack(ReadOnlySpan<byte> jpeg, Span<byte> packet)
    {
        BinaryPrimitives.WriteInt32LittleEndian(packet, jpeg.Length);
        jpeg.CopyTo(packet[4..]);
        WriteChecksum(packet);
    }

    private static void WriteChecksum(Span<byte> packet) =>
        BinaryPrimitives.WriteUInt16LittleEndian(packet[^2..], Checksum(packet[..^2]));

    private static ushort Checksum(ReadOnlySpan<byte> bytes)
    {
        uint sum = 0;
        foreach (byte value in bytes)
            sum += value;
        return (ushort)sum;
    }
}
