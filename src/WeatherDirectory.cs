using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class WeatherPlace
{
    public readonly string Name, Region;
    public readonly double Latitude, Longitude;
    public readonly int Rank;
    public readonly string[] Aliases;

    public WeatherPlace(string name, string region, double latitude, double longitude, int rank = 0, string[] aliases = null)
    {
        Name = name; Region = region; Latitude = latitude; Longitude = longitude; Rank = rank;
        Aliases = aliases ?? new string[0];
    }

    public override string ToString() { return Name == Region || String.IsNullOrEmpty(Region) ? Name : Name + " · " + Region; }
}

internal sealed class ChinaWeatherDirectory
{
    private readonly List<WeatherPlace> entries;
    private static readonly Lazy<ChinaWeatherDirectory> Embedded = new Lazy<ChinaWeatherDirectory>(Load);
    public int Count { get { return entries.Count; } }
    public int Regions { get { return entries.Select(x => x.Region).Distinct().Count(); } }
    public static ChinaWeatherDirectory Mainland { get { return Embedded.Value; } }

    private ChinaWeatherDirectory(List<WeatherPlace> entries) { this.entries = entries; }

    private static ChinaWeatherDirectory Load()
    {
        var cityStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ChinaCities.tsv");
        if (cityStream == null) return new ChinaWeatherDirectory(new List<WeatherPlace>());
        var places = new List<WeatherPlace>();
        using (var reader = new StreamReader(cityStream, Encoding.UTF8))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string[] row = line.Split('\t');
                double lat, lon;
                int rank;
                if (row.Length >= 6 && Double.TryParse(row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out lat)
                    && Double.TryParse(row[3], NumberStyles.Float, CultureInfo.InvariantCulture, out lon)
                    && Int32.TryParse(row[4], out rank))
                    places.Add(new WeatherPlace(row[0], row[1], lat, lon, rank, row[5].Split(',')));
            }
        }
        return new ChinaWeatherDirectory(places);
    }

    public List<WeatherPlace> Search(string input)
    {
        string key = Normalize(input);
        if (key == "京") key = "北京";
        else if (key == "沪") key = "上海";
        else if (key == "津") key = "天津";
        else if (key == "渝") key = "重庆";
        if (key.Length < 2) return new List<WeatherPlace>();
        return entries.Select(p => new { Place = p, Score = Score(p, key) })
            .Where(x => x.Score > 0).OrderByDescending(x => x.Score).ThenByDescending(x => x.Place.Rank)
            .Take(12).Select(x => x.Place).ToList();
    }

    private static int Score(WeatherPlace place, string key)
    {
        string name = Normalize(place.Name);
        string shortName = TrimSuffix(name);
        string region = Normalize(place.Region);
        string cityKey = key;
        if (key.StartsWith(region, StringComparison.Ordinal) && key.Length > region.Length)
            cityKey = key.Substring(region.Length).TrimStart('省');
        if (name == key || shortName == key || name == cityKey || shortName == cityKey) return 100;
        if (name.StartsWith(cityKey, StringComparison.Ordinal) && cityKey.Length >= 2) return 65;
        foreach (string alias in place.Aliases)
        {
            string normalized = Normalize(alias);
            if (normalized == cityKey) return 88;
            if (normalized.StartsWith(cityKey, StringComparison.Ordinal) && cityKey.Length >= 3) return 52;
        }
        return region == key ? 42 : 0;
    }

    private static string TrimSuffix(string text)
    {
        return text.Length > 2 && "市县区旗".IndexOf(text[text.Length - 1]) >= 0
            ? text.Substring(0, text.Length - 1) : text;
    }

    private static string Normalize(string value)
    {
        return new String((value ?? "").Trim().ToLowerInvariant().Where(c => !Char.IsWhiteSpace(c) && c != '-' && c != '·').ToArray());
    }
}

internal sealed class WeatherSnapshot
{
    public int Code;
    public double Temperature;
    public bool FromBackup;
}

internal static class PetWeatherService
{
    private static readonly HttpClient ActiveClient = MakeClient();

    private static HttpClient MakeClient()
    {
        // Preserve OS defaults on current Windows, and enable TLS 1.2 for older .NET Framework defaults.
        if ((int)ServicePointManager.SecurityProtocol != 0)
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(7), MaxResponseContentBufferSize = 1048576 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ShuanglingDeskPet/1.0 (https://github.com/2227928593-cloud/shuangling)");
        return client;
    }

    private static Dictionary<string, object> Parse(string value)
    {
        return new JavaScriptSerializer().DeserializeObject(value) as Dictionary<string, object>;
    }

    public static async Task<List<WeatherPlace>> FindCity(string input)
    {
        var local = ChinaWeatherDirectory.Mainland.Search(input);
        if (local.Count != 0) return local;
        string address = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(input) + "&count=8&language=zh";
        var parsed = Parse(await ActiveClient.GetStringAsync(address).ConfigureAwait(false));
        object result;
        if (parsed == null || !parsed.TryGetValue("results", out result)) return new List<WeatherPlace>();
        return ((IEnumerable)result).OfType<Dictionary<string, object>>()
            .Where(p => p.ContainsKey("latitude") && p.ContainsKey("longitude") && p.ContainsKey("name"))
            .Select(p => new WeatherPlace(Value(p, "name"), String.Join(" · ", new[] { Value(p, "admin1"), Value(p, "country") }
                .Where(x => x.Length > 0).Distinct()), Number(p["latitude"]), Number(p["longitude"]))).ToList();
    }

    public static async Task<WeatherSnapshot> Forecast(double latitude, double longitude)
    {
        string primary = String.Format(CultureInfo.InvariantCulture,
            "https://api.open-meteo.com/v1/forecast?latitude={0:0.####}&longitude={1:0.####}&current=temperature_2m,weather_code", latitude, longitude);
        try { return ReadOpenMeteo(await ActiveClient.GetStringAsync(primary).ConfigureAwait(false)); }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine("Open-Meteo: " + error.GetType().Name); }
        string backup = String.Format(CultureInfo.InvariantCulture,
            "https://api.met.no/weatherapi/locationforecast/2.0/compact?lat={0:0.####}&lon={1:0.####}", latitude, longitude);
        return ReadBackup(await ActiveClient.GetStringAsync(backup).ConfigureAwait(false));
    }

    internal static WeatherSnapshot ReadOpenMeteo(string raw)
    {
        var current = Object(Parse(raw), "current");
        return new WeatherSnapshot { Code = Convert.ToInt32(current["weather_code"]), Temperature = Number(current["temperature_2m"]) };
    }

    internal static WeatherSnapshot ReadBackup(string raw)
    {
        var properties = Object(Parse(raw), "properties");
        var series = ((IEnumerable)properties["timeseries"]).OfType<Dictionary<string, object>>();
        var detail = Object(series.First(), "data");
        var numbers = Object(Object(detail, "instant"), "details");
        string symbol = "";
        foreach (string period in new[] { "next_1_hours", "next_6_hours", "next_12_hours" })
        {
            if (!detail.ContainsKey(period)) continue;
            symbol = Value(Object(Object(detail, period), "summary"), "symbol_code");
            if (symbol.Length > 0) break;
        }
        int code = symbol.Contains("snow") || symbol.Contains("sleet") ? 71 : symbol.Contains("rain") ? 61 : 0;
        return new WeatherSnapshot { Temperature = Number(numbers["air_temperature"]), Code = code, FromBackup = true };
    }

    private static Dictionary<string, object> Object(Dictionary<string, object> value, string key)
    { return (Dictionary<string, object>)value[key]; }

    private static double Number(object value) { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }

    private static string Value(Dictionary<string, object> source, string key)
    {
        object value;
        return source.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
    }
}
