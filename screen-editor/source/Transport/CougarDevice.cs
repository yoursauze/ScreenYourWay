using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

// Single writer: JungleController serializes commands, image blocks and heartbeats.
internal sealed class CougarDevice : IDisplayDevice
{
    internal const string Name = "COUGAR CFV235 Vision";
    private const string Prefix = @"\\?\hid#vid_1d6b&pid_0126";
    private static readonly string Suffix = $"#{WindowsDeviceInterfaces.Hid:B}";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    internal static readonly DisplayProfile Panel = new(Name, null, new Size(1920, 462),
        RotateFlipType.RotateNoneFlipNone, 30, 2 * 1024 * 1024, 88) { SendOnChange = true };
    public DisplayProfile Profile => Panel;

    private readonly Stream stream;
    private readonly Action requireSelected;
    private readonly TimeProvider clock;
    private readonly byte[] input = new byte[CougarProtocol.ReportLength];
    private int sequence = Random.Shared.Next(1, int.MaxValue - 1);
    private long checkedAt;
    private long? lastState;
    private bool overlayCleared;

    private CougarDevice(Stream stream, Action requireSelected, TimeProvider clock)
    {
        this.stream = stream;
        this.requireSelected = requireSelected;
        this.clock = clock;
    }

    internal static bool SameFamily(string path) => WindowsDeviceInterfaces.PathMatches(path, Prefix);

    internal static bool MatchesPath(string path)
    {
        if (!path.StartsWith(Prefix + "#", StringComparison.OrdinalIgnoreCase) ||
            !path.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) ||
            path.Length <= Prefix.Length + 1 + Suffix.Length) return false;
        var instance = path.AsSpan((Prefix.Length + 1)..^Suffix.Length);
        if (!char.IsAsciiLetterOrDigit(instance[0]) || !char.IsAsciiLetterOrDigit(instance[^1])) return false;
        foreach (char c in instance)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('&' or '_' or '-')) return false;
        return true;
    }

    internal static bool SupportsHid(int vendor, int product, int page, int usage, int input, int output) =>
        vendor == 0x1d6b && product == 0x0126 && page == 0xff00 && usage == 1 &&
        input == CougarProtocol.ReportLength && output == CougarProtocol.ReportLength;

    internal static Task<CougarDevice> ConnectAsync(string path, Action requireSelected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!MatchesPath(path)) throw new NotSupportedException("Неизвестный путь HID COUGAR.");
        return StartAsync(OpenDevice(path), requireSelected, token);
    }

    internal static async Task<CougarDevice> StartAsync(Stream stream, Action requireSelected,
        CancellationToken token, TimeProvider? clock = null)
    {
        var device = new CougarDevice(stream, requireSelected, clock ?? TimeProvider.System);
        try
        {
            await device.ExchangeAsync(async deadline =>
            {
                device.CheckAccess(force: true);
                await device.CommandAsync("conn", null, deadline).ConfigureAwait(false);
                device.CheckAccess(force: true);
                await device.CommandAsync("power", new { @event = "resume" }, deadline).ConfigureAwait(false);
            }, 6, token).ConfigureAwait(false);
            return device;
        }
        catch
        {
            device.Dispose();
            throw;
        }
    }

    private void CheckAccess(bool force = false)
    {
        if (!force && clock.GetElapsedTime(checkedAt) < Interval) return;
        requireSelected();
        checkedAt = clock.GetTimestamp();
    }

    public bool NeedsKeepAlive
    {
        get
        {
            CheckAccess();
            return lastState is long previous && clock.GetElapsedTime(previous) >= Interval;
        }
    }

    public Task KeepAliveAsync(CancellationToken token) => ExchangeAsync(SendStateAsync, 3, token);

    public Task SendAsync(byte[] jpeg, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        JpegFrame.Validate(jpeg, Profile);
        return ExchangeAsync(async deadline =>
        {
            await UploadAsync(jpeg, "thermalright-screen.jpg", CougarProtocol.Jpeg, deadline).ConfigureAwait(false);
            if (!overlayCleared)
            {
                // realtimeDisplay may hide the background too. Replace only the old OSD.
                using var blank = new Bitmap(Panel.NativeSize.Width, Panel.NativeSize.Height, PixelFormat.Format32bppArgb);
                using var png = new MemoryStream();
                blank.Save(png, ImageFormat.Png);
                string file = clock.GetLocalNow().ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture) + ".osd";
                await UploadAsync(png.ToArray(), file, CougarProtocol.Png, deadline).ConfigureAwait(false);
                overlayCleared = true;
            }
            await SendStateAsync(deadline).ConfigureAwait(false);
        }, 20, token);
    }

    private async Task ExchangeAsync(Func<CancellationToken, Task> exchange, int seconds, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            limit.Token.ThrowIfCancellationRequested();
            await exchange(limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("COUGAR не подтвердил обмен вовремя.", error);
        }
    }

    private async Task UploadAsync(byte[] image, string fileName, byte format, CancellationToken token)
    {
        var started = clock.GetLocalNow();
        await CommandAsync("transport", new { type = "media", fileSize = image.Length, fileName }, token, started)
            .ConfigureAwait(false);
        int count = (image.Length - 1) / CougarProtocol.BlockSize + 1;
        var report = new byte[CougarProtocol.ReportLength];
        for (int index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            CheckAccess();
            int offset = index * CougarProtocol.BlockSize;
            int length = Math.Min(CougarProtocol.BlockSize, image.Length - offset);
            CougarProtocol.WriteBlock(report, image.AsSpan(offset, length), started.Second, index, count, format);
            await stream.WriteAsync(report, token).ConfigureAwait(false);
        }
        await ReceiveAsync("blocks", 0, token).ConfigureAwait(false);
        // Literal required by the panel's media protocol.
        await CommandAsync("transported", new { md5 = "todo", fileName }, token).ConfigureAwait(false);
    }

    private async Task SendStateAsync(CancellationToken token)
    {
        var now = clock.GetLocalNow();
        await CommandAsync("all", new
        {
            network = new { upload = 0, download = 0 },
            memory = new { total = 0, used = 0, load = 0, temperature = 0, speed = 0 },
            cpu = new { load = 0, temperature = 0, speedAverage = 0, power = 0, voltage = 0, usage = 0 },
            gpu = new { load = 0, temperature = 0, fan = 0, speed = 0, power = 0, voltage = 0, usage = 0 },
            disk = new { total = 0, used = 0, activity = 0, temperature = 0, readSpeed = 0, writeSpeed = 0 },
            fans = Array.Empty<int>(),
            motherboard = new { temperature = 0 },
            timestamp = now.ToUnixTimeMilliseconds()
        }, token, now).ConfigureAwait(false);
        lastState = clock.GetTimestamp();
    }

    private async Task CommandAsync(string command, object? payload, CancellationToken token, DateTimeOffset? at = null)
    {
        token.ThrowIfCancellationRequested();
        CheckAccess();
        sequence = sequence == int.MaxValue - 1 ? 1 : sequence + 1;
        byte[] report = CougarProtocol.Command(command, sequence, at ?? clock.GetLocalNow(), payload);
        await stream.WriteAsync(report, token).ConfigureAwait(false);
        await ReceiveAsync(command, sequence + 1, token).ConfigureAwait(false);
    }

    private async Task ReceiveAsync(string command, int ack, CancellationToken token)
    {
        using var reply = CancellationTokenSource.CreateLinkedTokenSource(token);
        reply.CancelAfter(TimeSpan.FromSeconds(3));
        int length = await stream.ReadAsync(input, reply.Token).ConfigureAwait(false);
        reply.Token.ThrowIfCancellationRequested();
        if (length == 0) throw new EndOfStreamException("Экран COUGAR отключён.");
        CougarProtocol.ValidateReply(input.AsSpan(0, length), command, ack);
    }

    public void Dispose() => stream.Dispose();

    private static FileStream OpenDevice(string path)
    {
        SafeFileHandle handle;
        try
        {
            handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new DisplayInUseException(error);
        }
        try
        {
            var attributes = new HidAttributes { Size = Marshal.SizeOf<HidAttributes>() };
            if (!HidD_GetAttributes(handle, ref attributes) || !HidD_GetPreparsedData(handle, out nint data))
                throw new NotSupportedException("Недоступен профиль HID COUGAR.");
            try
            {
                if (HidP_GetCaps(data, out HidCaps caps) != 0x00110000 ||
                    !SupportsHid(attributes.Vendor, attributes.Product, caps.Page, caps.Usage, caps.Input, caps.Output))
                    throw new NotSupportedException("Неизвестный профиль HID COUGAR.");
            }
            finally { HidD_FreePreparsedData(data); }
            return new FileStream(handle, FileAccess.ReadWrite, bufferSize: 1, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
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
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort Page;
        [FieldOffset(4)] public ushort Input;
        [FieldOffset(6)] public ushort Output;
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
}

internal static class CougarProtocol
{
    internal const int ReportLength = 1025;
    internal const int BlockSize = 1000;
    internal const byte Jpeg = 1, Png = 2;
    private const byte Delimiter = 0x5a, Escape = 0x5b;

    internal static byte[] Command(string command, int sequence, DateTimeOffset at, object? payload)
    {
        string method = command == "all" ? "STATE" : "POST";
        byte[] content = payload is null ? [] : JsonSerializer.SerializeToUtf8Bytes(payload);
        string header = FormattableString.Invariant(
            $"{method} {command} 1\r\nSeqNumber={sequence}\r\nDate={at.ToUnixTimeMilliseconds()}\r\n");
        if (content.Length != 0)
            header += FormattableString.Invariant($"ContentType=json\r\nContentLength={content.Length}\r\n");
        byte[] fields = Encoding.ASCII.GetBytes(header + "\r\n");
        int length = fields.Length + content.Length + 3;
        if (length + 3 > ReportLength) throw new InvalidDataException("Слишком длинная команда COUGAR.");
        Span<byte> data = stackalloc byte[length];
        BinaryPrimitives.WriteUInt16BigEndian(data, (ushort)(length + 2));
        fields.CopyTo(data[2..]);
        content.CopyTo(data[(2 + fields.Length)..]);
        data[^1] = Checksum(data[..^1]);

        var report = new byte[ReportLength];
        report[1] = Delimiter;
        int pos = 2;
        foreach (byte value in data)
        {
            bool escaped = value is Delimiter or Escape;
            if (pos + (escaped ? 2 : 1) >= report.Length)
                throw new InvalidDataException("Слишком длинная команда COUGAR.");
            if (escaped) report[pos++] = Escape;
            report[pos++] = escaped ? (byte)(value - Delimiter + 1) : value;
        }
        report[pos] = Delimiter;
        return report;
    }

    internal static void WriteBlock(Span<byte> report, ReadOnlySpan<byte> data, int second,
        int index, int count, byte format)
    {
        if (report.Length != ReportLength || data.Length is < 1 or > BlockSize ||
            second is < 0 or > 59 || count is < 1 or > ushort.MaxValue || index < 0 || index >= count ||
            index < count - 1 && data.Length != BlockSize || format is not (Jpeg or Png))
            throw new InvalidDataException("Некорректный блок COUGAR.");
        report.Clear();
        report[1] = 0x5c;
        BinaryPrimitives.WriteUInt16BigEndian(report[2..], (ushort)(data.Length + 21));
        report[4] = (byte)second;
        BinaryPrimitives.WriteUInt16BigEndian(report[5..], (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(report[7..], (ushort)index);
        report[9] = format;
        data.CopyTo(report[25..]);
    }

    internal static void ValidateReply(ReadOnlySpan<byte> report, string command, int ack)
    {
        InvalidDataException Invalid(Exception? cause = null) =>
            new($"Некорректное подтверждение COUGAR «{command}».", cause);
        if (report.Length != ReportLength || report[0] != 0 || report[1] != Delimiter) throw Invalid();
        Span<byte> data = stackalloc byte[ReportLength];
        int length = 0, pos = 2;
        for (; pos < report.Length && report[pos] != Delimiter; pos++)
        {
            byte value = report[pos];
            if (value == Escape)
            {
                if (++pos >= report.Length || report[pos] is not (1 or 2)) throw Invalid();
                value = (byte)(Delimiter + report[pos] - 1);
            }
            data[length++] = value;
        }
        if (pos >= report.Length || report[(pos + 1)..].ContainsAnyExcept((byte)0) ||
            length < 3 || BinaryPrimitives.ReadUInt16BigEndian(data) != length + 2 ||
            Checksum(data[..(length - 1)]) != data[length - 1]) throw Invalid();

        var message = data[2..(length - 1)];
        int split = message.IndexOf("\r\n\r\n"u8);
        if (split < 0) throw Invalid();
        var body = message[(split + 4)..];
        string[] lines = Encoding.ASCII.GetString(message[..split]).Split("\r\n");
        if (lines[0] != "1 200") throw Invalid();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.AsSpan(1))
        {
            int divider = line.IndexOf('=');
            if (divider <= 0 || !line[..divider].All(char.IsAsciiLetterOrDigit) ||
                line.Any(c => c is < ' ' or > '~') || !fields.TryAdd(line[..divider], line[(divider + 1)..]))
                throw Invalid();
        }
        if (fields.GetValueOrDefault("AckNumber") != ack.ToString(CultureInfo.InvariantCulture) ||
            fields.TryGetValue("ContentLength", out var size) && size != body.Length.ToString(CultureInfo.InvariantCulture) ||
            fields.TryGetValue("ContentType", out var type) && type != "json") throw Invalid();

        bool identity = command == "conn";
        if (identity && fields.Keys.Any(name =>
            name.ToUpperInvariant() is not ("ACKNUMBER" or "CONTENTTYPE" or "CONTENTLENGTH")))
            throw Invalid();
        if (body.IsEmpty && command is "blocks" or "power" or "all") return;
        try
        {
            var json = JsonSerializer.Deserialize<JsonElement>(body);
            if (json.ValueKind != JsonValueKind.Object) throw Invalid();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in json.EnumerateObject())
            {
                string name = property.Name;
                if (identity && name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) throw Invalid();
                if (name.Length == 0 || name.Trim() != name || name.Any(char.IsControl) ||
                    !names.Add(name) || (!identity && ContradictsResult(name, property.Value)))
                    throw Invalid();
            }
            if (identity) ValidateConnection(json);
            else if (!json.TryGetProperty("state", out _) || ContainsError(json)) throw Invalid();
        }
        catch (JsonException error)
        {
            throw Invalid(error);
        }
    }

    // Only OS is guaranteed on conn. Every optional field must match a known
    // scalar before resume, even when state already reports success.
    private static void ValidateConnection(JsonElement json)
    {
        static NotSupportedException UnknownProfile() => new("Неизвестный ответ на запрос профиля COUGAR.");
        static bool Dimension(JsonElement value, int expected) =>
            value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int pixels) && pixels == expected;

        if (!json.TryGetProperty("OS", out var os) || os.ValueKind != JsonValueKind.String || !os.ValueEquals("Linux"))
            throw UnknownProfile();
        foreach (var property in json.EnumerateObject())
        {
            if (property.NameEquals("OS")) continue;
            var value = property.Value;
            string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            switch (property.Name.ToUpperInvariant())
            {
                case "STATE" when text == "success":
                case "STATUS" when text == "ok":
                case "OK" when value.ValueKind == JsonValueKind.True:
                    break;
                case "MODEL":
                    if (text is not ("CFV235" or "CFV235 Vision" or CougarDevice.Name)) throw UnknownProfile();
                    break;
                case "WIDTH":
                    if (!Dimension(value, CougarDevice.Panel.NativeSize.Width)) throw UnknownProfile();
                    break;
                case "HEIGHT":
                    if (!Dimension(value, CougarDevice.Panel.NativeSize.Height)) throw UnknownProfile();
                    break;
                default:
                    throw new InvalidDataException("Некорректное подтверждение COUGAR «conn».");
            }
        }
    }

    // Other commands require state=success whenever a body is present.
    private static bool ContradictsResult(string name, JsonElement value) => name.ToUpperInvariant() switch
    {
        "STATE" => value.ValueKind != JsonValueKind.String || !value.ValueEquals("success"),
        "STATUS" => value.ValueKind != JsonValueKind.String || value.GetString() is not ("success" or "ok"),
        "OK" or "SUCCESS" => value.ValueKind != JsonValueKind.True,
        _ => false
    };

    private static bool ContainsError(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => value.EnumerateObject().Any(field =>
            field.Name.ToUpperInvariant() is "ERR" or "ERROR" or "ERRORS" or "ERRORCODE" or "ERRORMESSAGE"
                or "ERROR_CODE" or "ERROR_MESSAGE" || ContainsError(field.Value)),
        JsonValueKind.Array => value.EnumerateArray().Any(ContainsError),
        _ => false
    };

    private static byte Checksum(ReadOnlySpan<byte> data)
    {
        int sum = 0;
        foreach (byte b in data) sum += b;
        return (byte)sum;
    }
}
