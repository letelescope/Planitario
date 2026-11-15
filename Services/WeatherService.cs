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

    /// <summary>Une heure de prévision (valeurs NaN quand le modèle ne fournit pas la variable).</summary>
    public sealed class WeatherHour {
        public DateTime Utc;
        public double CloudTotal, CloudLow, CloudMid, CloudHigh;   // %
        public double Temperature, DewPoint, Humidity;             // °C, °C, %
        public double Wind, Gust;                                  // km/h
        public double PrecipProbability;                           // % (non fourni par tous les modèles)
        public double Precipitation;                               // mm sur l'heure
        public string Source;                                      // modèle ayant fourni cette heure

        /// <summary>Plus forte des valeurs de nuages (total et couches) : sert à juger une heure « dégagée ».</summary>
        public double CloudMax {
            get {
                double m = double.NaN;
                foreach (var v in new[] { CloudTotal, CloudLow, CloudMid, CloudHigh })
                    if (!double.IsNaN(v) && (double.IsNaN(m) || v > m)) m = v;
                return m;
            }
        }

        /// <summary>
        /// Total incompatible avec les couches : il devrait être au moins égal à la plus forte couche
        /// et au plus égal à leur somme (marge de 10 %).
        /// </summary>
        public bool CloudInconsistent {
            get {
                if (double.IsNaN(CloudTotal) || double.IsNaN(CloudLow) || double.IsNaN(CloudMid) || double.IsNaN(CloudHigh)) return false;
                double max = Math.Max(CloudLow, Math.Max(CloudMid, CloudHigh));
                double sum = Math.Min(100, CloudLow + CloudMid + CloudHigh);
                return CloudTotal < max - 10 || CloudTotal > sum + 10;
            }
        }

        /// <summary>Écart température – point de rosée (°C) : sous 2 à 3 °C, risque de buée.</summary>
        public double DewSpread => Temperature - DewPoint;
    }

    /// <summary>Prévision horaire pour un lieu, telle que reçue d'Open-Meteo.</summary>
    public sealed class WeatherForecast {
        public DateTime FetchedUtc;
        public double Latitude, Longitude;
        public string Model;
        public List<WeatherHour> Hours = new List<WeatherHour>();

        /// <summary>Heure de prévision contenant l'instant donné (null hors de la période couverte).</summary>
        public WeatherHour At(DateTime utc) {
            foreach (var h in Hours) if (utc >= h.Utc && utc < h.Utc.AddHours(1)) return h;
            return null;
        }

        public bool Covers(DateTime fromUtc, DateTime toUtc) =>
            Hours.Count > 0 && Hours[0].Utc <= fromUtc && Hours[Hours.Count - 1].Utc.AddHours(1) >= toUtc;
    }

    /// <summary>
    /// Prévisions météo d'Open-Meteo (gratuit pour un usage non commercial, sans clé, données CC BY 4.0).
    /// La dernière réponse est gardée sur le disque : sur le terrain, sans internet, on consulte la prévision
    /// récupérée avant de partir.
    /// </summary>
    public static class WeatherService {

        /// <summary>
        /// Modèles proposés : identifiant Planitario, libellé, modèles Open-Meteo par ordre de priorité.
        /// Pour Météo-France, on ne prend pas la combinaison « meteofrance_seamless » : elle mélange la couverture
        /// totale d'AROME et des couches d'une autre source (total à 100 % avec trois couches à 0 %).
        /// On demande AROME et ARPEGE séparément et chaque heure vient entièrement d'un seul modèle.
        /// </summary>
        public static readonly (string id, string label, string[] models)[] Models = {
            ("best_match", "Automatique (meilleur modèle)", new string[0]),
            ("meteofrance", "Météo-France (AROME, puis ARPEGE)", new[] { "meteofrance_arome_france", "meteofrance_arpege_europe" }),
            ("icon_seamless", "DWD ICON", new[] { "icon_seamless" }),
            ("ecmwf_ifs025", "ECMWF IFS", new[] { "ecmwf_ifs025" }),
            ("gfs_seamless", "NOAA GFS", new[] { "gfs_seamless" }),
        };

        private static string[] ModelList(string id) {
            foreach (var m in Models) if (m.id == id) return m.models;
            return string.IsNullOrEmpty(id) || id == "best_match" ? new string[0] : new[] { id };
        }

        private static readonly Dictionary<string, string> ShortNames = new Dictionary<string, string> {
            { "meteofrance_arome_france", "AROME" }, { "meteofrance_arpege_europe", "ARPEGE" },
            { "icon_seamless", "ICON" }, { "ecmwf_ifs025", "ECMWF" }, { "gfs_seamless", "GFS" }
        };

        private const string Variables =
            "cloud_cover,cloud_cover_low,cloud_cover_mid,cloud_cover_high,temperature_2m,dew_point_2m," +
            "relative_humidity_2m,wind_speed_10m,wind_gusts_10m,precipitation_probability,precipitation";

        private static readonly HttpClient http = CreateClient();

        private static HttpClient CreateClient() {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Planitario-NINA-plugin");
            return c;
        }

        private static string CacheFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario");

        private static string CachePath => Path.Combine(CacheFolder, "meteo.json");

        /// <summary>Télécharge la prévision (4 jours) pour le lieu et le modèle, puis la met en cache.</summary>
        public static async Task<WeatherForecast> FetchAsync(double lat, double lon, string model, CancellationToken token, bool saveCache = true) {
            var inv = CultureInfo.InvariantCulture;
            string url = "https://api.open-meteo.com/v1/forecast" +
                         $"?latitude={lat.ToString("0.####", inv)}&longitude={lon.ToString("0.####", inv)}" +
                         $"&hourly={Variables}&timezone=GMT&timeformat=unixtime&forecast_days=4" +
                         (ModelList(model).Length == 0 ? string.Empty : "&models=" + string.Join(",", ModelList(model)));
            Logger.Debug($"Planitario : météo, requête {url}");
            using (var resp = await http.GetAsync(url, token).ConfigureAwait(false)) {
                string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) {
                    string reason = TryReadError(body) ?? resp.ReasonPhrase;
                    throw new InvalidOperationException($"Open-Meteo a répondu {(int)resp.StatusCode} : {reason}");
                }
                var fc = Parse(body, DateTime.UtcNow, lat, lon, model);
                if (saveCache) SaveCache(body, fc);
                return fc;
            }
        }

        /// <summary>Dernière prévision enregistrée (null s'il n'y en a pas ou si le fichier est illisible).</summary>
        public static WeatherForecast LoadCache() {
            try {
                if (!File.Exists(CachePath)) return null;
                using (var doc = JsonDocument.Parse(File.ReadAllText(CachePath))) {
                    var r = doc.RootElement;
                    var fetched = DateTime.SpecifyKind(DateTime.Parse(r.GetProperty("fetchedUtc").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), DateTimeKind.Utc);
                    return Parse(r.GetProperty("response").GetRawText(), fetched,
                                 r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble(),
                                 r.GetProperty("model").GetString());
                }
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache météo illisible ({ex.Message})");
                return null;
            }
        }

        private static void SaveCache(string body, WeatherForecast fc) {
            try {
                Directory.CreateDirectory(CacheFolder);
                using (var doc = JsonDocument.Parse(body))
                using (var fs = File.Create(CachePath))
                using (var w = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = false })) {
                    w.WriteStartObject();
                    w.WriteString("fetchedUtc", fc.FetchedUtc.ToString("o", CultureInfo.InvariantCulture));
                    w.WriteNumber("latitude", fc.Latitude);
                    w.WriteNumber("longitude", fc.Longitude);
                    w.WriteString("model", fc.Model ?? "best_match");
                    w.WritePropertyName("response");
                    doc.RootElement.WriteTo(w);
                    w.WriteEndObject();
                }
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache météo non enregistré ({ex.Message})");
            }
        }

        private static string TryReadError(string body) {
            try {
                using (var doc = JsonDocument.Parse(body))
                    return doc.RootElement.TryGetProperty("reason", out var r) ? r.GetString() : null;
            } catch { return null; }
        }

        private static WeatherForecast Parse(string body, DateTime fetchedUtc, double lat, double lon, string model) {
            var fc = new WeatherForecast { FetchedUtc = fetchedUtc, Latitude = lat, Longitude = lon, Model = model ?? "best_match" };
            var models = ModelList(fc.Model);
            using (var doc = JsonDocument.Parse(body)) {
                var hourly = doc.RootElement.GetProperty("hourly");
                var time = hourly.GetProperty("time");
                int n = time.GetArrayLength();
                double[] Get(string name) {
                    var a = new double[n];
                    for (int i = 0; i < n; i++) a[i] = double.NaN;
                    if (hourly.TryGetProperty(name, out var arr) && arr.ValueKind == JsonValueKind.Array) {
                        int i = 0;
                        foreach (var v in arr.EnumerateArray()) {
                            if (i >= n) break;
                            if (v.ValueKind == JsonValueKind.Number) a[i] = v.GetDouble();
                            i++;
                        }
                    }
                    return a;
                }

                // Plusieurs modèles : les variables portent le suffixe « _modèle ». Un seul (ou automatique) : pas de suffixe.
                var suffixes = models.Length > 1 ? Array.ConvertAll(models, m => "_" + m) : new[] { string.Empty };
                var sets = new List<Dictionary<string, double[]>>();
                foreach (var suf in suffixes) {
                    var d = new Dictionary<string, double[]>();
                    foreach (var v in Variables.Split(',')) d[v] = Get(v + suf);
                    sets.Add(d);
                }

                var times = new List<DateTime>();
                foreach (var t in time.EnumerateArray()) times.Add(DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()).UtcDateTime);

                for (int k = 0; k < n; k++) {
                    // Premier modèle (par priorité) qui fournit la couverture totale pour cette heure
                    int src = 0;
                    for (int j = 0; j < sets.Count; j++) {
                        if (!double.IsNaN(sets[j]["cloud_cover"][k])) { src = j; break; }
                    }
                    var d = sets[src];
                    fc.Hours.Add(new WeatherHour {
                        Utc = times[k],
                        CloudTotal = d["cloud_cover"][k], CloudLow = d["cloud_cover_low"][k], CloudMid = d["cloud_cover_mid"][k], CloudHigh = d["cloud_cover_high"][k],
                        Temperature = d["temperature_2m"][k], DewPoint = d["dew_point_2m"][k], Humidity = d["relative_humidity_2m"][k],
                        Wind = d["wind_speed_10m"][k], Gust = d["wind_gusts_10m"][k],
                        PrecipProbability = d["precipitation_probability"][k], Precipitation = d["precipitation"][k],
                        Source = models.Length == 0 ? null : (ShortNames.TryGetValue(models[src], out var sn) ? sn : models[src])
                    });
                }
            }
            return fc;
        }

        /// <summary>
        /// Pluie prévue entre deux instants (la nuit à venir) : une heure compte si elle annonce au moins 0,2 mm
        /// ou une probabilité de 50 % ou plus. Prévision enregistrée si elle convient (même lieu, moins de 3 h,
        /// couvre la période), sinon téléchargement rapide (modèle automatique). Renvoie null si la prévision
        /// est indisponible (sans internet par exemple) : on ne bloque alors rien.
        /// </summary>
        public static async Task<(bool rain, string details)?> RainBetweenAsync(double lat, double lon, DateTime fromUtc, DateTime toUtc) {
            WeatherForecast fc = LoadCache();
            bool ok = fc != null && Math.Abs(fc.Latitude - lat) < 0.02 && Math.Abs(fc.Longitude - lon) < 0.02
                      && (DateTime.UtcNow - fc.FetchedUtc).TotalHours < 3 && fc.Covers(fromUtc, toUtc);
            if (!ok) {
                try {
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
                        fc = await FetchAsync(lat, lon, "best_match", cts.Token, saveCache: false);
                } catch (Exception ex) {
                    Logger.Debug($"Planitario : pas de prévision pour vérifier la pluie ({ex.Message})");
                    // Prévision enregistrée plus ancienne : mieux que rien si elle couvre la nuit
                    if (fc == null || Math.Abs(fc.Latitude - lat) > 0.02 || Math.Abs(fc.Longitude - lon) > 0.02 || !fc.Covers(fromUtc, toUtc)) return null;
                }
            }
            DateTime? first = null, last = null;
            double maxMm = 0, maxProb = double.NaN;
            foreach (var h in fc.Hours) {
                if (h.Utc.AddHours(1) <= fromUtc || h.Utc >= toUtc) continue;
                bool wet = (!double.IsNaN(h.Precipitation) && h.Precipitation >= 0.2) || (!double.IsNaN(h.PrecipProbability) && h.PrecipProbability >= 50);
                if (!wet) continue;
                if (first == null) first = h.Utc;
                last = h.Utc;
                if (!double.IsNaN(h.Precipitation)) maxMm = Math.Max(maxMm, h.Precipitation);
                if (!double.IsNaN(h.PrecipProbability)) maxProb = double.IsNaN(maxProb) ? h.PrecipProbability : Math.Max(maxProb, h.PrecipProbability);
            }
            if (first == null) return (false, null);
            string details = $"Pluie prévue entre {first.Value.ToLocalTime():HH'h'} et {last.Value.AddHours(1).ToLocalTime():HH'h'}" +
                             (maxMm > 0 ? $", jusqu'à {maxMm.ToString("0.#", CultureInfo.CurrentCulture)} mm/h" : "") +
                             (double.IsNaN(maxProb) ? "" : $", probabilité jusqu'à {maxProb:0} %") +
                             $" (Open-Meteo, {ModelLabel(fc.Model)}).";
            return (true, details);
        }

        public static string ModelLabel(string id) {
            foreach (var m in Models) if (m.id == id) return m.label;
            return id;
        }
    }
}
