using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// Compiled only into the offline weather test executable.
internal static partial class OutboundPolicy
{
    private sealed class Capture : HttpMessageHandler
    {
        internal int Count;
        internal Uri Uri;
        internal string Method, Headers, ContentHeaders;
        internal byte[] Body;
        internal Func<int, HttpStatusCode> Status = n => HttpStatusCode.OK;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            Uri = request.RequestUri; Method = request.Method.Method;
            Headers = request.Headers.ToString();
            ContentHeaders = request.Content == null ? "" : request.Content.Headers.ToString();
            Body = request.Content == null ? new byte[0] : await request.Content.ReadAsByteArrayAsync();
            return new HttpResponseMessage(Status(Count)) { Content = new StringContent("{}") };
        }
    }

    private static void Verify(bool ok, string invariant)
    {
        if (!ok) throw new InvalidOperationException(invariant);
    }

    private static async Task Denied(Func<Task> run, Capture capture, OutboundDenial reason)
    {
        int before = capture.Count;
        try { await run(); }
        catch (OutboundDenied)
        {
            Verify(capture.Count == before && LastDenial == reason, "rejected request reached transport or wrong category");
            return;
        }
        throw new InvalidOperationException("expected policy rejection");
    }

    internal static async Task TestBoundary()
    {
        var capture = new Capture();
        using (var client = new HttpClient(capture))
        {
            var uri = new Uri("https://example.invalid/v1/chat/completions");
            foreach (OutboundUse purpose in Enum.GetValues(typeof(OutboundUse)))
            {
                bool model = purpose <= OutboundUse.Generate || purpose == OutboundUse.DesktopVision || purpose == OutboundUse.AgentLoop;
                var target = model ? uri : new Uri(purpose == OutboundUse.City ?
                    "https://geocoding-api.open-meteo.com/v1/search?name=synthetic&count=8&language=zh" :
                    purpose == OutboundUse.Forecast ? "https://api.open-meteo.com/v1/forecast?latitude=1&longitude=2&current=temperature_2m,weather_code" :
                    "https://api.met.no/weatherapi/locationforecast/2.0/compact?lat=1&lon=2");
                var approved = new Snapshot(purpose, Version, target, model ? "{\"synthetic\":\"合成\"}" : null, model ? "fake" : null);
                int before = capture.Count;
                await Dispatch(client, approved, () => true, CancellationToken.None);
                Verify(capture.Count == before + 1 && capture.Uri.AbsoluteUri == approved.Target.AbsoluteUri &&
                    capture.Method == approved.Method.Method && capture.Body.SequenceEqual(Encoding.UTF8.GetBytes(approved.Json ?? "")) &&
                    capture.Headers.Trim() == (model ? "Authorization: Bearer fake" : "User-Agent: " + WeatherAgent) &&
                    capture.ContentHeaders.Trim() == (model ? "Content-Type: application/json; charset=utf-8" : ""), "snapshot changed at transport");
            }
            var cityCount = capture.Count;
            await PetWeatherService.FindCity(client, "北京");
            Verify(capture.Count == cityCount, "offline city reached network");
            await PetWeatherService.FindCity(client, "Synthetic City&tag=x");
            Verify(capture.Count == cityCount + 1 && capture.Method == "GET" && capture.Body.Length == 0 &&
                capture.Uri.Query == "?name=Synthetic%20City%26tag%3Dx&count=8&language=zh" &&
                capture.Headers.Trim() == "User-Agent: " + WeatherAgent, "city query field isolation");
            var old = new Snapshot(OutboundUse.Chat, Version, uri, "{}", null);
            await Denied(() => Dispatch(client, old, () => false, CancellationToken.None), capture, OutboundDenial.Denied);
            await Denied(() => Dispatch(client, old, () => { throw new FormatException(); }, CancellationToken.None), capture, OutboundDenial.CheckFailed);
            Invalidate();
            await Denied(() => Dispatch(client, old, () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            await Denied(() => Send(client, (OutboundUse)999, Version, uri, null, null, () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            var plainHttp = new Uri("http://localhost/v1/chat/completions");
            await Denied(() => Send(client, OutboundUse.Chat, Version, plainHttp,
                "{}", null, () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            await Denied(() => PetWeatherService.Forecast(client, 91, 0, Version), capture, OutboundDenial.Denied);
            client.DefaultRequestHeaders.Add("X-Test", "SENTINEL_HEADER");
            await Denied(() => PetWeatherService.Forecast(client, 1, 2, Version), capture, OutboundDenial.Denied);
            client.DefaultRequestHeaders.Clear();
            await Denied(() => Send(client, OutboundUse.City, Version, new Uri("https://invalid.example/v1/search?name=x&count=8&language=zh"),
                null, null, () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            var extra = new Uri("https://geocoding-api.open-meteo.com/v1/search?name=x&count=8&language=zh&unexpected=x");
            await Denied(() => Send(client, OutboundUse.City, Version, extra, null, null, () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            var ok = new Uri("https://geocoding-api.open-meteo.com/v1/search?name=x&count=8&language=zh");
            await Denied(() => Send(client, OutboundUse.City, Version, ok, null, "fake", () => true, CancellationToken.None), capture, OutboundDenial.Denied);
            int initial = capture.Count;
            capture.Status = n => HttpStatusCode.Redirect;
            try { await PetWeatherService.Forecast(client, 1, 2, Version); } catch (OutboundDenied) { }
            Verify(capture.Count == initial + 1, "redirect started a backup request");
            capture.Status = n => HttpStatusCode.ServiceUnavailable;
            initial = capture.Count;
            try { await PetWeatherService.Forecast(client, 1, 2, Version); } catch (HttpRequestException) { }
            Verify(capture.Count == initial + 2 && capture.Uri.Host == "api.met.no", "service failure did not take independent backup");
            initial = capture.Count;
            capture.Status = n => { Invalidate(); return HttpStatusCode.ServiceUnavailable; };
            try { await PetWeatherService.Forecast(client, 1, 2, Version); } catch (OutboundDenied) { }
            Verify(capture.Count == initial + 1 && LastUse == OutboundUse.Backup, "stale backup reached transport");
        }
        await TestRealHandler();
    }

    internal static void TestDiagnosticConfiguration()
    {
        string config = Path.GetTempFileName();
        AppDomain domain = null;
        try
        {
            File.WriteAllText(config, "<configuration><system.diagnostics><sources><source name='System.Net' switchValue='Verbose'/></sources></system.diagnostics></configuration>");
            var setup = new AppDomainSetup { ApplicationBase = AppDomain.CurrentDomain.BaseDirectory, ConfigurationFile = config };
            domain = AppDomain.CreateDomain("outbound-trace-test", null, setup);
            Verify(domain.ExecuteAssembly(typeof(OutboundPolicy).Assembly.Location, new[] { "--test-trace-denial" }) == 0,
                "configured network tracing must prevent dispatch");
        }
        finally { if (domain != null) AppDomain.Unload(domain); File.Delete(config); }
    }

    internal static async Task VerifyTraceDenial()
    {
        var probe = new Capture();
        using (var client = new HttpClient(probe))
            await Denied(() => City(client, Version, "synthetic"), probe, OutboundDenial.Denied);
    }

    private static async Task TestRealHandler()
    {
        var first = new TcpListener(IPAddress.Loopback, 0);
        var second = new TcpListener(IPAddress.Loopback, 0);
        first.Start(); second.Start();
        try
        {
            var uri = new Uri("http://127.0.0.1:" + ((IPEndPoint)first.LocalEndpoint).Port + "/test");
            string other = "http://127.0.0.1:" + ((IPEndPoint)second.LocalEndpoint).Port + "/other";
            using (var handler = Handler())
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) })
            {
                Verify(!handler.UseProxy && handler.Proxy == null && !handler.UseCookies && !handler.AllowAutoRedirect, "handler settings changed");
                foreach (HttpMethod method in new[] { HttpMethod.Get, HttpMethod.Post })
                    await VerifyRedirects(client, first, second, uri, other, method);
            }
        }
        finally { first.Stop(); second.Stop(); }
    }

    private static async Task VerifyRedirects(HttpClient client, TcpListener first, TcpListener second, Uri uri, string other, HttpMethod method)
    {
        foreach (int status in new[] { 301, 302, 303, 307, 308, 200 })
        {
            using (var request = new HttpRequestMessage(method, uri))
            {
                if (method == HttpMethod.Post) request.Content = new StringContent("synthetic");
                var responseTask = client.SendAsync(request);
                var accepted = first.AcceptTcpClientAsync();
                if (await Task.WhenAny(accepted, responseTask, Task.Delay(6000)) != accepted)
                    throw new InvalidOperationException("Loopback connection did not reach test listener: " + responseTask.Status);
                using (var connection = await accepted)
                using (var stream = connection.GetStream())
                using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                {
                    string line = await reader.ReadLineAsync();
                    Verify(line != null && line.StartsWith(method.Method + " /test ", StringComparison.Ordinal), "wrong request method or target");
                    bool expectContinue = false;
                    while (!String.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        Verify(!line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase), "cookie replayed");
                        expectContinue |= line.Equals("Expect: 100-continue", StringComparison.OrdinalIgnoreCase);
                    }
                    if (expectContinue)
                    {
                        byte[] interim = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                        await stream.WriteAsync(interim, 0, interim.Length);
                    }
                    if (method == HttpMethod.Post)
                    {
                        char[] body = new char["synthetic".Length];
                        Verify(await reader.ReadBlockAsync(body, 0, body.Length) == body.Length && new string(body) == "synthetic",
                            "wrong synthetic POST body");
                    }
                    var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + " Test\r\nLocation: " + other +
                        "\r\nSet-Cookie: probe=synthetic; Path=/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(bytes, 0, bytes.Length);
                }
                using (var response = await responseTask)
                    Verify((int)response.StatusCode == status && !second.Pending(), "redirect reached second target");
            }
        }
    }
}
