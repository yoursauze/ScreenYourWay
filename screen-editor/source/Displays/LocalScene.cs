using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace JungleScreen;

// One private loopback endpoint per display session. No HTTP.sys registration or URL ACL.
internal sealed class LocalScene : IDisposable
{
    private const int ClientLimit = 4;
    private const int HeaderLimit = 8192;
    private const int PollIntervalMs = 80;
    private const int EncodeIntervalMs = PollIntervalMs / 2;
    private static readonly byte[] Page = Encoding.UTF8.GetBytes($$"""
        <!doctype html>
        <html lang="ru">
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <title>Живой экран</title>
        <link rel="icon" href="data:,">
        <style>
          html,body,img{display:block;width:100%;height:100%;margin:0;overflow:hidden;background:black}
          img{object-fit:cover}
        </style>
        <body><img alt="">
        <script>
          let picture = document.querySelector('img');
          const retryMs = [500, 500, 500, 1000, 2000, 4000];
          const timeoutMs = 500;
          let errors = 0;
          async function refresh() {
            const start = performance.now();
            const controller = new AbortController();
            let timer, url, candidate;
            // One deadline for the whole frame. Only refresh can publish or schedule a retry.
            const deadline = new Promise((_, reject) => { timer = setTimeout(reject, timeoutMs); });
            async function withinDeadline(operation) {
              const value = await Promise.race([operation, deadline]);
              // A completion can run before an overdue timer when the page resumes.
              if (performance.now() - start >= timeoutMs) throw new Error();
              return value;
            }
            try {
              const response = await withinDeadline(fetch('frame.jpg', {
                cache:'no-store', credentials:'omit', redirect:'error', signal:controller.signal
              }));
              if (!response.ok) throw new Error();
              if (response.status === 200) {
                url = URL.createObjectURL(await withinDeadline(response.blob()));
                candidate = new Image();
                candidate.alt = '';
                candidate.src = url;
                await withinDeadline(candidate.decode());
                picture.replaceWith(candidate);
                picture = candidate;
              } else {
                picture.removeAttribute('src');
              }
              errors = 0;
            } catch {
              picture.removeAttribute('src');
              controller.abort();
              if (candidate) candidate.removeAttribute('src');
              errors = Math.min(errors + 1, retryMs.length);
            } finally {
              clearTimeout(timer);
              if (url) URL.revokeObjectURL(url);
            }
            setTimeout(refresh, errors ? retryMs[errors - 1] : Math.max(0, {{PollIntervalMs}} - (performance.now() - start)));
          }
          refresh();
        </script>
        </body></html>
        """);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    private readonly string path = "/" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)) + "/";
    private readonly string host;
    private readonly object gate = new();
    private readonly HashSet<TcpClient> clients = new();
    private readonly PanelJpeg encoder = new();
    private Bitmap? pending;
    private long nextFrame;
    private volatile byte[]? latest;
    private volatile bool failed;
    private bool stopped, encoding;

    internal string Url { get; }
    internal bool Failed => failed;
    internal bool ReadyForFrame { get { lock (gate) return !stopped && !encoding && Stopwatch.GetTimestamp() >= nextFrame; } }

    internal LocalScene()
    {
        try
        {
            listener.Start(ClientLimit);
            host = ((IPEndPoint)listener.LocalEndpoint).ToString();
            Url = "http://" + host + path;
            _ = Task.Run(ListenAsync);
        }
        catch
        {
            listener.Dispose();
            encoder.Dispose();
            throw;
        }
    }

    // At most one frame belongs to the encoder. On refusal the caller still owns it.
    internal bool TrySubmit(Bitmap frame)
    {
        lock (gate)
        {
            long now = Stopwatch.GetTimestamp();
            if (stopped || encoding || now < nextFrame) return false;
            // Leave room for the next render tick before the page polls again.
            // At 30 Hz a 40 ms cooldown accepts every second frame (~67 ms).
            nextFrame = now + Stopwatch.Frequency * EncodeIntervalMs / 1000;
            pending = frame;
            encoding = true;
        }
        _ = Task.Run(Encode);
        return true;
    }

    private void Encode()
    {
        Bitmap frame;
        lock (gate)
        {
            if (stopped) return; // Stop already freed a frame that had not started.
            frame = pending!;
            pending = null;
        }
        try
        {
            byte[] jpeg;
            using (frame)
                jpeg = encoder.Encode(frame, 85, int.MaxValue) ?? throw new InvalidDataException();
            lock (gate) if (!stopped) latest = jpeg;
        }
        catch (Exception) { Stop(failure: true); }
        finally
        {
            lock (gate)
            {
                encoding = false;
                if (stopped) encoder.Dispose();
            }
        }
    }

    private async Task ListenAsync()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                lock (gate)
                {
                    if (stopped || clients.Count >= ClientLimit)
                    {
                        client.Dispose();
                        if (stopped) return;
                        continue;
                    }
                    clients.Add(client);
                }
                _ = ServeAsync(client);
            }
        }
        catch (Exception) { Stop(failure: true); }
    }

    private async Task ServeAsync(TcpClient client)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var token = timeout.Token;
            using var stream = client.GetStream();
            var buffer = new byte[HeaderLimit];
            int used = 0;
            Reply reply = new("431 Request Header Fields Too Large");
            while (used < buffer.Length)
            {
                int count = await stream.ReadAsync(buffer.AsMemory(used), token);
                if (count == 0) return;
                int from = Math.Max(0, used - 3);
                used += count;
                int end = buffer.AsSpan(from, used - from).IndexOf("\r\n\r\n"u8);
                if (end < 0) continue;
                // One request per connection. Never interpret a body or pipelined input.
                reply = from + end + 4 == used
                    ? Route(Encoding.Latin1.GetString(buffer, 0, used - 4))
                    : new("400 Bad Request");
                break;
            }

            string headers = $"HTTP/1.1 {reply.Status}\r\nConnection: close\r\n" +
                "Cache-Control: no-store, no-cache, max-age=0, must-revalidate\r\nPragma: no-cache\r\n" +
                "Referrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "Content-Security-Policy: default-src 'none'; base-uri 'none'; connect-src 'self'; " +
                "img-src blob: data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'\r\n";
            if (reply.Status == "405 Method Not Allowed") headers += "Allow: GET\r\n";
            if (reply.Status != "204 No Content")
                headers += $"Content-Type: {reply.Type}\r\nContent-Length: {reply.Body?.Length ?? 0}\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers + "\r\n"), token);
            if (reply.Body != null) await stream.WriteAsync(reply.Body, token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or InvalidOperationException)
        {
            // A disconnect, timeout or Stop only ends this request.
        }
        finally
        {
            client.Dispose();
            lock (gate) clients.Remove(client);
        }
    }

    private readonly record struct Reply(string Status, string Type = "text/plain", byte[]? Body = null);

    private Reply Route(string request)
    {
        var lines = request.Split("\r\n");
        var start = lines[0].Split(' ');
        if (start.Length != 3 || start[2] is not ("HTTP/1.0" or "HTTP/1.1")) return new("400 Bad Request");
        bool hasHost = false;
        for (int i = 1; i < lines.Length; i++)
        {
            string line = lines[i];
            int colon = line.IndexOf(':');
            if (colon < 1 || line.Any(c => (c < ' ' && c != '\t') || c == 127)) return new("400 Bad Request");
            string key = line[..colon];
            if (key.Any(c => !char.IsAsciiLetterOrDigit(c) && !"!#$%&'*+-.^_`|~".Contains(c)))
                return new("400 Bad Request");
            if (key.Equals("Host", StringComparison.OrdinalIgnoreCase))
            {
                if (hasHost || line[(colon + 1)..].Trim(' ', '\t') != host) return new("400 Bad Request");
                hasHost = true;
            }
            if (key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) ||
                (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                 line[(colon + 1)..].Trim(' ', '\t') != "0")) return new("400 Bad Request");
        }
        if (!hasHost) return new("400 Bad Request");
        if (start[0] != "GET") return new("405 Method Not Allowed");
        if (start[1] == path || start[1] == path + "?kraken=1")
            return new("200 OK", "text/html; charset=utf-8", Page);
        if (start[1] == path + "frame.jpg")
            return latest is { } jpeg ? new("200 OK", "image/jpeg", jpeg) : new("204 No Content");
        return new("404 Not Found");
    }

    public void Dispose() => Stop(failure: false);

    private void Stop(bool failure)
    {
        TcpClient[] active;
        lock (gate)
        {
            if (stopped) return;
            stopped = true;
            failed = failure;
            latest = null;
            // GDI+ cannot be interrupted safely. Only an encoding already in progress
            // keeps its bitmap and codec until the worker exits, without blocking WPF.
            if (!encoding || pending != null) encoder.Dispose();
            pending?.Dispose();
            pending = null;
            active = clients.ToArray();
            clients.Clear();
        }
        listener.Dispose();
        foreach (var client in active) client.Dispose();
    }
}
