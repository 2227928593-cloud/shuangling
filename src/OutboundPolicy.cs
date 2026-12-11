using System;
using System.Globalization;
using System.Reflection;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal enum OutboundUse { Tool, Chat, Proactive, Preview, Generate, City, Forecast, Backup, DesktopVision, AgentLoop }
internal enum OutboundDenial { Denied, CheckFailed }
internal sealed class OutboundDenied : Exception
{
    public OutboundDenied() : base("本地数据政策已阻止请求。") { }
}

internal static partial class OutboundPolicy
{
    internal const string WeatherAgent = "ShuanglingDeskPet/1.0 (https://github.com/2227928593-cloud/shuangling)";
    private static readonly object gate = new object();
    private static long generation;
    internal static long Version { get { lock (gate) return generation; } }
    internal static void Invalidate() { lock (gate) generation++; }
    internal static OutboundUse? LastUse { get; private set; }
    internal static OutboundDenial? LastDenial { get; private set; }

    internal static OutboundDenied Reject(OutboundUse use, OutboundDenial reason = OutboundDenial.Denied)
    {
        lock (gate) { LastUse = Enum.IsDefined(typeof(OutboundUse), use) ? (OutboundUse?)use : null; LastDenial = reason; }
        return new OutboundDenied();
    }

    internal static HttpClientHandler Handler()
    {
        return new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, Proxy = null,
            UseDefaultCredentials = false, PreAuthenticate = false };
    }

    // On the Windows .NET Framework transport this flag covers System.Net's configured
    // network trace sources, including header and wire dumps. Unknown runtimes fail closed.
    private static readonly Lazy<PropertyInfo> networkTrace = new Lazy<PropertyInfo>(() =>
        typeof(HttpWebRequest).Assembly.GetType("System.Net.Logging", true)
            .GetProperty("On", BindingFlags.NonPublic | BindingFlags.Static));

    private static bool ValidWeatherQuery(OutboundUse use, Uri target)
    {
        string[] parts = target.Query.TrimStart('?').Split('&');
        if (use == OutboundUse.City)
            return parts.Length == 3 && parts[0].StartsWith("name=", StringComparison.Ordinal) &&
                Uri.UnescapeDataString(parts[0].Substring(5)).Length >= 1 &&
                Uri.UnescapeDataString(parts[0].Substring(5)).Length <= 80 && parts[1] == "count=8" && parts[2] == "language=zh";
        bool main = use == OutboundUse.Forecast;
        if (parts.Length != (main ? 3 : 2) || (main && parts[2] != "current=temperature_2m,weather_code")) return false;
        return Coordinate(parts[0], main ? "latitude=" : "lat=", 90) && Coordinate(parts[1], main ? "longitude=" : "lon=", 180);
    }

    private static bool Coordinate(string part, string prefix, int limit)
    {
        if (!part.StartsWith(prefix, StringComparison.Ordinal)) return false;
        string value = part.Substring(prefix.Length);
        double number;
        return Double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out number) && Math.Abs(number) <= limit &&
            number.ToString("0.####", CultureInfo.InvariantCulture) == value;
    }

    internal static Task<string> City(HttpClient client, long version, string input)
    {
        if (String.IsNullOrWhiteSpace(input) || input.Length > 80) throw Reject(OutboundUse.City);
        var uri = new Uri("https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(input) + "&count=8&language=zh");
        return Send(client, OutboundUse.City, version, uri, null, null, () => true, CancellationToken.None);
    }

    internal static Task<string> Weather(HttpClient client, long version, double latitude, double longitude, bool backup)
    {
        var use = backup ? OutboundUse.Backup : OutboundUse.Forecast;
        if (!(latitude >= -90 && latitude <= 90 && longitude >= -180 && longitude <= 180)) throw Reject(use);
        string format = backup ? "https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={0:0.####}&lon={1:0.####}" :
            "https://api.open-meteo.com/v1/forecast?latitude={0:0.####}&longitude={1:0.####}&current=temperature_2m,weather_code";
        return Send(client, use, version, new Uri(String.Format(CultureInfo.InvariantCulture, format, latitude, longitude)),
            null, null, () => true, CancellationToken.None);
    }

    private sealed class Snapshot
    {
        internal readonly OutboundUse Use;
        internal readonly long Version;
        internal readonly Uri Target;
        internal readonly HttpMethod Method;
        internal readonly string Json, Credential, UserAgent;

        internal Snapshot(OutboundUse use, long version, Uri target, string json, string credential)
        {
            Use = use; Version = version; Target = target; Json = json; Credential = credential;
            bool model = use == OutboundUse.Tool || use == OutboundUse.Chat || use == OutboundUse.Proactive ||
                use == OutboundUse.Preview || use == OutboundUse.Generate || use == OutboundUse.DesktopVision || use == OutboundUse.AgentLoop;
            Method = model ? HttpMethod.Post : HttpMethod.Get;
            UserAgent = model ? null : WeatherAgent;
        }

        internal HttpRequestMessage Materialize()
        {
            var request = new HttpRequestMessage(Method, Target);
            if (Json != null) request.Content = new StringContent(Json, Encoding.UTF8, "application/json");
            if (Credential != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Credential);
            if (UserAgent != null) request.Headers.UserAgent.ParseAdd(UserAgent);
            return request;
        }
    }

    private static Task<string> Send(HttpClient client, OutboundUse use, long version, Uri target,
        string json, string credential, Func<bool> current, CancellationToken cancel)
    {
        return Dispatch(client, new Snapshot(use, version, target, json, credential), current, cancel);
    }

    // Implemented only in the deterministic test assembly. Compiles away in the desktop app.
    static partial void BeforeDispatch(OutboundUse use);

    private static async Task<string> Dispatch(HttpClient client, Snapshot snapshot, Func<bool> current, CancellationToken cancel)
    {
        var use = snapshot.Use;
        var target = snapshot.Target;
        BeforeDispatch(use);
        HttpRequestMessage message = null;
        try
        {
            Task<HttpResponseMessage> sending;
            lock (gate)
            {
                try
                {
                    if ((bool)networkTrace.Value.GetValue(null, null) || snapshot.Version != generation || !current() || !Enum.IsDefined(typeof(OutboundUse), use) ||
                        client.DefaultRequestHeaders.Any() || target.UserInfo.Length != 0 || target.Fragment.Length != 0)
                        throw Reject(use);
                    if (snapshot.Method == HttpMethod.Post)
                    {
                        if (snapshot.Json == null || target.Query.Length != 0 || target.Scheme != Uri.UriSchemeHttps ||
                            !target.AbsolutePath.TrimEnd('/').EndsWith("/chat/completions", StringComparison.Ordinal))
                            throw Reject(use);
                    }
                    else
                    {
                        if (!ValidWeatherQuery(use, target) || snapshot.Json != null || snapshot.Credential != null || target.Scheme != "https" || !target.IsDefaultPort ||
                            target.GetLeftPart(UriPartial.Path) != (use == OutboundUse.City ? "https://geocoding-api.open-meteo.com/v1/search" :
                            use == OutboundUse.Forecast ? "https://api.open-meteo.com/v1/forecast" : "https://api.met.no/weatherapi/locationforecast/2.0/compact"))
                            throw Reject(use);
                    }
                    message = snapshot.Materialize();
                }
                catch (OutboundDenied) { throw; }
                catch (Exception) { throw Reject(use, OutboundDenial.CheckFailed); }
                if (snapshot.Version != generation) throw Reject(use);
                cancel.ThrowIfCancellationRequested();
                sending = client.SendAsync(message, cancel);
            }
            using (var response = await sending.ConfigureAwait(false))
            {
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400) throw Reject(use);
                if (!response.IsSuccessStatusCode) throw new HttpRequestException("HTTP service failure");
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }
        finally { if (message != null) message.Dispose(); }
    }
}
