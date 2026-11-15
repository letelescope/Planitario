using NINA.Core.Utility;
using Planitario.Core;
using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Planitario.Services {

    /// <summary>
    /// Champ de la caméra de guidage, mesuré par rapport à la caméra principale et gardé d'une session à l'autre.
    /// Position et orientation sont relatives au cadre principal : le cadre bleu suit le cadre rouge.
    /// </summary>
    public sealed class GuideField {
        public double OffsetU, OffsetV;        // centre du guidage dans le plan tangent du cadre principal (axes droite / haut)
        public double RotationDiffDeg;         // orientation guidage − orientation principale (−180..180)
        public double WidthDeg, HeightDeg;     // champ du guidage
        public double PixScaleArcsec;          // échelle du guidage
        public double MainPositionAngleDeg, GuidePositionAngleDeg;
        public double SeparationArcmin;        // écart entre les deux centres
        public string Source;                  // « PHD2 », « Internal Guider »
        public DateTime MeasuredLocal;
    }

    public static class GuideFieldService {

        private static GuideField current;
        private static bool loaded;

        public static event EventHandler Changed;

        private static string FilePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario", "guidefield.json");

        /// <summary>Dernier champ mesuré (chargé du disque au premier accès), ou null.</summary>
        public static GuideField Current {
            get {
                if (!loaded) {
                    loaded = true;
                    try {
                        if (File.Exists(FilePath)) current = JsonSerializer.Deserialize<GuideField>(File.ReadAllText(FilePath), new JsonSerializerOptions { IncludeFields = true });
                    } catch (Exception ex) {
                        Logger.Debug($"Planitario : champ du guidage illisible ({ex.Message})");
                    }
                }
                return current;
            }
        }

        public static void Set(GuideField field) {
            current = field;
            loaded = true;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonSerializer.Serialize(field, new JsonSerializerOptions { IncludeFields = true, WriteIndented = true }));
            } catch (Exception ex) {
                Logger.Warning($"Planitario : champ du guidage non enregistré ({ex.Message})");
            }
            Changed?.Invoke(null, EventArgs.Empty);
        }

        public static void Clear() {
            current = null;
            loaded = true;
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
            Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>
        /// Calcule le champ du guidage relatif au cadre principal à partir des deux astrométries.
        /// </summary>
        public static GuideField Relative(Vec3 mainCenter, double mainPaDeg, Vec3 guideCenter, double guidePaDeg,
                                          double guideWidthDeg, double guideHeightDeg, double guideScale, string source) {
            Basis(mainCenter, mainPaDeg, out var right, out var up);
            double dot = guideCenter.X * mainCenter.X + guideCenter.Y * mainCenter.Y + guideCenter.Z * mainCenter.Z;
            double u = (guideCenter.X * right.X + guideCenter.Y * right.Y + guideCenter.Z * right.Z) / dot;
            double v = (guideCenter.X * up.X + guideCenter.Y * up.Y + guideCenter.Z * up.Z) / dot;
            double diff = ((guidePaDeg - mainPaDeg) % 360 + 540) % 360 - 180;
            return new GuideField {
                OffsetU = u, OffsetV = v, RotationDiffDeg = diff,
                WidthDeg = guideWidthDeg, HeightDeg = guideHeightDeg, PixScaleArcsec = guideScale,
                MainPositionAngleDeg = mainPaDeg, GuidePositionAngleDeg = guidePaDeg,
                SeparationArcmin = Math.Acos(Math.Max(-1, Math.Min(1, dot))) / SkyMath.Deg * 60,
                Source = source, MeasuredLocal = DateTime.Now
            };
        }

        /// <summary>Axes droite / haut d'une image de centre c et d'angle de position pa (même convention que le cadre).</summary>
        public static void Basis(Vec3 c, double paDeg, out Vec3 right, out Vec3 up) {
            var e = new Vec3(-c.Y, c.X, 0);
            if (e.Length < 1e-9) e = new Vec3(0, 1, 0);
            var east = e.Normalized();
            var north = new Vec3(c.Y * east.Z - c.Z * east.Y, c.Z * east.X - c.X * east.Z, c.X * east.Y - c.Y * east.X);
            double r = paDeg * SkyMath.Deg;
            up = Math.Cos(r) * north + Math.Sin(r) * east;
            right = Math.Sin(r) * north - Math.Cos(r) * east;
        }
    }

    /// <summary>
    /// Client minimal du serveur de PHD2 (JSON-RPC sur TCP, port 4400 pour la première instance).
    /// PHD2 accepte plusieurs clients : la connexion de NINA n'est pas dérangée.
    /// </summary>
    public sealed class Phd2Client : IDisposable {

        private readonly TcpClient tcp = new TcpClient();
        private StreamReader reader;
        private StreamWriter writer;
        private int nextId = 1;

        public async Task ConnectAsync(string host, int port, CancellationToken token) {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                await tcp.ConnectAsync(host, port, cts.Token);
            }
            var stream = tcp.GetStream();
            reader = new StreamReader(stream, new UTF8Encoding(false));
            writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
        }

        /// <summary>Appelle une méthode et renvoie son « result » (JSON brut). Les événements de PHD2 sont ignorés.</summary>
        public async Task<JsonElement> CallAsync(string method, object parameters, CancellationToken token, int timeoutSeconds = 15) {
            int id = nextId++;
            string json = parameters == null
                ? JsonSerializer.Serialize(new { method, id })
                : JsonSerializer.Serialize(new { method, @params = parameters, id });
            await writer.WriteLineAsync(json);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token)) {
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                while (true) {
                    string line = await reader.ReadLineAsync(cts.Token);
                    if (line == null) throw new IOException("PHD2 a fermé la connexion");
                    using (var doc = JsonDocument.Parse(line)) {
                        var r = doc.RootElement;
                        if (!r.TryGetProperty("id", out var rid) || rid.ValueKind != JsonValueKind.Number || rid.GetInt32() != id) continue;
                        if (r.TryGetProperty("error", out var err)) {
                            string msg = err.TryGetProperty("message", out var m) ? m.GetString() : err.ToString();
                            throw new InvalidOperationException($"PHD2 ({method}) : {msg}");
                        }
                        return r.TryGetProperty("result", out var res) ? res.Clone() : default;
                    }
                }
            }
        }

        public void Dispose() {
            try { tcp.Close(); } catch { }
        }
    }

    /// <summary>
    /// Image de guidage et échelle, obtenues de PHD2. La pose de guidage peut être allongée le temps de la mesure
    /// (plus d'étoiles pour l'astrométrie), puis elle est rétablie.
    /// </summary>
    public static class Phd2Frame {

        public static async Task<(string path, double scale)> GrabAsync(string host, int port, int exposureMs, IProgress<string> progress, CancellationToken token) {
            using (var phd = new Phd2Client()) {
                progress?.Report("Connexion à PHD2…");
                await phd.ConnectAsync(host, port, token);

                string state = (await phd.CallAsync("get_app_state", null, token)).GetString();
                if (state == "Stopped") throw new InvalidOperationException("PHD2 ne prend pas de poses : lance la boucle (Loop) ou le guidage dans PHD2");

                var scaleEl = await phd.CallAsync("get_pixel_scale", null, token);
                double scale = scaleEl.ValueKind == JsonValueKind.Number ? scaleEl.GetDouble() : double.NaN;
                if (double.IsNaN(scale) || scale <= 0)
                    throw new InvalidOperationException("PHD2 ne connaît pas l'échelle de la caméra de guidage : renseigne la focale et la taille des pixels dans son profil");

                int oldExposure = -1;
                if (exposureMs > 0) {
                    oldExposure = (await phd.CallAsync("get_exposure", null, token)).GetInt32();
                    if (oldExposure == exposureMs) oldExposure = -1;
                    else {
                        await phd.CallAsync("set_exposure", new[] { exposureMs }, token);
                        // Attendre une pose complète à la nouvelle durée (celle en cours peut être à l'ancienne)
                        int waitMs = Math.Max(oldExposure, 0) + exposureMs + 2500;
                        progress?.Report($"Pose de guidage de {exposureMs / 1000.0:0.#} s…");
                        await Task.Delay(waitMs, token);
                    }
                }
                try {
                    progress?.Report("Récupération de l'image de guidage…");
                    var res = await phd.CallAsync("save_image", null, token, 30);
                    string path = res.GetProperty("filename").GetString();
                    // Copie dans notre dossier : PHD2 range ses images dans son dossier temporaire
                    string copy = Path.Combine(Path.GetTempPath(), $"planitario_guide_{DateTime.Now:yyyyMMdd_HHmmss}.fits");
                    File.Copy(path, copy, true);
                    try { File.Delete(path); } catch { }
                    return (copy, scale);
                } finally {
                    if (oldExposure > 0) {
                        try { await phd.CallAsync("set_exposure", new[] { oldExposure }, CancellationToken.None); } catch (Exception ex) {
                            Logger.Warning($"Planitario : durée de pose de PHD2 non rétablie ({ex.Message})");
                        }
                    }
                }
            }
        }
    }
}
