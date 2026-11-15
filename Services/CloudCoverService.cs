using NINA.Core.Utility;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Planitario.Services {

    /// <summary>
    /// Couverture nuageuse vue depuis le lieu : opacité (0..1) par direction (hauteur, azimut),
    /// calculée une fois (en arrière-plan) puis simplement lue à l'affichage.
    /// </summary>
    public sealed class CloudSky {
        public const double AzStepDeg = 1.0, AltStepDeg = 0.5;
        public const int AzCount = 360, AltCount = 181;   // hauteur 0 à 90°
        public double Latitude, Longitude;
        public string Label;                              // texte affiché en bas à gauche
        public float[] Opacity = new float[AzCount * AltCount];   // [alt * AzCount + az]

        /// <summary>Opacité dans une direction (radians, azimut depuis le nord vers l'est).</summary>
        public double At(double altRad, double azRad) {
            double a = altRad * 180 / Math.PI / AltStepDeg;
            if (a < 0) return 0;
            if (a > AltCount - 1) a = AltCount - 1;
            double z = azRad * 180 / Math.PI / AzStepDeg;
            z %= AzCount; if (z < 0) z += AzCount;
            int a0 = (int)a, a1 = Math.Min(AltCount - 1, a0 + 1);
            int z0 = (int)z % AzCount, z1 = (z0 + 1) % AzCount;
            double fa = a - a0, fz = z - (int)z;
            double v0 = Opacity[a0 * AzCount + z0] * (1 - fz) + Opacity[a0 * AzCount + z1] * fz;
            double v1 = Opacity[a1 * AzCount + z0] * (1 - fz) + Opacity[a1 * AzCount + z1] * fz;
            return v0 * (1 - fa) + v1 * fa;
        }
    }

    /// <summary>
    /// Couverture nuageuse projetée sur le ciel (essai), selon l'heure affichée par Planitario :
    /// <list type="bullet">
    /// <item>à l'heure actuelle (à 30 min près) : dernière image infrarouge Meteosat (±3,5° autour du lieu). La luminosité
    /// donne l'opacité et la hauteur du sommet (1,5 à 11 km) ; parallaxe du satellite corrigée ;</item>
    /// <item>à une autre heure : ciel de nuages tirés au hasard, dont la couverture des nuages bas, moyens et hauts
    /// suit la prévision Open-Meteo (modèle automatique) de l'heure pleine la plus proche.</item>
    /// </list>
    /// Dans les deux cas, chaque direction du ciel est suivie le long de la visée (courbure de la Terre comprise)
    /// jusqu'à rencontrer un nuage à la bonne hauteur.
    /// </summary>
    public static class CloudCoverService {

        public const double HalfSizeDeg = 3.5;
        public static double ClearLevel = 0.32;     // luminosité infrarouge en dessous : pas de nuage
        public static double CloudLevel = 0.72;     // au-dessus : nuage opaque
        public static double MinTopKm = 1.5, MaxTopKm = 11;
        private const double LiveToleranceMinutes = 30;
        private const double SatRefreshMinutes = 15, ForecastRefreshMinutes = 60;
        private const double R = 6371.0;            // rayon terrestre (km)
        private const double SatRadius = 42164.0;   // orbite géostationnaire (km)
        private const double SatLonDeg = 0.0;       // Meteosat 0°

        public static string Status { get; private set; } = string.Empty;
        public static event EventHandler Changed;

        private static readonly object gate = new object();
        private static bool busy;

        // Image satellite projetée
        private static CloudSky satSky;
        private static DateTime satAttemptUtc = DateTime.MinValue;

        // Prévision et ciel simulé (une heure à la fois)
        private static WeatherForecast forecast;
        private static DateTime forecastAttemptUtc = DateTime.MinValue;
        private static CloudSky fcSky;
        private static DateTime fcHourUtc;

        /// <summary>
        /// Ciel nuageux à afficher pour l'instant donné (null si pas encore prêt ; un calcul est alors lancé
        /// en arrière-plan et l'événement Changed prévient quand il est disponible).
        /// </summary>
        public static CloudSky Get(double lat, double lon, DateTime renderUtc) {
            bool live = Math.Abs((renderUtc - DateTime.UtcNow).TotalMinutes) <= LiveToleranceMinutes;
            if (live) {
                EnsureSatellite(lat, lon);
                return SameSite(satSky, lat, lon) ? satSky : null;
            }
            var hour = NearestHour(renderUtc);
            EnsureForecastSky(lat, lon, hour);
            return SameSite(fcSky, lat, lon) && fcHourUtc == hour ? fcSky : null;
        }

        private static bool SameSite(CloudSky s, double lat, double lon) =>
            s != null && Math.Abs(s.Latitude - lat) < 0.02 && Math.Abs(s.Longitude - lon) < 0.02;

        private static DateTime NearestHour(DateTime utc) {
            var h = new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
            return utc.Minute >= 30 ? h.AddHours(1) : h;
        }

        private static void Notify() => Changed?.Invoke(null, EventArgs.Empty);

        #region Image satellite (heure actuelle)

        private static void EnsureSatellite(double lat, double lon) {
            lock (gate) {
                if (busy) return;
                double since = (DateTime.UtcNow - satAttemptUtc).TotalMinutes;
                if (!((!SameSite(satSky, lat, lon) && since > 1) || since > SatRefreshMinutes)) {
                    if (SameSite(satSky, lat, lon)) Status = null;
                    return;
                }
                busy = true;
                satAttemptUtc = DateTime.UtcNow;
            }
            _ = LoadSatelliteAsync(lat, lon);
        }

        private static async Task LoadSatelliteAsync(double lat, double lon) {
            Status = "Nuages : téléchargement de l'image satellite…";
            Notify();
            try {
                var loop = await SatelliteService.FetchLoopAsync(SatelliteService.Layers[0].id, lat, lon, HalfSizeDeg, 3, 10,
                                                                 null, CancellationToken.None, overlays: false, saveCache: false);
                var frame = loop.Frames[loop.Frames.Count - 1];
                Status = "Nuages : projection de l'image satellite…";
                Notify();
                var img = ReadImage(frame);
                var sky = await Task.Run(() => ProjectSatellite(img, lat, lon));
                sky.Label = $"Nuages : Meteosat infrarouge de {frame.Utc.ToLocalTime():HH'h'mm}, hauteur estimée d'après la température";
                satSky = sky;
                Status = null;
                Logger.Debug($"Planitario : couverture nuageuse, image de {frame.Utc:HH:mm} UTC projetée");
            } catch (Exception ex) {
                Status = $"Nuages : image satellite indisponible ({ex.Message})";
                Logger.Warning($"Planitario : couverture nuageuse indisponible ({ex.Message})");
            } finally {
                lock (gate) busy = false;
            }
            Notify();
        }

        private sealed class Img {
            public int W, H;
            public float[] B;
            public double Lat, Lon, HalfLat, HalfLon;

            /// <summary>Luminosité (0..1) au point géographique, NaN hors image.</summary>
            public double Sample(double latDeg, double lonDeg) {
                double u = (lonDeg - (Lon - HalfLon)) / (2 * HalfLon);
                double v = ((Lat + HalfLat) - latDeg) / (2 * HalfLat);
                if (u < 0 || u >= 1 || v < 0 || v >= 1) return double.NaN;
                double x = u * (W - 1), y = v * (H - 1);
                int x0 = (int)x, y0 = (int)y, x1 = Math.Min(W - 1, x0 + 1), y1 = Math.Min(H - 1, y0 + 1);
                double fx = x - x0, fy = y - y0;
                return (B[y0 * W + x0] * (1 - fx) + B[y0 * W + x1] * fx) * (1 - fy)
                     + (B[y1 * W + x0] * (1 - fx) + B[y1 * W + x1] * fx) * fy;
            }
        }

        private static Img ReadImage(SatelliteFrame frame) {
            var conv = new FormatConvertedBitmap(frame.Image, PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            var px = new int[w * h];
            conv.CopyPixels(px, w * 4, 0);
            var br = new float[w * h];
            for (int i = 0; i < px.Length; i++) {
                int p = px[i];
                br[i] = (((p >> 16) & 255) + ((p >> 8) & 255) + (p & 255)) / (3f * 255f);
            }
            return new Img { W = w, H = h, B = br };
        }

        private static CloudSky ProjectSatellite(Img img, double lat, double lon) {
            img.Lat = lat; img.Lon = lon; img.HalfLat = HalfSizeDeg; img.HalfLon = SatelliteService.HalfLonDeg(lat, HalfSizeDeg);

            // Parallaxe : un nuage de hauteur h apparaît, sur l'image, décalé de h·tan(z) à l'opposé du satellite
            // (z : distance zénithale du satellite vu du lieu). Calculé une fois pour le lieu.
            double la = lat * Math.PI / 180, lo = (lon - SatLonDeg) * Math.PI / 180;
            var site = (x: R * Math.Cos(la) * Math.Cos(lo), y: R * Math.Cos(la) * Math.Sin(lo), z: R * Math.Sin(la));
            var toSat = (x: SatRadius - site.x, y: -site.y, z: -site.z);
            double dist = Math.Sqrt(toSat.x * toSat.x + toSat.y * toSat.y + toSat.z * toSat.z);
            var up = (x: Math.Cos(la) * Math.Cos(lo), y: Math.Cos(la) * Math.Sin(lo), z: Math.Sin(la));
            var east = (x: -Math.Sin(lo), y: Math.Cos(lo), z: 0.0);
            var north = (x: -Math.Sin(la) * Math.Cos(lo), y: -Math.Sin(la) * Math.Sin(lo), z: Math.Cos(la));
            double cu = (toSat.x * up.x + toSat.y * up.y + toSat.z * up.z) / dist;
            double ce = (toSat.x * east.x + toSat.y * east.y + toSat.z * east.z) / dist;
            double cn = (toSat.x * north.x + toSat.y * north.y + toSat.z * north.z) / dist;
            double tanZ = Math.Sqrt(Math.Max(0, 1 - cu * cu)) / Math.Max(0.05, cu);
            double horiz = Math.Sqrt(ce * ce + cn * cn);
            double shiftNorthKmPerKm = horiz > 1e-9 ? -tanZ * cn / horiz : 0;
            double shiftEastKmPerKm = horiz > 1e-9 ? -tanZ * ce / horiz : 0;
            double kmPerDegLat = 111.2, kmPerDegLon = 111.2 * Math.Cos(la);

            return March(lat, lon, (north, east, h) => {
                // Où le satellite voit-il un sommet de nuage à cette hauteur au-dessus de ce point ?
                double b = img.Sample(lat + (north + h * shiftNorthKmPerKm) / kmPerDegLat,
                                      lon + (east + h * shiftEastKmPerKm) / kmPerDegLon);
                if (double.IsNaN(b)) return double.NaN;   // sorti de l'image
                double o = (b - ClearLevel) / (CloudLevel - ClearLevel);
                if (o <= 0.02) return 0;
                if (o > 1) o = 1;
                double t = Math.Max(0, Math.Min(1, (b - ClearLevel) / (1 - ClearLevel)));
                double top = MinTopKm + t * (MaxTopKm - MinTopKm);
                double thick = Math.Max(1.0, 0.45 * top);
                if (h > top || h < top - thick) return 0;
                // L'opacité vue par le satellite vaut pour la traversée verticale de la couche
                return -Math.Log(1 - 0.97 * o) / thick;
            });
        }

        #endregion

        #region Ciel simulé d'après la prévision (autre heure)

        private static void EnsureForecastSky(double lat, double lon, DateTime hour) {
            lock (gate) {
                if (busy) return;
                bool haveSky = SameSite(fcSky, lat, lon) && fcHourUtc == hour;
                bool fcOk = forecast != null && Math.Abs(forecast.Latitude - lat) < 0.02 && Math.Abs(forecast.Longitude - lon) < 0.02
                            && (DateTime.UtcNow - forecast.FetchedUtc).TotalMinutes < ForecastRefreshMinutes;
                if (haveSky && fcOk) { Status = null; return; }
                // Échec récent du téléchargement : on ne réessaie pas à chaque image
                if (!fcOk && (DateTime.UtcNow - forecastAttemptUtc).TotalMinutes < 1 && forecast == null) return;
                if (haveSky && !fcOk && (DateTime.UtcNow - forecastAttemptUtc).TotalMinutes < 5) return;
                busy = true;
            }
            _ = BuildForecastSkyAsync(lat, lon, hour);
        }

        private static async Task BuildForecastSkyAsync(double lat, double lon, DateTime hour) {
            try {
                bool fcOk = forecast != null && Math.Abs(forecast.Latitude - lat) < 0.02 && Math.Abs(forecast.Longitude - lon) < 0.02
                            && (DateTime.UtcNow - forecast.FetchedUtc).TotalMinutes < ForecastRefreshMinutes;
                if (!fcOk) {
                    forecastAttemptUtc = DateTime.UtcNow;
                    // Prévision enregistrée par la fenêtre Météo si elle convient (modèle automatique, même lieu, récente)
                    var cached = WeatherService.LoadCache();
                    if (cached != null && cached.Model == "best_match" && Math.Abs(cached.Latitude - lat) < 0.02
                        && Math.Abs(cached.Longitude - lon) < 0.02 && (DateTime.UtcNow - cached.FetchedUtc).TotalMinutes < ForecastRefreshMinutes) {
                        forecast = cached;
                    } else {
                        Status = "Nuages : téléchargement de la prévision…";
                        Notify();
                        try {
                            forecast = await WeatherService.FetchAsync(lat, lon, "best_match", CancellationToken.None, saveCache: false);
                        } catch (Exception ex) {
                            // Sans internet : dernière prévision connue, même ancienne
                            if (forecast == null && cached != null && Math.Abs(cached.Latitude - lat) < 0.02 && Math.Abs(cached.Longitude - lon) < 0.02)
                                forecast = cached;
                            if (forecast == null) throw;
                            Logger.Debug($"Planitario : prévision non actualisée ({ex.Message}), ancienne prévision utilisée");
                        }
                    }
                }

                var wh = forecast.At(hour);
                if (wh == null || double.IsNaN(wh.CloudLow + wh.CloudMid + wh.CloudHigh)) {
                    fcSky = null;
                    Status = $"Nuages : pas de prévision pour {hour.ToLocalTime():ddd d HH'h'}";
                } else {
                    Status = "Nuages : création du ciel prévu…";
                    Notify();
                    var sky = await Task.Run(() => ProjectForecast(lat, lon, hour, wh));
                    sky.Label = $"Nuages simulés d'après la prévision de {hour.ToLocalTime():HH'h'} (Open-Meteo, automatique) : " +
                                $"bas {wh.CloudLow:0} %, moyens {wh.CloudMid:0} %, hauts {wh.CloudHigh:0} %";
                    fcSky = sky;
                    fcHourUtc = hour;
                    Status = null;
                }
            } catch (Exception ex) {
                Status = $"Nuages : prévision indisponible ({ex.Message})";
                Logger.Warning($"Planitario : prévision pour les nuages simulés indisponible ({ex.Message})");
            } finally {
                lock (gate) busy = false;
            }
            Notify();
        }

        /// <summary>Une couche de nuages simulée : bruit fractal seuillé pour couvrir la fraction prévue.</summary>
        private sealed class Layer {
            public double Base, Top, Opacity, ScaleKm, Stretch, Angle, Threshold;
            public bool Full, Empty;
            public int Seed;

            public double Noise(double northKm, double eastKm) {
                // Rotation et étirement (voiles de cirrus en bandes)
                double c = Math.Cos(Angle), s = Math.Sin(Angle);
                double u = (eastKm * c + northKm * s) / (ScaleKm * Stretch);
                double v = (-eastKm * s + northKm * c) / ScaleKm;
                return Fbm(u, v, Seed);
            }
        }

        private static CloudSky ProjectForecast(double lat, double lon, DateTime hour, WeatherHour wh) {
            // Même tirage pour une heure donnée : le ciel ne change pas à chaque image
            int seed = (int)(hour.Ticks / TimeSpan.TicksPerHour % int.MaxValue);
            var rnd = new Random(seed);
            var layers = new[] {
                MakeLayer(wh.CloudLow, 1.0, 2.2, 0.95, 4, 1.0, rnd),     // cumulus, stratocumulus
                MakeLayer(wh.CloudMid, 3.5, 5.0, 0.85, 9, 1.5, rnd),     // altocumulus, altostratus
                MakeLayer(wh.CloudHigh, 8.0, 10.0, 0.55, 18, 4.0, rnd), // cirrus, en bandes
            };
            return March(lat, lon, (north, east, h) => {
                double k = 0;
                foreach (var L in layers) {
                    if (L.Empty || h < L.Base || h > L.Top) continue;
                    double o;
                    if (L.Full) o = L.Opacity;
                    else {
                        double n = L.Noise(north, east);
                        o = Math.Max(0, Math.Min(1, (n - L.Threshold) / 0.06)) * L.Opacity;
                    }
                    if (o > 0.01) k += -Math.Log(1 - 0.97 * o) / (L.Top - L.Base);
                }
                return k;
            });
        }

        private static Layer MakeLayer(double coverPct, double baseKm, double topKm, double opacity, double scaleKm, double stretch, Random rnd) {
            var L = new Layer {
                Base = baseKm, Top = topKm, Opacity = opacity, ScaleKm = scaleKm, Stretch = stretch,
                Angle = rnd.NextDouble() * Math.PI, Seed = rnd.Next()
            };
            double cover = double.IsNaN(coverPct) ? 0 : coverPct / 100;
            if (cover < 0.01) { L.Empty = true; return L; }
            if (cover > 0.98) { L.Full = true; return L; }
            // Seuil tel que la fraction voulue du bruit le dépasse (échantillonné sur ±300 km)
            var samples = new double[4096];
            for (int i = 0; i < 64; i++)
                for (int j = 0; j < 64; j++)
                    samples[i * 64 + j] = L.Noise(-300 + i * 600.0 / 63, -300 + j * 600.0 / 63);
            Array.Sort(samples);
            L.Threshold = samples[(int)Math.Min(samples.Length - 1, Math.Max(0, (1 - cover) * samples.Length))];
            return L;
        }

        // Bruit de valeurs lissé, 4 octaves (déterministe pour une graine)
        private static double Fbm(double x, double y, int seed) {
            double sum = 0, amp = 0.5, norm = 0;
            for (int o = 0; o < 4; o++) {
                sum += amp * ValueNoise(x, y, seed + o * 1013);
                norm += amp;
                x *= 2.03; y *= 2.03; amp *= 0.5;
            }
            return sum / norm;
        }

        private static double ValueNoise(double x, double y, int seed) {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = x - x0, fy = y - y0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            double a = Hash(x0, y0, seed), b = Hash(x0 + 1, y0, seed), c = Hash(x0, y0 + 1, seed), d = Hash(x0 + 1, y0 + 1, seed);
            return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
        }

        private static double Hash(int x, int y, int seed) {
            unchecked {
                uint h = (uint)(x * 374761393 + y * 668265263 + seed * 144665);
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / (double)0xFFFFFF;
            }
        }

        #endregion

        #region Suivi des visées

        /// <summary>
        /// Pour chaque direction (hauteur, azimut), avance le long de la visée en tenant compte de la courbure de la Terre ;
        /// « extinction(nord km, est km, hauteur km) » donne le coefficient d'extinction (par km) en ce point,
        /// ou NaN pour arrêter (hors des données).
        /// </summary>
        private static CloudSky March(double lat, double lon, Func<double, double, double, double> extinction) {
            var sky = new CloudSky { Latitude = lat, Longitude = lon };
            for (int ia = 0; ia < CloudSky.AltCount; ia++) {
                double alt = Math.Max(0.15, ia * CloudSky.AltStepDeg) * Math.PI / 180;
                double sinAlt = Math.Sin(alt), cosAlt = Math.Cos(alt);
                // Pas le long de la visée : la hauteur ne monte pas de plus de ~0,4 km par pas,
                // et on ne saute pas plus de 2,5 km au sol
                double ds = Math.Max(0.2, Math.Min(2.5, 0.4 / Math.Max(1e-3, sinAlt)));
                for (int iz = 0; iz < CloudSky.AzCount; iz++) {
                    double az = iz * CloudSky.AzStepDeg * Math.PI / 180;
                    double sinAz = Math.Sin(az), cosAz = Math.Cos(az);
                    double transmit = 1;
                    for (double d = ds / 2; ; d += ds) {
                        double px = R + d * sinAlt, py = d * cosAlt;
                        double h = Math.Sqrt(px * px + py * py) - R;
                        if (h > MaxTopKm + 0.5) break;
                        // Distance au sol jusqu'au point sous le rayon, puis nord / est (plan local, suffisant à ces distances)
                        double ground = R * Math.Atan2(py, px);
                        double k = extinction(ground * cosAz, ground * sinAz, h);
                        if (double.IsNaN(k)) break;
                        if (k > 0) {
                            transmit *= Math.Exp(-k * ds);
                            if (transmit < 0.03) break;
                        }
                    }
                    sky.Opacity[ia * CloudSky.AzCount + iz] = (float)(1 - transmit);
                }
            }
            return sky;
        }

        #endregion
    }
}
