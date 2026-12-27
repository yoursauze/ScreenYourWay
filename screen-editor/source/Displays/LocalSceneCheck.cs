#if STUDIO_CHECK
using System.Diagnostics;
using System.Drawing;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace JungleScreen;

internal static partial class StudioCheck
{
    static partial void CheckLocalScene(string dir)
    {
        const int pollMs = 80;
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(4)
        };

        static Uri Address(LocalScene scene)
        {
            var address = new Uri(scene.Url);
            Check(address.Scheme == "http" && address.Host == "127.0.0.1" && address.Port > 0 &&
                address.AbsolutePath.Length >= 34 && address.AbsolutePath.EndsWith('/') &&
                address.Query == "" && address.Fragment == "", "Живой экран · локальный адрес сеанса");
            return address;
        }

        byte[] Get(Uri address, HttpStatusCode expected, string? type = null)
        {
            using var response = http.GetAsync(address).GetAwaiter().GetResult();
            if (response.StatusCode != expected || response.Headers.CacheControl is not { NoStore: true, NoCache: true } ||
                (type != null && response.Content.Headers.ContentType?.MediaType != type))
                throw new InvalidDataException("Живой экран · ответ HTTP, тип или кеширование");
            return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }

        static TcpClient Connect(Uri address)
        {
            var client = new TcpClient(AddressFamily.InterNetwork) { ReceiveTimeout = 4000, SendTimeout = 4000 };
            try
            {
                client.ConnectAsync(IPAddress.Loopback, address.Port).WaitAsync(TimeSpan.FromSeconds(4))
                    .GetAwaiter().GetResult();
                return client;
            }
            catch { client.Dispose(); throw; }
        }

        static bool Closed(TcpClient client)
        {
            try { return client.GetStream().ReadByte() == -1; }
            catch (IOException ex) when (ex.InnerException is SocketException
                { SocketErrorCode: SocketError.ConnectionReset or SocketError.ConnectionAborted }) { return true; }
        }

        static bool PortClosed(Uri address)
        {
            try { using var unexpected = Connect(address); return false; }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { return true; }
        }

        using var scene = new LocalScene();
        var root = Address(scene);
        var frame = new Uri(root, "frame.jpg");
        var page = Get(root, HttpStatusCode.OK, "text/html");
        var html = Encoding.UTF8.GetString(page);
        Check(page.SequenceEqual(Get(new Uri(root, "?kraken=1"), HttpStatusCode.OK, "text/html")) &&
            html.Contains("width:100%;height:100%") && html.Contains("overflow:hidden") &&
            html.Contains("fetch('frame.jpg'") && html.Contains("cache:'no-store'") &&
            html.Contains("setTimeout(refresh") && html.Contains($"{pollMs} -") && !html.Contains("://") &&
            !html.Contains("<script src") && !html.Contains(root.AbsolutePath),
            "Живой экран · страница и Kraken, весь экран, локальный JPEG каждые 80 мс без кеша");
        Check(Get(frame, HttpStatusCode.NoContent).Length == 0 &&
            Get(new Uri(root, "/"), HttpStatusCode.NotFound).Length == 0 &&
            Get(new Uri(root, "/frame.jpg"), HttpStatusCode.NotFound).Length == 0,
            "Живой экран · до первого кадра пусто, без пути сеанса нет страницы и изображения");

        string Request(string request)
        {
            using var client = Connect(root);
            client.GetStream().Write(Encoding.ASCII.GetBytes(request));
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            return reader.ReadLine() ?? "";
        }

        string line = $"GET {root.AbsolutePath} HTTP/1.1\r\n";
        string host = $"Host: {root.Authority}\r\n";
        Check(Request(line + "\r\n").Contains("400") &&
            Request(line + "Host: localhost:" + root.Port + "\r\n\r\n").Contains("400") &&
            Request(line + "Host: 127.0.0.1\r\n\r\n").Contains("400") &&
            Request(line + host + host.ToLowerInvariant() + "\r\n").Contains("400") &&
            Request(line + host + "Transfer-Encoding: chunked\r\n\r\n").Contains("400") &&
            Request("POST" + line[3..] + host + "\r\n").Contains("405") &&
            Request("HEAD" + line[3..] + host + "\r\n").Contains("405") &&
            Request(new string('x', 8192)).Contains("431"),
            "Живой экран · только GET, ровно один точный Host с портом, ограниченные заголовки без тела");

        byte[] Change(Color color, byte[]? previous)
        {
            var bitmap = new Bitmap(320, 240);
            using (var graphics = Graphics.FromImage(bitmap)) graphics.Clear(color);
            if (!scene.TrySubmit(bitmap))
            {
                bitmap.Dispose();
                throw new InvalidOperationException("Живой экран · свободный кодировщик отклонил кадр");
            }
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(4) && !scene.Failed)
            {
                Thread.Sleep(10);
                using var response = http.GetAsync(frame).GetAwaiter().GetResult();
                if (response.StatusCode == HttpStatusCode.NoContent) continue;
                var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                if (previous != null && bytes.SequenceEqual(previous)) continue;
                using var buffer = new MemoryStream(bytes);
                using var image = new Bitmap(buffer);
                var pixel = image.GetPixel(160, 120);
                Check(image.Size == new Size(320, 240) && Math.Abs(pixel.R - color.R) < 8 &&
                    Math.Abs(pixel.B - color.B) < 8 && Rejects<ArgumentException>(() => _ = bitmap.Width) &&
                    bytes.SequenceEqual(Get(frame, HttpStatusCode.OK, "image/jpeg")),
                    "Живой экран · изменился JPEG, размер и цвет совпадают, Bitmap освобождён · " + color.Name);
                return bytes;
            }
            throw new TimeoutException("Живой экран · нет нового кадра");
        }

        var red = Change(Color.Red, null);
        Thread.Sleep(3 * pollMs);
        Check(Get(frame, HttpStatusCode.OK, "image/jpeg").SequenceEqual(red),
            "Живой экран · при редких обновлениях последний JPEG доступен и через три интервала опроса");
        Change(Color.Blue, red);
        using (var aborted = Connect(root)) aborted.GetStream().Write("GET "u8);
        using var pending = Connect(root);
        pending.GetStream().Write("GET "u8);
        Check(Get(root, HttpStatusCode.OK, "text/html").SequenceEqual(page) && !scene.Failed,
            "Живой экран · оборванный и медленный запросы не мешают другому клиенту");

        var first = new Bitmap(1920, 1080);
        var second = new Bitmap(32, 32);
        bool accepted = SpinWait.SpinUntil(() => scene.TrySubmit(first), 3000);
        bool busy = !scene.TrySubmit(second);
        if (!accepted) first.Dispose();
        if (busy) second.SetPixel(0, 0, Color.White);
        scene.Dispose();
        scene.Dispose();
        Check(accepted && busy && !scene.TrySubmit(second) && second.GetPixel(0, 0).R == 255,
            "Живой экран · занятый и остановленный кодировщик оставляют кадр владельцу");
        second.Dispose();
        Check(Closed(pending) && PortClosed(root) && !scene.Failed,
            "Живой экран · остановка при кодировании закрыла клиент и порт, повторная остановка безопасна");

        CheckCadence();

        void CheckCadence()
        {
            using var moving = new LocalScene();
            var jpeg = new Uri(Address(moving), "frame.jpg");
            const int warmupMs = 400, samples = 76;
            var clock = Stopwatch.StartNew();
            void WaitUntil(double ms)
            {
                while (clock.Elapsed.TotalMilliseconds < ms - 2) Thread.Sleep(1);
                while (clock.Elapsed.TotalMilliseconds < ms) Thread.SpinWait(64);
            }

            // Independent page readers, with the HTTP time included in each 80 ms period.
            var readers = new[] { 12, 22, 52 }.Select(phase => Task.Factory.StartNew(() =>
            {
                var seen = new HashSet<string>();
                WaitUntil(warmupMs + phase);
                double start = clock.Elapsed.TotalMilliseconds;
                for (int i = 0; i < samples; i++)
                {
                    var bytes = Get(jpeg, HttpStatusCode.OK, "image/jpeg");
                    seen.Add(Convert.ToHexString(SHA256.HashData(bytes)));
                    WaitUntil(start + (i + 1) * pollMs);
                }
                double fps = seen.Count * 1000 / (clock.Elapsed.TotalMilliseconds - start);
                return (phase, seen.Count, fps);
            }, TaskCreationOptions.LongRunning)).ToArray();

            // Move a bar across the frame at 30 Hz. Never retry a dropped frame.
            for (int i = 0; i * 1000.0 / 30 < warmupMs + (samples + 1) * pollMs; i++)
            {
                WaitUntil(i * 1000.0 / 30);
                var bitmap = new Bitmap(480, 480);
                using (var graphics = Graphics.FromImage(bitmap))
                    graphics.FillRectangle(Brushes.White, i * 2, 0, 32, 480);
                if (!moving.TrySubmit(bitmap)) bitmap.Dispose();
            }

            var rates = Task.WhenAll(readers).GetAwaiter().GetResult();
            Check(!moving.Failed && rates.All(r => r.fps is >= 10 and <= 15),
                "Живой экран · 480×480, 30 Гц, разные JPEG по HTTP · " +
                string.Join(", ", rates.Select(r => $"{r.phase} мс — {r.Count}/{samples} ({r.fps:F2} кадр/с)")));
        }

        using var next = new LocalScene();
        var restarted = Address(next);
        Check(root.AbsolutePath != restarted.AbsolutePath &&
            Get(new Uri(restarted, root.AbsolutePath), HttpStatusCode.NotFound).Length == 0 &&
            Get(new Uri(restarted, root.AbsolutePath + "frame.jpg"), HttpStatusCode.NotFound).Length == 0 &&
            Get(new Uri(restarted, "frame.jpg"), HttpStatusCode.NoContent).Length == 0,
            "Живой экран · новый сеанс без старого пути и кадров");

        var slow = new List<TcpClient>();
        try
        {
            for (int i = 0; i < 4; i++)
            {
                var client = Connect(restarted);
                slow.Add(client);
                client.GetStream().Write("GET "u8);
            }
            using var excess = Connect(restarted);
            Check(Closed(excess) && !slow[0].Client.Poll(0, SelectMode.SelectRead) &&
                slow.All(Closed) && Get(restarted, HttpStatusCode.OK, "text/html").SequenceEqual(page) && !next.Failed,
                "Живой экран · лимит четырёх клиентов, таймаут неполных запросов, приём возобновлён");
        }
        finally { foreach (var client in slow) client.Dispose(); }

        var invalid = new Bitmap(1, 1);
        invalid.Dispose();
        using var refused = new Bitmap(1, 1);
        Check(next.TrySubmit(invalid) && SpinWait.SpinUntil(() => next.Failed, 3000) &&
            !next.TrySubmit(refused) && refused.Width == 1,
            "Живой экран · ошибка кодирования завершает сеанс, следующий кадр остаётся у отправителя");
    }
}
#endif
