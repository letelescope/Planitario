using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Planitario.Services {

    /// <summary>Prévision astronomique 7Timer! pour un créneau de 3 h.</summary>
    public sealed class SeeingPoint {
        public DateTime Utc;          // milieu du créneau
        public int Seeing;            // classe 1 (< 0,5″) à 8 (> 2,5″), 0 = inconnue
        public int Transparency;      // classe 1 (< 0,3 mag/masse d'air, excellente) à 8 (> 1), 0 = inconnue
    }

    public sealed class SeeingForecast {
        public DateTime FetchedUtc;
        public double Latitude, Longitude;
        public List<SeeingPoint> Points = new List<SeeingPoint>();

        /// <summary>Créneau 7Timer! le plus proche (à 1 h 30 près), ou null.</summary>
        public SeeingPoint At(DateTime utc) {
            SeeingPoint best = null;
            double bestDt = double.MaxValue;
            foreach (var p in Points) {
                double dt = Math.Abs((p.Utc - utc).TotalMinutes);
                if (dt < bestDt) { bestDt = dt; best = p; }
            }
            return bestDt <= 90 ? best : null;
        }
    }

    /// <summary>
    /// Seeing et transparence du produit ASTRO de 7Timer! (gratuit, sans clé ; modèle GFS, pas de 3 h sur 72 h).
    /// La dernière réponse est gardée sur le disque, comme la prévision Open-Meteo.
    /// </summary>
    public static class SeeingService {

        /// <summary>Seeing représentatif de chaque classe (secondes d'arc), pour l'affichage.</summary>
        public static readonly string[] SeeingLabels = { "", "<0,5″", "0,6″", "0,9″", "1,1″", "1,4″", "1,8″", "2,2″", ">2,5″" };

        /// <summary>Transparence représentative de chaque classe (magnitude par masse d'air ; plus petit = meilleur).</summary>
        public static readonly string[] TransparencyLabels = { "", "<0,3", "0,35", "0,45", "0,55", "0,65", "0,8", "0,9", ">1" };

        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient() {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Planitario-NINA-plugin");
            return c;
        }

        private static string CachePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario", "seeing.json");

        public static async Task<SeeingForecast> FetchAsync(double lat, double lon, CancellationToken token) {
            var inv = CultureInfo.InvariantCulture;
            string url = $"https://www.7timer.info/bin/api.pl?lon={lon.ToString("0.###", inv)}&lat={lat.ToString("0.###", inv)}&product=astro&output=json";
            string body;
            try {
                body = await http.GetStringAsync(url, token).ConfigureAwait(false);
            } catch (HttpRequestException) {
                // Certains réseaux refusent le https de 7Timer! : nouvel essai en http
                body = await http.GetStringAsync(url.Replace("https://", "http://"), token).ConfigureAwait(false);
            }
            var fc = Parse(body, DateTime.UtcNow, lat, lon);
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                File.WriteAllText(CachePath, JsonSerializer.Serialize(new {
                    fetchedUtc = fc.FetchedUtc.ToString("o", inv), latitude = lat, longitude = lon, response = body
                }));
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache 7Timer! non enregistré ({ex.Message})");
            }
            return fc;
        }

        public static SeeingForecast LoadCache() {
            try {
                if (!File.Exists(CachePath)) return null;
                using (var doc = JsonDocument.Parse(File.ReadAllText(CachePath))) {
                    var r = doc.RootElement;
                    var fetched = DateTime.Parse(r.GetProperty("fetchedUtc").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
                    return Parse(r.GetProperty("response").GetString(), fetched, r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
                }
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache 7Timer! illisible ({ex.Message})");
                return null;
            }
        }

        private static SeeingForecast Parse(string body, DateTime fetchedUtc, double lat, double lon) {
            var fc = new SeeingForecast { FetchedUtc = fetchedUtc, Latitude = lat, Longitude = lon };
            using (var doc = JsonDocument.Parse(body)) {
                var root = doc.RootElement;
                // « init » : date de la prévision, AAAAMMJJHH en temps universel
                string init = root.GetProperty("init").GetString();
                var t0 = DateTime.ParseExact(init, "yyyyMMddHH", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
                foreach (var p in root.GetProperty("dataseries").EnumerateArray()) {
                    int Get(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                    int seeing = Get("seeing"), transp = Get("transparency");
                    fc.Points.Add(new SeeingPoint {
                        Utc = t0.AddHours(Get("timepoint")),
                        Seeing = seeing >= 1 && seeing <= 8 ? seeing : 0,
                        Transparency = transp >= 1 && transp <= 8 ? transp : 0
                    });
                }
            }
            return fc;
        }
    }
}
