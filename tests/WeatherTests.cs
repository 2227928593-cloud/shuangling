using System;
using System.Linq;

internal static class WeatherTests
{
    private static void Check(bool passed, string name) { if (!passed) throw new Exception(name); }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--test-trace-denial"))
            {
                OutboundPolicy.VerifyTraceDenial().GetAwaiter().GetResult();
                return 0;
            }
            OutboundPolicy.TestDiagnosticConfiguration();
            OutboundPolicy.TestBoundary().GetAwaiter().GetResult();
            Console.WriteLine("PASS: outbound snapshots, fail-closed transport, weather fallback, real redirects and cookies");
            var db = ChinaWeatherDirectory.Mainland;
            Check(db.Count >= 4000 && db.Regions == 31, "mainland index coverage");
            Check(db.Search("深圳").First().Region == "广东" && db.Search("广东深圳").First().Name == "深圳市", "simplified search and province prefix");
            Check(db.Search("Shen Zhen").First().Region == "广东", "pinyin");
            Check(db.Search("四川省绵阳").First().Name.Contains("绵阳"), "province with suffix");
            Check(db.Search("沪").First().Region == "上海" && db.Search("喀什").First().Region == "新疆", "municipal aliases and western cities");
            Check(db.Search("大理").Any(p => p.Region == "云南"), "place matches carry provinces");
            Check(db.Search("ThisPlaceDoesNotExist").Count == 0, "unknown place should allow remote search");
            var current = PetWeatherService.ReadOpenMeteo("{\"current\":{\"weather_code\":61,\"temperature_2m\":20.5}}");
            Check(current.Code == 61 && current.Temperature == 20.5 && !current.FromBackup, "primary forecast");
            var fallback = PetWeatherService.ReadBackup("{\"properties\":{\"timeseries\":[{\"data\":{\"instant\":{\"details\":{\"air_temperature\":1.5}},\"next_1_hours\":{\"summary\":{\"symbol_code\":\"snowshowers_day\"}}}}]}}");
            Check(fallback.FromBackup && fallback.Code == 71 && fallback.Temperature == 1.5, "backup forecast and snow mapping");
            if (args.Contains("--live"))
            {
                foreach (string city in new[] { "北京", "深圳", "喀什" })
                {
                    var p = db.Search(city).First();
                    var data = PetWeatherService.Forecast(p.Latitude, p.Longitude).GetAwaiter().GetResult();
                    Check(data.Temperature > -100 && data.Temperature < 100, "live Windows weather for " + city);
                }
                Console.WriteLine("PASS: live .NET Framework weather for Beijing, Shenzhen and Kashgar");
            }
            Console.WriteLine("PASS: " + db.Count + " offline mainland places across " + db.Regions + " regions; name and alias searches and weather parsers");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
