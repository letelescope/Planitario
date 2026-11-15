using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Planitario.Services {

    /// <summary>Une image satellite datée.</summary>
    public sealed class SatelliteFrame {
        public DateTime Utc;
        public BitmapSource Image;
        public byte[] Png;
    }

    /// <summary>Série d'images pour un lieu, une zone et une couche.</summary>
    public sealed class SatelliteLoop {
        public string Layer;
        public double Latitude, Longitude, HalfSizeDeg;
        public DateTime FetchedUtc;
        public List<SatelliteFrame> Frames = new List<SatelliteFrame>();   // de la plus ancienne à la plus récente
    }

    /// <summary>
    /// Images Meteosat du service WMS EUMETView d'EUMETSAT (gratuit, sans clé, licence CC BY 4.0).
    /// On demande directement le rectangle autour du lieu d'observation, sur plusieurs instants pour l'animation.
    /// La dernière série est gardée sur le disque pour le terrain.
    /// </summary>
    public static class SatelliteService {

        private const string Endpoint = "https://view.eumetsat.int/geoserver/wms";
        private const string Overlays = "backgrounds:ne_10m_coastline,backgrounds:ne_boundary_lines_land";
        public const int ImageSize = 640;

        /// <summary>Couches proposées : nom WMS, libellé, cadence (min), délai de mise à disposition (min).</summary>
        public static readonly (string id, string label, int cadence, int delay)[] Layers = {
            ("mtg_fd:ir105_hrfi", "Infrarouge 10,5 µm (Meteosat 12)", 10, 30),
            ("mtg_fd:rgb_geocolour", "GeoColour (jour : couleurs, nuit : infrarouge)", 10, 30),
            ("msg_fes:ir108", "Infrarouge 10,8 µm (Meteosat 2e génération)", 15, 35),
        };

        private static readonly HttpClient http = CreateClient();
        private static bool overlaysRefused;

        private static HttpClient CreateClient() {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Planitario-NINA-plugin");
            return c;
        }

        private static string CacheFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario", "satellite");

        /// <summary>
        /// Télécharge « count » images espacées de « stepMinutes », la plus récente étant la dernière disponible
        /// (instant actuel moins le délai de la couche). Les instants manquants sont simplement ignorés.
        /// </summary>
        public static async Task<SatelliteLoop> FetchLoopAsync(string layer, double lat, double lon, double halfDeg, int count, int stepMinutes,
                                                               IProgress<string> progress, CancellationToken token,
                                                               bool overlays = true, bool saveCache = true) {
            var info = Layers.FirstOrDefault(l => l.id == layer);
            int cadence = info.cadence > 0 ? info.cadence : 10, delay = info.delay > 0 ? info.delay : 30;
            var latest = DateTime.UtcNow.AddMinutes(-delay);
            latest = new DateTime(latest.Year, latest.Month, latest.Day, latest.Hour, latest.Minute / cadence * cadence, 0, DateTimeKind.Utc);

            var loop = new SatelliteLoop { Layer = layer, Latitude = lat, Longitude = lon, HalfSizeDeg = halfDeg, FetchedUtc = DateTime.UtcNow };
            string lastError = null;
            for (int k = count - 1; k >= 0; k--) {
                token.ThrowIfCancellationRequested();
                var t = latest.AddMinutes(-k * stepMinutes);
                progress?.Report($"Téléchargement de l'image de {t.ToLocalTime():HH'h'mm} ({count - k}/{count})…");
                try {
                    var png = overlays
                        ? await FetchFrameAsync(layer, lat, lon, halfDeg, t, token).ConfigureAwait(false)
                        : await GetMapAsync(layer, lat, lon, halfDeg, t, token).ConfigureAwait(false);
                    var img = Decode(png);
                    if (LooksEmpty(img)) { Logger.Debug($"Planitario : satellite, image {t:HH:mm} vide, ignorée"); continue; }
                    loop.Frames.Add(new SatelliteFrame { Utc = t, Png = png, Image = img });
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    throw;
                } catch (Exception ex) {
                    lastError = ex is TaskCanceledException ? "délai dépassé" : ex.Message;
                    Logger.Debug($"Planitario : satellite, image {t:HH:mm} indisponible ({lastError})");
                }
            }
            if (loop.Frames.Count == 0) throw new InvalidOperationException(lastError ?? "aucune image disponible");
            if (saveCache) SaveCache(loop);
            return loop;
        }

        private static async Task<byte[]> FetchFrameAsync(string layer, double lat, double lon, double halfDeg, DateTime utc, CancellationToken token) {
            if (!overlaysRefused) {
                try {
                    return await GetMapAsync(layer + "," + Overlays, lat, lon, halfDeg, utc, token).ConfigureAwait(false);
                } catch (WmsException ex) when (ex.Message.IndexOf("background", StringComparison.OrdinalIgnoreCase) >= 0
                                               || ex.Message.IndexOf("ne_10m", StringComparison.OrdinalIgnoreCase) >= 0
                                               || ex.Message.IndexOf("ne_boundary", StringComparison.OrdinalIgnoreCase) >= 0) {
                    // Couches de fond (côtes, frontières) absentes : on s'en passe désormais
                    overlaysRefused = true;
                    Logger.Debug($"Planitario : satellite, couches de fond refusées ({ex.Message})");
                }
            }
            return await GetMapAsync(layer, lat, lon, halfDeg, utc, token).ConfigureAwait(false);
        }

        private sealed class WmsException : Exception { public WmsException(string m) : base(m) { } }

        /// <summary>Demi-largeur en longitude du rectangle demandé (carré au sol).</summary>
        public static double HalfLonDeg(double lat, double halfDeg) => Math.Min(60, halfDeg / Math.Max(0.2, Math.Cos(lat * Math.PI / 180)));

        private static async Task<byte[]> GetMapAsync(string layers, double lat, double lon, double halfDeg, DateTime utc, CancellationToken token) {
            var inv = CultureInfo.InvariantCulture;
            // Rectangle carré au sol : la demi-largeur en longitude est agrandie de 1/cos(latitude)
            double halfLon = HalfLonDeg(lat, halfDeg);
            double minLat = Math.Max(-85, lat - halfDeg), maxLat = Math.Min(85, lat + halfDeg);
            // CRS:84 : ordre longitude, latitude (pas d'inversion d'axes en WMS 1.3.0)
            string bbox = string.Join(",", (lon - halfLon).ToString("0.####", inv), minLat.ToString("0.####", inv),
                                           (lon + halfLon).ToString("0.####", inv), maxLat.ToString("0.####", inv));
            string url = $"{Endpoint}?SERVICE=WMS&VERSION=1.3.0&REQUEST=GetMap&LAYERS={Uri.EscapeDataString(layers)}&STYLES=" +
                         $"&CRS=CRS:84&BBOX={bbox}&WIDTH={ImageSize}&HEIGHT={ImageSize}&FORMAT=image/png&TRANSPARENT=FALSE" +
                         $"&EXCEPTIONS=XML&TIME={utc:yyyy-MM-ddTHH:mm:00Z}";
            using (var resp = await http.GetAsync(url, token).ConfigureAwait(false)) {
                var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (IsPng(bytes)) return bytes;
                // Les erreurs WMS arrivent en XML, souvent avec un code 200
                string text = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4000));
                var m = Regex.Match(text, @"<(?:\w+:)?ServiceException[^>]*>\s*(.*?)\s*</", RegexOptions.Singleline);
                string msg = m.Success ? m.Groups[1].Value.Trim() : $"réponse inattendue ({(int)resp.StatusCode})";
                throw new WmsException(msg.Length > 200 ? msg.Substring(0, 200) + "…" : msg);
            }
        }

        private static bool IsPng(byte[] b) => b != null && b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;

        private static BitmapSource Decode(byte[] png) {
            using (var ms = new MemoryStream(png)) {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
        }

        /// <summary>Image pas encore produite : presque tous les pixels sont identiques.</summary>
        private static bool LooksEmpty(BitmapSource img) {
            try {
                var conv = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                var px = new int[w * h];
                conv.CopyPixels(px, w * 4, 0);
                var counts = new Dictionary<int, int>();
                int n = 0;
                for (int y = 0; y < h; y += 4)
                    for (int x = 0; x < w; x += 4) {
                        int v = px[y * w + x];
                        counts[v] = counts.TryGetValue(v, out int c) ? c + 1 : 1;
                        n++;
                    }
                return n > 0 && counts.Values.Max() > 0.9 * n;
            } catch {
                return false;
            }
        }

        #region Cache

        private static void SaveCache(SatelliteLoop loop) {
            try {
                Directory.CreateDirectory(CacheFolder);
                foreach (var f in Directory.GetFiles(CacheFolder, "*.png")) { try { File.Delete(f); } catch { } }
                var entries = new List<object>();
                foreach (var fr in loop.Frames) {
                    string name = $"{fr.Utc:yyyyMMdd_HHmm}.png";
                    File.WriteAllBytes(Path.Combine(CacheFolder, name), fr.Png);
                    entries.Add(new { utc = fr.Utc.ToString("o", CultureInfo.InvariantCulture), file = name });
                }
                var index = new {
                    layer = loop.Layer, latitude = loop.Latitude, longitude = loop.Longitude, halfSizeDeg = loop.HalfSizeDeg,
                    fetchedUtc = loop.FetchedUtc.ToString("o", CultureInfo.InvariantCulture), frames = entries
                };
                File.WriteAllText(Path.Combine(CacheFolder, "index.json"), JsonSerializer.Serialize(index));
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache satellite non enregistré ({ex.Message})");
            }
        }

        /// <summary>Dernière série enregistrée (null s'il n'y en a pas).</summary>
        public static SatelliteLoop LoadCache() {
            try {
                string indexPath = Path.Combine(CacheFolder, "index.json");
                if (!File.Exists(indexPath)) return null;
                using (var doc = JsonDocument.Parse(File.ReadAllText(indexPath))) {
                    var r = doc.RootElement;
                    DateTime ParseUtc(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
                    var loop = new SatelliteLoop {
                        Layer = r.GetProperty("layer").GetString(),
                        Latitude = r.GetProperty("latitude").GetDouble(),
                        Longitude = r.GetProperty("longitude").GetDouble(),
                        HalfSizeDeg = r.GetProperty("halfSizeDeg").GetDouble(),
                        FetchedUtc = ParseUtc(r.GetProperty("fetchedUtc").GetString())
                    };
                    foreach (var e in r.GetProperty("frames").EnumerateArray()) {
                        string path = Path.Combine(CacheFolder, e.GetProperty("file").GetString());
                        if (!File.Exists(path)) continue;
                        var png = File.ReadAllBytes(path);
                        loop.Frames.Add(new SatelliteFrame { Utc = ParseUtc(e.GetProperty("utc").GetString()), Png = png, Image = Decode(png) });
                    }
                    return loop.Frames.Count > 0 ? loop : null;
                }
            } catch (Exception ex) {
                Logger.Debug($"Planitario : cache satellite illisible ({ex.Message})");
                return null;
            }
        }

        #endregion

        public static string LayerLabel(string id) {
            foreach (var l in Layers) if (l.id == id) return l.label;
            return id;
        }
    }
}
