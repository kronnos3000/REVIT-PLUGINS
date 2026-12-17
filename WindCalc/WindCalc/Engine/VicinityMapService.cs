using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace WindCalc.Engine
{
    /// <summary>
    /// Geocodes a project address and downloads a clean Google road map of it
    /// (Google Maps Geocoding + Static Maps APIs).
    ///
    /// Map standard (Construction Corps cover sheet):
    ///   - zoom 17: the first zoom level at which every house footprint is drawn
    ///   - 640x315 at scale 2 (1280x630 px) = 5.75" x 2.83" when placed at 5.75" wide
    ///   - business / place pins and transit hidden; parks and water kept
    ///   - red pin on the property, property centered
    ///   - Google logo and "Map data" credit stay on the image (required by Google's terms)
    ///
    /// The API key is read from %APPDATA%\CCorp\RevitBridge\gmaps.key (one line, key only).
    /// </summary>
    public static class VicinityMapService
    {
        public const int    Zoom        = 17;
        public const int    PixelWidth  = 640;
        public const int    PixelHeight = 315;
        public const double PrintWidthInches = 5.75;

        private static readonly string[] Styles =
        {
            "feature:poi|visibility:off",
            "feature:poi.park|element:geometry|visibility:on",
            "feature:transit|visibility:off",
        };

        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        static VicinityMapService()
        {
            // .NET Framework 4.8 does not always default to TLS 1.2.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static string AppDataFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                         "CCorp", "RevitBridge");

        public static string KeyFilePath => Path.Combine(AppDataFolder, "gmaps.key");

        public static string ReadApiKey()
        {
            // Notepad likes to save "gmaps.key" as "gmaps.key.txt" — accept either.
            foreach (var p in new[] { KeyFilePath, KeyFilePath + ".txt" })
            {
                if (!File.Exists(p)) continue;
                var key = File.ReadAllText(p).Trim();
                if (key.Length >= 20) return key;
            }
            throw new InvalidOperationException(
                "Google Maps API key not found.\n\nSave the key (one line, nothing else) to:\n" + KeyFilePath);
        }

        public class GeocodeResult
        {
            public double Lat;
            public double Lng;
            public string FormattedAddress;
            public string LocationType; // ROOFTOP, RANGE_INTERPOLATED, GEOMETRIC_CENTER, APPROXIMATE
        }

        public static async Task<GeocodeResult> GeocodeAsync(string address, string key)
        {
            string url = "https://maps.googleapis.com/maps/api/geocode/json?address=" +
                         Uri.EscapeDataString(address) + "&key=" + key;
            string json = await _http.GetStringAsync(url).ConfigureAwait(false);
            var root = JObject.Parse(json);
            string status = root["status"]?.Value<string>() ?? "";
            if (status != "OK")
            {
                string msg = root["error_message"]?.Value<string>();
                throw new InvalidOperationException(
                    "Google could not find the address \"" + address + "\" (" + status + ")" +
                    (string.IsNullOrEmpty(msg) ? "." : ": " + msg));
            }
            var first = root["results"][0];
            return new GeocodeResult
            {
                Lat = first["geometry"]["location"]["lat"].Value<double>(),
                Lng = first["geometry"]["location"]["lng"].Value<double>(),
                FormattedAddress = first["formatted_address"]?.Value<string>() ?? address,
                LocationType = first["geometry"]["location_type"]?.Value<string>() ?? "",
            };
        }

        public static string BuildStaticMapUrl(double lat, double lng, string key)
        {
            string ll = lat.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "," +
                        lng.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            return "https://maps.googleapis.com/maps/api/staticmap" +
                   "?center=" + ll +
                   "&zoom=" + Zoom +
                   "&size=" + PixelWidth + "x" + PixelHeight +
                   "&scale=2&maptype=roadmap&format=png" +
                   string.Concat(Styles.Select(s => "&style=" + Uri.EscapeDataString(s))) +
                   "&markers=" + Uri.EscapeDataString("color:red|" + ll) +
                   "&key=" + key;
        }

        /// <summary>Downloads the map PNG to <paramref name="outPath"/>.</summary>
        public static async Task DownloadMapAsync(double lat, double lng, string key, string outPath)
        {
            var resp = await _http.GetAsync(BuildStaticMapUrl(lat, lng, key)).ConfigureAwait(false);
            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            string media = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!resp.IsSuccessStatusCode || !media.StartsWith("image", StringComparison.OrdinalIgnoreCase))
            {
                string body = System.Text.Encoding.UTF8.GetString(bytes).Replace(key, "<key>");
                throw new InvalidOperationException(
                    "Google Static Maps request failed (" + (int)resp.StatusCode + "): " + body);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            File.WriteAllBytes(outPath, bytes);
        }
    }
}
