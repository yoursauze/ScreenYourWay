using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace JungleScreen;

// A single instance owns the endpoint for its entire lifetime. Each connection carries
// one bounded request, one reply and a one-byte receipt before Disconnect discards buffers.
internal sealed class StudioPipe : IDisposable
{
    private const int WireVersion = 1;
    private const int ResponseLimit = 128 * 1024;
    private const PipeOptions Flags = PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous;
    private static readonly int WindowsSession = GetSession();
    internal static readonly string Name = $"ScreenEditor.v1.{WindowsSession}.{typeof(StudioPipe).Module.ModuleVersionId:N}";

    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly NamedPipeServerStream server;
    private readonly CancellationTokenSource stop = new();
    private readonly Task loop;
    private int disposed;

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out int id);

    private static int GetSession()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    internal StudioPipe(JungleController controller)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        server = NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            Flags | PipeOptions.FirstPipeInstance, 4096, 4096, null, HandleInheritability.None,
            PipeAccessRights.ChangePermissions);
        try
        {
            // CurrentUserOnly restricts the account. Also reject network logons (SMB).
            var acl = server.GetAccessControl();
            acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            server.SetAccessControl(acl);
            loop = Task.Run(() => ServeAsync(controller, dispatcher));
        }
        catch
        {
            server.Dispose();
            stop.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        server.Dispose();
        // Do not wait on the UI thread for a dispatcher operation queued by the listener.
        _ = loop.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }

    private async Task ServeAsync(JungleController controller, Dispatcher dispatcher)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await server.WaitForConnectionAsync(stop.Token);
                if (!GetNamedPipeClientSessionId(server.SafePipeHandle, out int id) || id != WindowsSession)
                    continue;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                var token = deadline.Token;
                var bytes = await ReceiveAsync(server, BridgeJson.RequestLimit, token);
                BridgeReply response;
                try
                {
                    var request = BridgeJson.Parse(bytes);
                    response = await DispatchAsync(request, controller, dispatcher, token);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    response = BridgeReply.Fail("bad_request", "Expected one JSON object with unique fields.");
                }
                catch (Exception)
                {
                    response = BridgeReply.Fail("studio_error", "Read the current state before retrying.");
                }
                await SendAsync(server, JsonSerializer.SerializeToUtf8Bytes(response, BridgeJson.Options), token);
                await server.ReadExactlyAsync(new byte[1], token);
            }
            catch (Exception) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException)
            {
                // A disconnected, slow or malformed peer must not stop subsequent requests.
            }
            finally
            {
                if (!stop.IsCancellationRequested)
                {
                    try { server.Disconnect(); }
                    catch (ObjectDisposedException) { }
                    catch (IOException) { }
                }
            }
        }
    }

    private async Task<BridgeReply> DispatchAsync(JsonElement request, JungleController controller,
        Dispatcher dispatcher, CancellationToken token)
    {
        if (request.ValueKind != JsonValueKind.Object || !request.TryGetProperty("wire", out var wire) ||
            wire.ValueKind != JsonValueKind.Number || !wire.TryGetInt32(out int version) || version != WireVersion)
            return BridgeReply.Fail("wire_version", "Use the same screen editor build for both processes.");
        if (request.EnumerateObject().Count() != 3 || !BridgeJson.HasString(request, "tool") ||
            !request.TryGetProperty("arguments", out var args))
            return BridgeReply.Fail("bad_request", "Expected wire, tool and arguments.");
        string tool = request.GetProperty("tool").GetString()!;
        // The pipe is an independent trust boundary. Do not rely on checks in --mcp.
        var error = StudioTools.Validate(tool, args);
        if (error != null) return error;
        return await dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            return StudioTools.Execute(controller, session, tool, args);
        }, DispatcherPriority.Background, token).Task;
    }

    internal static async Task<BridgeReply> CallAsync(string tool, JsonElement arguments)
    {
        bool sent = false;
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.InOut, Flags,
                TokenImpersonationLevel.Identification);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var token = timeout.Token;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { wire = WireVersion, tool, arguments }, BridgeJson.Options);
            if (bytes.Length > BridgeJson.RequestLimit)
                return BridgeReply.Fail("bad_request", "Serialized arguments exceed 32768 bytes.");
            await pipe.ConnectAsync(1600, token).ConfigureAwait(false);
            sent = true;
            await SendAsync(pipe, bytes, token).ConfigureAwait(false);
            var result = await ReceiveAsync(pipe, ResponseLimit, token).ConfigureAwait(false);
            await pipe.WriteAsync(new byte[] { 1 }, token).ConfigureAwait(false);
            return BridgeJson.Parse(result).Deserialize<BridgeReply>(BridgeJson.Options) ?? throw new JsonException();
        }
        catch (Exception)
        {
            return sent
                ? BridgeReply.Fail("reply_lost", "Outcome unknown. Read screen_get_state before retrying.")
                : BridgeReply.Fail("unavailable", "Start the same build with --allow-mcp in this Windows session and account. Check elevation and retry.");
        }
    }

    private static async Task SendAsync(Stream pipe, byte[] bytes, CancellationToken token)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await pipe.WriteAsync(header, token).ConfigureAwait(false);
        await pipe.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private static async Task<byte[]> ReceiveAsync(Stream pipe, int limit, CancellationToken token)
    {
        var header = new byte[4];
        await pipe.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size <= 0 || size > limit) throw new InvalidDataException();
        var bytes = new byte[size];
        await pipe.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes;
    }
}
