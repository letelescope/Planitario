using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Planitario.Services {

    /// <summary>Une image radar (précipitations) reprojetée sur la zone de l'onglet Satellite.</summary>
    public sealed class RadarFrame {
        public DateTime Utc;
        public BitmapSource Image;   // fond transparent, mêmes limites que l'image satellite
    }

    /// <summary>
    /// Radar de précipitations RainViewer (API publique gratuite, usage personnel ou éducatif, attribution obligatoire).
    /// Depuis 2026, l'offre gratuite se limite aux images passées, zoom 7 au plus, palette « Universal Blue »
    /// et 100 requêtes par minute : on choisit le zoom pour rester à quelques tuiles par image, et on garde les
    /// tuiles déjà téléchargées.
    /// </summary>
    public static class RadarService {

        private const string MapsUrl = "https://api.rainviewer.com/public/weather-maps.json";
        private const int MaxZoom = 7, MaxTilesPerFrame = 6, TileSize = 256, ColorScheme = 2;   // 2 = Universal Blue

        private static readonly HttpClient http = CreateClient();
        private static readonly Dictionary<string, int[]> tileCache = new Dictionary<string, int[]>();

        private static HttpClient CreateClient() {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Planitario-NINA-plugin");
            return c;
        }

        /// <summary>Images radar récentes (au plus maxFrames, de la plus ancienne à la plus récente) sur la zone donnée.</summary>
        public static async Task<List<RadarFrame>> FetchAsync(double lat, double lon, double halfLatDeg, double halfLonDeg, int size,
                                                             int maxFrames, IProgress<string> progress, CancellationToken token) {
            string json = await http.GetStringAsync(MapsUrl, token).ConfigureAwait(false);
            string host;
            var past = new List<(long time, string path)>();
            using (var doc = JsonDocument.Parse(json)) {
                var r = doc.RootElement;
                host = r.GetProperty("host").GetString();
                foreach (var f in r.GetProperty("radar").GetProperty("past").EnumerateArray())
                    past.Add((f.GetProperty("time").GetInt64(), f.GetProperty("path").GetString()));
            }
            if (past.Count > maxFrames) past = past.GetRange(past.Count - maxFrames, maxFrames);

            int z = ChooseZoom(lat, halfLatDeg, halfLonDeg, size);
            var frames = new List<RadarFrame>();
            for (int i = 0; i < past.Count; i++) {
                token.ThrowIfCancellationRequested();
                var utc = DateTimeOffset.FromUnixTimeSeconds(past[i].time).UtcDateTime;
                progress?.Report($"Radar : image de {utc.ToLocalTime():HH'h'mm} ({i + 1}/{past.Count})…");
                var img = await RenderAsync(host, past[i].path, z, lat, lon, halfLatDeg, halfLonDeg, size, token).ConfigureAwait(false);
                if (img != null) frames.Add(new RadarFrame { Utc = utc, Image = img });
            }
            return frames;
        }

        /// <summary>Zoom le plus fin (≤ 7) qui garde au plus MaxTilesPerFrame tuiles et ne dépasse pas la finesse de l'image.</summary>
        private static int ChooseZoom(double lat, double halfLat, double halfLon, int size) {
            for (int z = MaxZoom; z >= 1; z--) {
                double n = Math.Pow(2, z);
                double x0 = LonToX(lat, -halfLon, n), x1 = LonToX(lat, halfLon, n);
                double y0 = LatToY(Math.Min(85, lat + halfLat), n), y1 = LatToY(Math.Max(-85, lat - halfLat), n);
                int tiles = ((int)Math.Floor(x1) - (int)Math.Floor(x0) + 1) * ((int)Math.Floor(y1) - (int)Math.Floor(y0) + 1);
                double tilePixelsAcross = (x1 - x0) * TileSize;
                if (tiles <= MaxTilesPerFrame && tilePixelsAcross <= size * 2) return z;
            }
            return 1;
        }

        private static double LonToX(double latIgnored, double lonDeg, double n) => (lonDeg + 180) / 360 * n;
        private static double LatToY(double latDeg, double n) {
            double phi = latDeg * Math.PI / 180;
            return (1 - Math.Log(Math.Tan(phi) + 1 / Math.Cos(phi)) / Math.PI) / 2 * n;
        }

        /// <summary>Reprojette les tuiles (Mercator) dans le rectangle latitude/longitude de l'image satellite.</summary>
        private static async Task<BitmapSource> RenderAsync(string host, string path, int z, double lat, double lon,
                                                          double halfLat, double halfLon, int size, CancellationToken token) {
            double n = Math.Pow(2, z);
            int tilesPerSide = (int)n;

            // Tuiles nécessaires d'abord (quelques-unes), puis reprojection pixel par pixel sans attente
            double xa = LonToX(0, lon - halfLon, n), xb = LonToX(0, lon + halfLon, n);
            double ya = LatToY(Math.Min(85, lat + halfLat), n), yb = LatToY(Math.Max(-85, lat - halfLat), n);
            var tiles = new Dictionary<(int, int), int[]>();
            for (int ty = (int)Math.Floor(ya); ty <= (int)Math.Floor(yb); ty++) {
                if (ty < 0 || ty >= tilesPerSide) continue;
                for (int tx = (int)Math.Floor(xa); tx <= (int)Math.Floor(xb); tx++) {
                    int wx = ((tx % tilesPerSide) + tilesPerSide) % tilesPerSide;
                    if (!tiles.ContainsKey((wx, ty))) tiles[(wx, ty)] = await GetTileAsync(host, path, z, wx, ty, token).ConfigureAwait(false);
                }
            }

            var px = new int[size * size];
            bool any = false;
            for (int j = 0; j < size; j++) {
                double la = (lat + halfLat) - (j + 0.5) / size * 2 * halfLat;
                double ty = LatToY(Math.Max(-85, Math.Min(85, la)), n);
                int tileY = (int)Math.Floor(ty);
                if (tileY < 0 || tileY >= tilesPerSide) continue;
                int v = Math.Min(TileSize - 1, (int)((ty - tileY) * TileSize));
                for (int i = 0; i < size; i++) {
                    double tx = LonToX(0, (lon - halfLon) + (i + 0.5) / size * 2 * halfLon, n);
                    int tileX = (int)Math.Floor(tx);
                    int u = Math.Min(TileSize - 1, (int)((tx - tileX) * TileSize));
                    tileX = ((tileX % tilesPerSide) + tilesPerSide) % tilesPerSide;
                    if (!tiles.TryGetValue((tileX, tileY), out var tile) || tile == null) continue;
                    int p = tile[v * TileSize + u];
                    if (((p >> 24) & 255) == 0) continue;
                    px[j * size + i] = p;
                    any = true;
                }
            }
            if (!any) return EmptyImage(size);
            var wb = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, size, size), px, size * 4, 0);
            wb.Freeze();
            return wb;
        }

        private static BitmapSource EmptyImage(int size) {
            var wb = new WriteableBitmap(size, size, 96, 96, PixelFormats.Pbgra32, null);
            wb.Freeze();
            return wb;
        }

        private static async Task<int[]> GetTileAsync(string host, string path, int z, int x, int y, CancellationToken token) {
            string url = $"{host}{path}/{TileSize}/{z}/{x}/{y}/{ColorScheme}/1_1.png";
            lock (tileCache) {
                if (tileCache.TryGetValue(url, out var cached)) return cached;
            }
            int[] pixels = null;
            try {
                var bytes = await http.GetByteArrayAsync(url, token).ConfigureAwait(false);
                using (var ms = new MemoryStream(bytes)) {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.StreamSource = ms;
                    bi.EndInit();
                    bi.Freeze();
                    var conv = new FormatConvertedBitmap(bi, PixelFormats.Pbgra32, null, 0);
                    if (conv.PixelWidth == TileSize && conv.PixelHeight == TileSize) {
                        pixels = new int[TileSize * TileSize];
                        conv.CopyPixels(pixels, TileSize * 4, 0);
                    }
                }
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch (Exception ex) {
                Logger.Debug($"Planitario : tuile radar indisponible ({ex.Message})");
            }
            lock (tileCache) {
                if (tileCache.Count > 400) tileCache.Clear();
                tileCache[url] = pixels;
            }
            return pixels;
        }
    }
}
