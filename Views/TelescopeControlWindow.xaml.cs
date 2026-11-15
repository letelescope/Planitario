using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using Planitario.Core;
using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>
    /// Outils › Contrôle télescope : raquette (N, S, E, O maintenus enfoncés), stop, suivi, parcage,
    /// et pointage vers des coordonnées Alt/Az ou AD/Déc. Tout passe par le médiateur télescope de NINA,
    /// qui applique les réglages du profil (inversion des axes, système de coordonnées de la monture…).
    /// </summary>
    public partial class TelescopeControlWindow : Window {

        private const double SiderealDegPerSec = 15.041067 / 3600.0;

        private readonly SkyMapControl map;
        private readonly DispatcherTimer timer;
        private readonly List<double> rates = new List<double>();
        private string ratesKey;
        private CancellationTokenSource slewCts;
        private bool moving;

        // Parcage, déparcage ou pointage en cours : seul Stop reste actif
        private bool busy;

        /// <summary>Verrouille les commandes pendant un parcage ou un pointage (Stop reste disponible pour l'interrompre).</summary>
        private void SetBusy(bool value) {
            busy = value;
            if (busy) {
                StopAxes();
                foreach (var b in new Button[] { NorthButton, SouthButton, EastButton, WestButton, TrackingButton, ParkButton, SlewButton }) b.IsEnabled = false;
                RateBox.IsEnabled = CoordModeBox.IsEnabled = false;
            } else {
                RateBox.IsEnabled = CoordModeBox.IsEnabled = true;
                UpdateStatus();
            }
        }

        // Suivi en temps réel : pendant un mouvement (et quelques secondes après), la position est lue
        // directement sur la monture 4 fois par seconde, pour la fenêtre et pour le réticule de la carte.
        private readonly DispatcherTimer liveTimer;
        private DateTime liveUntilUtc = DateTime.MinValue;
        private bool liveReading;

        public TelescopeControlWindow(SkyMapControl map) {
            InitializeComponent();
            this.map = map;

            foreach (var b in new[] { NorthButton, SouthButton, EastButton, WestButton }) {
                b.PreviewMouseLeftButtonDown += Pad_Down;
                b.PreviewMouseLeftButtonUp += Pad_Up;
                b.LostMouseCapture += (s, e) => StopAxes();
            }

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (s, e) => { if (!LiveActive) UpdateStatus(); };
            liveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            liveTimer.Tick += async (s, e) => await LiveTick();
            Loaded += (s, e) => {
                UpdateStatus();
                FillFromMount(quiet: true);
                timer.Start();
                liveTimer.Interval = TimeSpan.FromMilliseconds(500);
                liveTimer.Start();
            };
            Closed += (s, e) => {
                timer.Stop();
                liveTimer.Stop();
                StopAxes();   // jamais de mouvement manuel qui continue après la fermeture
            };
        }

        private static ITelescopeMediator Mediator => PlanitarioPlugin.Current?.Telescope;

        private static NINA.Equipment.Equipment.MyTelescope.TelescopeInfo Info {
            get { try { return Mediator?.GetInfo(); } catch { return null; } }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        #region État

        private void UpdateStatus() {
            var info = Info;
            bool connected = info?.Connected == true;
            foreach (var b in new Button[] { NorthButton, SouthButton, EastButton, WestButton, TrackingButton, ParkButton, SlewButton }) b.IsEnabled = connected;

            if (!connected) {
                StatusText.Text = "Monture non connectée. Connecte-la dans l'onglet Équipement de NINA.";
                return;
            }

            UpdateRates(info);
            var j2000 = info.Coordinates?.Transform(Epoch.J2000);
            string pos = j2000 != null
                ? $"AD {SkyMath.FormatRa(j2000.RADegrees * SkyMath.Deg)}   Déc {SkyMath.FormatDms(j2000.Dec * SkyMath.Deg)}"
                : "Position inconnue";
            string state = info.AtPark ? "parquée"
                         : info.Slewing ? "en mouvement"
                         : info.TrackingEnabled ? "suivi actif" : "suivi arrêté";
            StatusText.Text = $"{pos}\nAlt {info.Altitude:0.00}°   Az {info.Azimuth:0.00}°   Côté {SideName(info.SideOfPier)}   Monture {state}";

            TrackingText.Text = info.TrackingEnabled ? "Arrêter le suivi" : "Démarrer le suivi";
            ParkText.Text = info.AtPark ? "Déparquer" : "Parquer";
            if (busy) {
                // Parcage ou pointage en cours : les boutons restent grisés jusqu'à la fin
                foreach (var b in new Button[] { NorthButton, SouthButton, EastButton, WestButton, TrackingButton, ParkButton, SlewButton }) b.IsEnabled = false;
                return;
            }
            TrackingButton.IsEnabled = info.CanSetTrackingEnabled && !info.AtPark;
            ParkText.Text = info.AtPark ? "Déparquer" : "Parquer";
            ParkButton.IsEnabled = info.CanPark || info.AtPark;
            foreach (var b in new[] { NorthButton, SouthButton }) b.IsEnabled = info.CanMoveSecondaryAxis && !info.AtPark;
            foreach (var b in new[] { EastButton, WestButton }) b.IsEnabled = info.CanMovePrimaryAxis && !info.AtPark;
            SlewButton.IsEnabled = info.CanSlew && !info.AtPark;
        }

        private static string SideName(PierSide side) =>
            side == PierSide.pierEast ? "est" : side == PierSide.pierWest ? "ouest" : "inconnu";

        /// <summary>
        /// Vitesses proposées : multiples de la vitesse sidérale acceptés par la monture
        /// (plages données par le pilote), plus la vitesse maximale.
        /// </summary>
        private void UpdateRates(NINA.Equipment.Equipment.MyTelescope.TelescopeInfo info) {
            var ranges = (info.PrimaryAxisRates ?? new List<(double, double)>()).ToList();
            string key = string.Join(";", ranges.Select(r => $"{r.Item1}-{r.Item2}"));
            if (key == ratesKey && rates.Count > 0) return;
            ratesKey = key;

            double previous = RateBox.SelectedIndex >= 0 && RateBox.SelectedIndex < rates.Count ? rates[RateBox.SelectedIndex] : 16 * SiderealDegPerSec;
            rates.Clear();
            bool Accepted(double v) => ranges.Count == 0 || ranges.Any(r => v >= r.Item1 - 1e-9 && v <= r.Item2 + 1e-9);
            foreach (double m in new[] { 0.5, 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 800 }) {
                double v = m * SiderealDegPerSec;
                if (Accepted(v)) rates.Add(v);
            }
            double max = ranges.Count > 0 ? ranges.Max(r => r.Item2) : 0;
            if (max > 0 && (rates.Count == 0 || max > rates[rates.Count - 1] * 1.05)) rates.Add(max);
            if (rates.Count == 0) rates.Add(16 * SiderealDegPerSec);   // le pilote n'annonce rien : vitesse prudente

            RateBox.Items.Clear();
            foreach (var v in rates) RateBox.Items.Add(RateLabel(v));
            int best = 0;
            for (int i = 1; i < rates.Count; i++) if (Math.Abs(rates[i] - previous) < Math.Abs(rates[best] - previous)) best = i;
            RateBox.SelectedIndex = best;
        }

        private static string RateLabel(double degPerSec) {
            double x = degPerSec / SiderealDegPerSec;
            string mult = x < 10 ? $"{x:0.#}×" : $"{x:0}×";
            return degPerSec >= 0.1 ? $"{mult}  ({degPerSec:0.0#}°/s)" : $"{mult}  ({degPerSec * 3600:0}\"/s)";
        }

        private double SelectedRate => RateBox.SelectedIndex >= 0 && RateBox.SelectedIndex < rates.Count ? rates[RateBox.SelectedIndex] : 16 * SiderealDegPerSec;

        #endregion

        #region Position en temps réel

        // La position est lue directement sur la monture tant que la fenêtre est ouverte :
        // toutes les 0,5 s au repos, toutes les 0,25 s pendant un mouvement (et 3 s après).
        private bool LiveActive => moving || DateTime.UtcNow < liveUntilUtc;

        /// <summary>Début d'un mouvement : lecture rapide immédiate, sans attendre le prochain tic.</summary>
        private void StartLive(double seconds = 3600) {
            MarkMoveStart();
            var until = DateTime.UtcNow.AddSeconds(seconds);
            if (until > liveUntilUtc) liveUntilUtc = until;
            liveTimer.Interval = TimeSpan.FromMilliseconds(250);
            if (!liveTimer.IsEnabled) liveTimer.Start();
            _ = LiveTick();
        }

        /// <summary>Fin d'un mouvement : encore 3 s de lecture rapide, le temps que NINA se mette à jour.</summary>
        private void EndLive() => liveUntilUtc = DateTime.UtcNow.AddSeconds(3);

        private int liveFailures;

        // Contrôle de la lecture directe pendant un mouvement : si elle reste figée alors que NINA voit la
        // monture bouger, on l'abandonne au profit de la position de NINA
        private (double ra, double dec)? moveStartLive, moveStartNina;
        private DateTime moveStartUtc;

        private void MarkMoveStart() {
            moveStartUtc = DateTime.UtcNow;
            moveStartLive = null;
            moveStartNina = NinaActions.NinaPosition();
        }

        private static double SepArcsec((double ra, double dec) a, (double ra, double dec) b) {
            var va = Vec3.FromSpherical(a.ra * SkyMath.Deg, a.dec * SkyMath.Deg);
            var vb = Vec3.FromSpherical(b.ra * SkyMath.Deg, b.dec * SkyMath.Deg);
            return Math.Acos(Math.Max(-1, Math.Min(1, va.Dot(vb)))) / SkyMath.ArcSec;
        }

        private async Task LiveTick() {
            if (!LiveActive && liveTimer.Interval.TotalMilliseconds < 400) liveTimer.Interval = TimeSpan.FromMilliseconds(500);
            if (liveReading) return;   // la lecture précédente n'est pas finie
            liveReading = true;
            try {
                var p = await Task.Run(() => NinaActions.ReadLivePosition());
                var nina = NinaActions.NinaPosition();

                if (p.HasValue && moving) {
                    var live = (p.Value.raDeg, p.Value.decDeg);
                    if (moveStartLive == null) moveStartLive = live;
                    // Pendant le mouvement, NINA voit la monture se déplacer nettement (plus d'1') mais la lecture
                    // directe beaucoup moins (moins d'un cinquième) : elle est inutilisable avec ce pilote
                    // (cas du simulateur EQMOD), on passe définitivement à la position de NINA
                    if (nina.HasValue && moveStartNina.HasValue) {
                        double ninaMove = SepArcsec(nina.Value, moveStartNina.Value);
                        double liveMove = SepArcsec(live, moveStartLive.Value);
                        if (ninaMove > 60 && liveMove < 0.2 * ninaMove) {
                            NinaActions.DisableLive($"la monture a bougé de {ninaMove / 60:0.#}' selon NINA mais de {liveMove / 60:0.#}' en lecture directe");
                            p = null;
                        }
                    }
                }

                if (p.HasValue) {
                    liveFailures = 0;
                    var (ra, dec, alt, az) = p.Value;
                    map.TelescopeJ2000 = Vec3.FromSpherical(ra * SkyMath.Deg, dec * SkyMath.Deg);
                    if (LiveActive) {
                        StatusText.Text = $"AD {SkyMath.FormatRa(ra * SkyMath.Deg)}   Déc {SkyMath.FormatDms(dec * SkyMath.Deg)}\nAlt {alt:0.00}°   Az {az:0.00}°   Monture en mouvement (lecture directe)";
                    }
                } else {
                    // Lecture directe impossible : position de NINA, mise à jour à son rythme
                    if (++liveFailures == 1 && !NinaActions.LiveDisabled) Logger.Debug("Planitario : lecture directe impossible, position de NINA utilisée");
                    if (nina.HasValue) map.TelescopeJ2000 = Vec3.FromSpherical(nina.Value.raDeg * SkyMath.Deg, nina.Value.decDeg * SkyMath.Deg);
                    if (!LiveActive) UpdateStatus();
                    else if (nina.HasValue) {
                        StatusText.Text = $"AD {SkyMath.FormatRa(nina.Value.raDeg * SkyMath.Deg)}   Déc {SkyMath.FormatDms(nina.Value.decDeg * SkyMath.Deg)}\nMonture en mouvement (position NINA, mise à jour toutes les 2 s environ)";
                    }
                }
            } finally {
                liveReading = false;
            }
        }

        #endregion

        #region Raquette

        // Comme dans l'onglet Monture de NINA : N = axe secondaire +, S = −, E = axe primaire +, O = −
        private void Pad_Down(object sender, MouseButtonEventArgs e) {
            if (!(sender is Button b) || Mediator == null || busy) return;
            double rate = SelectedRate;
            try {
                switch (b.Tag as string) {
                    case "N": Mediator.MoveAxis(TelescopeAxes.Secondary, rate); break;
                    case "S": Mediator.MoveAxis(TelescopeAxes.Secondary, -rate); break;
                    case "E": Mediator.MoveAxis(TelescopeAxes.Primary, rate); break;
                    case "W": Mediator.MoveAxis(TelescopeAxes.Primary, -rate); break;
                }
                moving = true;
                StartLive();
            } catch (Exception ex) {
                Message($"Mouvement refusé par la monture : {ex.Message}");
                Logger.Error($"Planitario : déplacement manuel impossible : {ex.Message}");
            }
        }

        private void Pad_Up(object sender, MouseButtonEventArgs e) => StopAxes();

        private void StopAxes() {
            if (!moving) return;
            moving = false;
            EndLive();
            try {
                Mediator?.MoveAxis(TelescopeAxes.Primary, 0);
                Mediator?.MoveAxis(TelescopeAxes.Secondary, 0);
            } catch (Exception ex) {
                Logger.Error($"Planitario : arrêt du mouvement manuel : {ex.Message}");
            }
        }

        private void Stop_Click(object sender, RoutedEventArgs e) {
            try {
                slewCts?.Cancel();
                moving = true;
                StopAxes();
                Mediator?.StopSlew();
                EndLive();
                Message("Monture arrêtée.");
            } catch (Exception ex) {
                Message($"Arrêt : {ex.Message}");
            }
        }

        private void Tracking_Click(object sender, RoutedEventArgs e) {
            var info = Info;
            if (info == null) return;
            try {
                bool ok = Mediator.SetTrackingEnabled(!info.TrackingEnabled);
                Message(ok ? (info.TrackingEnabled ? "Suivi arrêté." : "Suivi démarré.") : "La monture a refusé le changement de suivi.");
            } catch (Exception ex) {
                Message($"Suivi : {ex.Message}");
            }
            UpdateStatus();
        }

        private async void Park_Click(object sender, RoutedEventArgs e) {
            var info = Info;
            if (info == null) return;
            bool unpark = info.AtPark;
            SetBusy(true);
            slewCts?.Cancel();
            slewCts = new CancellationTokenSource();
            var token = slewCts.Token;
            Message(unpark ? "Déparcage…" : "Parcage en cours…");
            StartLive();
            try {
                bool ok = unpark
                    ? await Task.Run(() => Mediator.UnparkTelescope(null, token))
                    : await Task.Run(() => Mediator.ParkTelescope(null, token));
                Message(ok ? (unpark ? "Monture déparquée." : "Monture parquée.") : (unpark ? "Déparcage impossible." : "Parcage impossible."));
            } catch (OperationCanceledException) {
                Message("Parcage annulé.");
            } catch (Exception ex) {
                Message($"Parcage : {ex.Message}");
            }
            EndLive();
            SetBusy(false);
        }

        #endregion

        #region Pointage vers des coordonnées

        private bool AltAzMode => CoordModeBox.SelectedIndex != 1;

        private void CoordMode_Changed(object sender, SelectionChangedEventArgs e) {
            if (Label1 == null) return;   // pendant InitializeComponent
            Label1.Text = AltAzMode ? "Alt" : "AD";
            Label2.Text = AltAzMode ? "Az" : "Déc";
            U1.Text = AltAzMode ? "°" : "h";
            FillFromMount(quiet: true);
        }

        private void FillCurrent_Click(object sender, RoutedEventArgs e) => FillFromMount(quiet: false);

        private void FillFromMount(bool quiet) {
            var info = Info;
            if (info == null || !info.Connected) {
                if (!quiet) Message("Monture non connectée.");
                return;
            }
            if (AltAzMode) {
                SetFields(info.Altitude, info.Azimuth);
            } else {
                var j = info.Coordinates?.Transform(Epoch.J2000);
                if (j != null) SetFields(j.RADegrees / 15.0, j.Dec);
            }
        }

        private void FillSelection_Click(object sender, RoutedEventArgs e) {
            var sel = map.Selection;
            if (sel == null) { Message("Aucun objet sélectionné dans Planitario."); return; }
            var pos = map.SelectionJ2000();
            if (AltAzMode) {
                var (az, alt) = map.HorizontalOf(pos);
                SetFields(alt / SkyMath.Deg, az / SkyMath.Deg);
                Message($"{sel.Name} : position actuelle (Alt/Az à cet instant).");
            } else {
                SetFields(pos.Lon / SkyMath.Deg / 15.0, pos.Lat / SkyMath.Deg);
                Message($"{sel.Name} : coordonnées J2000.");
            }
        }

        private void SetFields(double first, double second) {
            Split(first, A1, A2, A3);
            Split(second, B1, B2, B3);
        }

        private static void Split(double v, TextBox d, TextBox m, TextBox s) {
            bool neg = v < 0;
            double a = Math.Abs(v);
            int deg = (int)a;
            int min = (int)((a - deg) * 60);
            double sec = Math.Round(((a - deg) * 60 - min) * 60, 1);
            if (sec >= 60) { sec = 0; min++; }
            if (min >= 60) { min = 0; deg++; }
            d.Text = (neg ? "-" : "") + deg.ToString(CultureInfo.InvariantCulture);
            m.Text = min.ToString(CultureInfo.InvariantCulture);
            s.Text = sec.ToString("0.#", CultureInfo.CurrentCulture);
        }

        private static bool Join(TextBox d, TextBox m, TextBox s, out double value) {
            value = 0;
            bool P(string t, out double v) =>
                double.TryParse((t ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            string dt = d.Text?.Trim() ?? "";
            if (!P(dt, out double dd)) return false;
            if (!P(string.IsNullOrWhiteSpace(m.Text) ? "0" : m.Text, out double mm) || mm < 0 || mm >= 60) return false;
            if (!P(string.IsNullOrWhiteSpace(s.Text) ? "0" : s.Text, out double ss) || ss < 0 || ss >= 60) return false;
            bool neg = dt.StartsWith("-");
            value = Math.Abs(dd) + mm / 60.0 + ss / 3600.0;
            if (neg) value = -value;
            return true;
        }

        private async void Slew_Click(object sender, RoutedEventArgs e) {
            var info = Info;
            if (info == null || !info.Connected) { Message("Monture non connectée."); return; }
            if (info.AtPark) { Message("La monture est parquée : déparque-la d'abord."); return; }
            if (!Join(A1, A2, A3, out double first) || !Join(B1, B2, B3, out double second)) {
                Message("Coordonnées invalides : vérifie les degrés (ou heures), minutes (0–59) et secondes (0–59).");
                return;
            }

            (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            Func<CancellationToken, Task<bool>> slew;
            string target;
            if (AltAzMode) {
                double alt = first, az = ((second % 360) + 360) % 360;
                if (alt < 0 || alt > 90) { Message("La hauteur doit être comprise entre 0° et 90°."); return; }
                var topo = new TopocentricCoordinates(Angle.ByDegree(az), Angle.ByDegree(alt),
                                                      Angle.ByDegree(site.latitude), Angle.ByDegree(site.longitude), site.elevation);
                slew = t => Mediator.SlewToTopocentricCoordinates(topo, t);
                target = $"Alt {alt:0.00}° Az {az:0.00}°";
            } else {
                double raH = ((first % 24) + 24) % 24, dec = second;
                if (dec < -90 || dec > 90) { Message("La déclinaison doit être comprise entre -90° et +90°."); return; }
                // Refus d'un pointage sous l'horizon (mathématique)
                var (_, altNow) = map.HorizontalOf(Vec3.FromSpherical(raH * 15 * SkyMath.Deg, dec * SkyMath.Deg));
                if (altNow < 0) { Message("Cette position est actuellement sous l'horizon : pointage refusé."); return; }
                var coords = new Coordinates(raH * 15.0, dec, Epoch.J2000, Coordinates.RAType.Degrees);
                slew = t => Mediator.SlewToCoordinatesAsync(coords, t);
                target = $"AD {raH:0.000} h Déc {dec:0.00}°";
            }

            slewCts?.Cancel();
            slewCts = new CancellationTokenSource();
            var token = slewCts.Token;
            SetBusy(true);
            Message($"Pointage vers {target}…");
            StartLive();
            try {
                bool ok = await Task.Run(() => slew(token));
                Message(ok ? $"Pointage terminé ({target})." : "Le pointage a échoué (voir le journal de NINA).");
            } catch (OperationCanceledException) {
                Message("Pointage annulé.");
            } catch (Exception ex) {
                Message($"Pointage : {ex.Message}");
            }
            EndLive();
            SetBusy(false);
        }

        #endregion

        private void Message(string text) => MessageText.Text = text;
    }
}
