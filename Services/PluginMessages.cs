using NINA.Core.Utility;
using NINA.Plugin.Interfaces;
using Planitario.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;

namespace Planitario.Services {

    /// <summary>Étoile annoncée par Pianeta (message « Pianeta-CollimationStar »).</summary>
    internal sealed class PianetaStar {
        public string Name = "", Designation = "";
        public int Hip;
        public double RaDeg = double.NaN, DecDeg = double.NaN;
        public bool Centered;
        public string Label => string.IsNullOrEmpty(Designation) || Designation == Name ? Name
                             : string.IsNullOrEmpty(Name) ? Designation : Name + " (" + Designation + ")";
    }

    /// <summary>
    /// Messages entre plugins de NINA (IMessageBroker, NINA 3.1 et plus), pour le lien avec Pianeta (collimation planétaire).
    /// Chaque pointage de Planitario est annoncé : « Planitario-SlewStarted » avant (Pianeta met son aperçu en pause pour que
    /// l'astrométrie de NINA ait la caméra ; on attend sa réponse quelques secondes au plus), « Planitario-SlewEnded » après.
    /// En-têtes : Mode (Slew, Center, CenterAndRotate), RaDeg et DecDeg (J2000), Hip, Designation, Magnitude (étoile du catalogue
    /// à moins de 30″ de la cible, sinon Hip = 0), CollimationStar (étoile de la liste de collimation), Success (fin seulement).
    /// Planitario écoute « Pianeta-CollimationStar » : l'étoile pointée par Pianeta est sélectionnée sur la carte.
    /// </summary>
    internal static class PluginMessages {

        public const string SlewStarted = "Planitario-SlewStarted";
        public const string SlewEnded = "Planitario-SlewEnded";
        public const string PianetaCollimationStar = "Pianeta-CollimationStar";

        private static IMessageBroker broker;
        private static Guid senderId;
        private static readonly Subscriber subscriber = new Subscriber();

        /// <summary>Étoile pointée par Pianeta (levé sur le fil de l'interface).</summary>
        public static event Action<PianetaStar> PianetaStarPointed;

        public static void Initialize(IMessageBroker messageBroker, Guid pluginId) {
            broker = messageBroker;
            senderId = pluginId;
            if (broker == null) return;
            try { broker.Subscribe(PianetaCollimationStar, subscriber); } catch (Exception ex) { Logger.Warning($"Planitario : abonnement aux messages de Pianeta impossible ({ex.Message})"); }
        }

        public static void Teardown() {
            try { broker?.Unsubscribe(PianetaCollimationStar, subscriber); } catch (Exception) { }
        }

        /// <summary>En-têtes d'un pointage : la cible est-elle une étoile du catalogue, et de la liste de collimation ?</summary>
        public static Dictionary<string, object> TargetHeaders(double raDeg, double decDeg, SlewMode mode) {
            var h = new Dictionary<string, object> {
                ["Mode"] = mode.ToString(),
                ["RaDeg"] = raDeg,
                ["DecDeg"] = decDeg,
                ["Hip"] = 0,
                ["Designation"] = string.Empty,
                ["Magnitude"] = double.NaN,
                ["CollimationStar"] = false
            };
            try {
                var cat = StarCatalog.Instance;
                var target = Vec3.FromSpherical(raDeg * SkyMath.Deg, decDeg * SkyMath.Deg);
                double limit = Math.Cos(30 * SkyMath.ArcSec);
                int n = cat.CountBrighterThan(6.5);
                int best = -1;
                double bestDot = limit;
                for (int i = 0; i < n; i++) {
                    double d = cat.J2000[i].Dot(target);
                    if (d > bestDot) { bestDot = d; best = i; }
                }
                if (best >= 0) {
                    h["Hip"] = cat.Hip[best];
                    h["Designation"] = cat.Designation[best] ?? string.Empty;
                    h["Magnitude"] = (double)cat.Mag[best];
                    h["CollimationStar"] = CollimationStars.Contains(cat.Hip[best]);
                }
            } catch (Exception ex) {
                Logger.Debug($"Planitario : identification de la cible impossible ({ex.Message})");
            }
            return h;
        }

        /// <summary>Publie un message et attend les abonnés au plus « wait » (Pianeta met son aperçu en pause).</summary>
        public static async Task PublishAsync(string topic, string name, IDictionary<string, object> headers, TimeSpan wait) {
            if (broker == null) return;
            var m = new Message(senderId, topic, name ?? string.Empty);
            foreach (var kv in headers) m.CustomHeaders[kv.Key] = kv.Value;
            try {
                var publish = broker.Publish(m);
                if (await Task.WhenAny(publish, Task.Delay(wait)) != publish) Logger.Info($"Planitario : {topic} sans réponse des abonnés après {wait.TotalSeconds:0} s");
                else await publish;
            } catch (Exception ex) {
                Logger.Warning($"Planitario : message {topic} non envoyé ({ex.Message})");
            }
        }

        private sealed class Subscriber : ISubscriber {
            public Task OnMessageReceived(IMessage message) {
                try {
                    var h = message.CustomHeaders ?? new Dictionary<string, object>();
                    object Get(string k) => h.TryGetValue(k, out var v) ? v : null;
                    double D(string k) { try { return Get(k) is object v ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : double.NaN; } catch (Exception) { return double.NaN; } }
                    var star = new PianetaStar {
                        Name = message.Content as string ?? string.Empty,
                        Designation = Get("Designation") as string ?? string.Empty,
                        Hip = Get("Hip") is object hip ? Convert.ToInt32(hip, CultureInfo.InvariantCulture) : 0,
                        RaDeg = D("RaDeg"),
                        DecDeg = D("DecDeg"),
                        Centered = Get("Centered") is bool c && c
                    };
                    Logger.Info($"Planitario : Pianeta a pointé {star.Label}");
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() => PianetaStarPointed?.Invoke(star)));
                } catch (Exception ex) {
                    Logger.Warning($"Planitario : message de Pianeta illisible ({ex.Message})");
                }
                return Task.CompletedTask;
            }
        }

        private sealed class Message : IMessage {
            public Message(Guid sender, string topic, object content) { SenderId = sender; Topic = topic; Content = content; }
            public Guid SenderId { get; }
            public string Sender => "Planitario";
            public DateTimeOffset SentAt { get; } = DateTimeOffset.UtcNow;
            public Guid MessageId { get; } = Guid.NewGuid();
            public DateTimeOffset? Expiration { get; } = DateTimeOffset.UtcNow.AddMinutes(5);
            public Guid? CorrelationId => null;
            public int Version => 1;
            public IDictionary<string, object> CustomHeaders { get; } = new Dictionary<string, object>();
            public string Topic { get; }
            public object Content { get; }
        }
    }
}
