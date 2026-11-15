using NINA.Core.Utility;
using Planitario.Core;
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Planitario.Server {

    /// <summary>
    /// Mini serveur HTTP qui imite le plugin "Remote Control" de Stellarium.
    /// NINA n'utilise que 4 adresses pour le bouton Import :
    ///   /api/main/status        -> lieu d'observation
    ///   /api/main/view          -> centre de la vue (si un cadre CCD est actif)
    ///   /api/objects/info       -> objet sélectionné
    ///   /api/stelproperty/list  -> cadre CCD actif + angle de rotation
    /// Écoute uniquement sur 127.0.0.1 : pas de pare-feu, pas de droits administrateur.
    /// </summary>
    public sealed class StellariumEmulator : IDisposable {

        public delegate (double latitude, double longitude, double elevation) SiteProvider();

        private readonly PlanitarioState state;
        private readonly SiteProvider siteProvider;
        private TcpListener listener;
        private CancellationTokenSource cts;

        /// <summary>Appelé au début de chaque requête de l'Import (avant de lire l'état).</summary>
        public Action BeforeImport { get; set; }

        public int Port { get; private set; }
        public bool IsRunning => listener != null;
        public string LastError { get; private set; }

        public StellariumEmulator(PlanitarioState state, SiteProvider siteProvider) {
            this.state = state;
            this.siteProvider = siteProvider;
        }

        public bool Start(int port) {
            Stop();
            try {
                Port = port;
                cts = new CancellationTokenSource();
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                LastError = null;
                _ = Task.Run(() => AcceptLoop(cts.Token));
                Logger.Info($"Planitario : serveur Stellarium simulé démarré sur 127.0.0.1:{port}");
                return true;
            } catch (Exception ex) {
                LastError = ex.Message;
                Logger.Error($"Planitario : impossible d'écouter sur le port {port} : {ex.Message}");
                listener = null;
                return false;
            }
        }

        public void Stop() {
            try { cts?.Cancel(); } catch { }
            try { listener?.Stop(); } catch { }
            if (listener != null) {
                Logger.Info("Planitario : serveur Stellarium simulé arrêté");
            }
            listener = null;
            cts = null;
        }

        public void Dispose() => Stop();

        private async Task AcceptLoop(CancellationToken token) {
            var l = listener;
            while (!token.IsCancellationRequested && l != null) {
                TcpClient client;
                try {
                    client = await l.AcceptTcpClientAsync(token);
                } catch {
                    break; // arrêt du serveur
                }
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private async Task HandleClient(TcpClient client) {
            using (client) {
                try {
                    client.ReceiveTimeout = 3000;
                    client.SendTimeout = 3000;
                    var stream = client.GetStream();
                    var path = await ReadRequestPath(stream);
                    if (path == null) return;

                    var (status, body) = Route(path);
                    Logger.Debug($"Planitario : requête {path} -> {status} {body}");
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header =
                        $"HTTP/1.1 {status}\r\n" +
                        "Content-Type: application/json; charset=utf-8\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: close\r\n\r\n";
                    var headerBytes = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                    await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
                    await stream.FlushAsync();
                } catch (Exception ex) {
                    Logger.Debug($"Planitario : erreur de requête : {ex.Message}");
                }
            }
        }

        /// <summary>Lit les en-têtes HTTP et renvoie le chemin demandé (sans la query string).</summary>
        private static async Task<string> ReadRequestPath(Stream stream) {
            var buffer = new byte[4096];
            var sb = new StringBuilder();
            while (sb.Length < 16384) {
                int n = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (n <= 0) break;
                sb.Append(Encoding.ASCII.GetString(buffer, 0, n));
                if (sb.ToString().Contains("\r\n\r\n")) break;
            }
            var text = sb.ToString();
            var firstLineEnd = text.IndexOf("\r\n", StringComparison.Ordinal);
            if (firstLineEnd <= 0) return null;
            var parts = text.Substring(0, firstLineEnd).Split(' ');
            if (parts.Length < 2) return null;
            var path = parts[1];
            var q = path.IndexOf('?');
            return q >= 0 ? path.Substring(0, q) : path;
        }

        private (string status, string body) Route(string path) {
            if (path == "/api/main/view" || path == "/api/objects/info" || path == "/api/stelproperty/list") {
                try { BeforeImport?.Invoke(); } catch (Exception ex) { Logger.Error($"Planitario : {ex.Message}"); }
            }
            var s = state.TakeSnapshot();
            switch (path) {
                case "/api/main/status": {
                        var (lat, lon, elev) = siteProvider();
                        return ("200 OK",
                            "{\"location\":{" +
                            $"\"altitude\":{F(elev)},\"latitude\":{F(lat)},\"longitude\":{F(lon)}" +
                            "}}");
                    }

                case "/api/main/view": {
                        state.MarkImportRequest();
                        // Cadre affiché : son centre ; sinon le centre de la vue (comme Stellarium)
                        double ra = s.FrameVisible ? s.FrameRaDeg : s.ViewRaDeg;
                        double dec = s.FrameVisible ? s.FrameDecDeg : s.ViewDecDeg;
                        var v = ToVector(ra, dec);
                        // NINA ignore altAz et jNow : on renvoie le même vecteur
                        return ("200 OK",
                            $"{{\"altAz\":{v},\"j2000\":{v},\"jNow\":{v}}}");
                    }

                case "/api/objects/info": {
                        state.MarkImportRequest();
                        // Stellarium renvoie 404 sans sélection et NINA prend alors le centre de la vue ;
                        // on renvoie directement ce centre, sans nom.
                        string name = s.HasSelection ? s.SelectedName : string.Empty;
                        string type = s.HasSelection ? s.SelectedType : string.Empty;
                        double ra = s.HasSelection ? s.SelectedRaDeg : s.ViewRaDeg;
                        double dec = s.HasSelection ? s.SelectedDecDeg : s.ViewDecDeg;
                        return ("200 OK",
                            "{" +
                            $"\"name\":{J(name)},\"localized-name\":{J(name)},\"designations\":{J(name)}," +
                            $"\"type\":{J(type)},\"raJ2000\":{F(ra)},\"decJ2000\":{F(dec)}" +
                            "}");
                    }

                case "/api/stelproperty/list": {
                        // NINA inverse trois fois l'angle de Stellarium : le client (360 - a), le cadrage
                        // (360 - a), puis l'affichage (ReverseAngleConverter, 360 - a).
                        // Rotation affichée = 360 - angle envoyé, donc on envoie 360 - rotation NINA.
                        double stelAngle = Mod360(360.0 - s.FrameRotationDeg);
                        string enable = s.FrameVisible ? "true" : "false";
                        return ("200 OK",
                            "{" +
                            $"\"Oculars.enableCCD\":{{\"value\":\"{enable}\"}}," +
                            $"\"Oculars.selectedCCDRotationAngle\":{{\"value\":\"{F(stelAngle)}\"}}" +
                            "}");
                    }

                default:
                    return ("404 Not Found", "{}");
            }
        }

        private static string ToVector(double raDeg, double decDeg) {
            double ra = raDeg * Math.PI / 180.0;
            double dec = decDeg * Math.PI / 180.0;
            double x = Math.Cos(dec) * Math.Cos(ra);
            double y = Math.Cos(dec) * Math.Sin(ra);
            double z = Math.Sin(dec);
            return $"[{F(x)},{F(y)},{F(z)}]";
        }

        private static double Mod360(double a) => ((a % 360.0) + 360.0) % 360.0;

        private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);

        private static string J(string s) {
            var sb = new StringBuilder("\"");
            foreach (var c in s ?? string.Empty) {
                switch (c) {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    default:
                        if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
