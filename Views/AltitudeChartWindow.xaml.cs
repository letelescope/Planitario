using Planitario.Core;
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>
    /// Outils › Courbe de hauteur : hauteur de l'objet sélectionné pendant la nuit affichée dans Planitario,
    /// avec crépuscules, horizon local, hauteur minimale, méridien, retournement et Lune.
    /// Suit la sélection et la date de la fenêtre principale.
    /// </summary>
    public partial class AltitudeChartWindow : Window {

        private const int StepMinutes = 5;

        private readonly SkyMapControl map;
        private readonly DispatcherTimer nowTimer;
        private AltitudeChartData data;
        private string objectName;
        private DateTime nightKey;

        private readonly PlanitarioWindow main;
        private bool updatingFrameControls;

        public AltitudeChartWindow(SkyMapControl map, PlanitarioWindow main) {
            InitializeComponent();
            this.map = map;
            this.main = main;
            if (main != null) {
                main.FrameSettingsChanged += OnMainFrameSettingsChanged;
                main.ActionStatusChanged += OnActionStatus;
            }
            map.ViewChanged += OnFrameChanged;          // cadre déplacé (carte, glissé de l'aperçu, pointage)
            Preview.PanChanged += OnPreviewPan;
            // Fenêtre haute (courbe + aperçu) : réduite si l'écran est plus petit
            Height = Math.Min(Height, SystemParameters.WorkArea.Height * 0.95);
            Chart.HoverChanged += (s, i) => ShowHover(i);
            map.SelectionChanged += OnMapChanged;
            map.TimeChanged += OnMapChanged;
            map.DisplayChanged += OnMapChanged;          // horizon local affiché ou masqué : durées recalculées
            map.FrameRotationChanged += OnFrameChanged;

            // La ligne « maintenant » avance toute seule
            nowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            nowTimer.Tick += (s, e) => {
                if (map.CurrentNight.SunsetUtc != nightKey) { Refresh(); return; }   // nouvelle nuit
                if (data == null) return;
                data.NowUtc = map.CurrentTimeUtc;
                Chart.Data = data;
            };

            Loaded += (s, e) => { UpdateFrameControls(); Refresh(); nowTimer.Start(); };
            Closed += (s, e) => {
                nowTimer.Stop();
                map.SelectionChanged -= OnMapChanged;
                map.TimeChanged -= OnMapChanged;
                map.DisplayChanged -= OnMapChanged;
                map.FrameRotationChanged -= OnFrameChanged;
                if (main != null) {
                    main.FrameSettingsChanged -= OnMainFrameSettingsChanged;
                    main.ActionStatusChanged -= OnActionStatus;
                }
                map.ViewChanged -= OnFrameChanged;
                previewCts?.Cancel();
            };
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        // Le changement d'heure simulée arrive souvent par rafales (boutons ±10 min) : on regroupe
        private bool refreshPending;

        private void OnMapChanged(object sender, EventArgs e) {
            if (refreshPending) return;
            refreshPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { refreshPending = false; Refresh(); }));
        }

        /// <summary>Fenêtre déjà ouverte et rappelée : l'aperçu est simplement remis à jour.</summary>
        internal void FollowSelection() => _ = RefreshPreview();

        private void Option_Changed(object sender, RoutedEventArgs e) => Refresh();

        private void MinAltBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) Refresh();
        }

        private void MinAltBox_LostFocus(object sender, RoutedEventArgs e) {
            if (data == null || Math.Abs(ReadMinAlt() - data.MinAltDeg) > 1e-9) Refresh();
        }

        private double ReadMinAlt() =>
            double.TryParse(MinAltBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                ? Math.Max(0, Math.Min(80, v)) : 30;

        private void Refresh() {
            var sel = map.Selection;
            if (sel == null) {
                data = null;
                Chart.Data = null;
                ObjectText.Text = "Aucun objet sélectionné";
                Preview.Set(null, 1.5, 0, "Sélectionne un objet pour voir son aperçu.");
                PreviewText.Text = string.Empty;
                previewKey = null;
                SummaryText.Text = "Sélectionne une étoile, un objet du ciel profond, la Lune ou une planète dans Planitario : sa courbe s'affiche ici.";
                HoverText.Text = string.Empty;
                return;
            }

            try {
                data = Compute(sel);
            } catch (Exception ex) {
                data = null;
                Chart.Data = null;
                SummaryText.Text = $"Calcul impossible : {ex.Message}";
                return;
            }
            objectName = sel.Name;
            Chart.Data = data;
            _ = RefreshPreview();
            ObjectText.Text = sel.Name;
            SummaryText.Text = Summary();
            HoverText.Text = string.Empty;
        }

        private AltitudeChartData Compute(SkySelection sel) {
            (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            var night = map.CurrentNight;
            nightKey = night.SunsetUtc;
            DateTime start = night.SunsetUtc.AddMinutes(-45), end = night.SunriseUtc.AddMinutes(45);
            DateTime middle = night.SunsetUtc + TimeSpan.FromTicks((night.SunriseUtc - night.SunsetUtc).Ticks / 2);
            bool refraction = map.Display.Refraction;
            var hrz = map.ActiveHorizon;   // horizon local seulement s'il est affiché
            bool withMoon = MoonBox.IsChecked == true;

            // Direction de l'objet dans le repère horizontal, avant réfraction
            Func<DateTime, Mat3, Vec3> objectAt;
            Vec3 ofDate = default;
            if (sel.BodyKey != null) {
                string key = sel.BodyKey;
                objectAt = (t, m) => SolarSystem.HorizonDirection(SolarSystem.ComputeOne(key, t), m);
            } else {
                ofDate = SkyMath.Precession(SkyMath.JulianDate(middle)).Apply(sel.J2000);
                var od = ofDate;
                objectAt = (t, m) => m.Apply(od);
            }

            var d = new AltitudeChartData {
                MinAltDeg = ReadMinAlt(),
                HasLocalHorizon = hrz != null,
                NowUtc = map.CurrentTimeUtc
            };

            for (var t = start; t <= end; t = t.AddMinutes(StepMinutes)) {
                var m = NightPlanner.DateToHorizon(t, site.latitude, site.longitude);
                var h = objectAt(t, m);
                var ha = refraction && h.Z > -0.04 ? SkyMath.ApplyRefraction(h) : h;
                double az = Math.Atan2(h.Y, h.X); if (az < 0) az += 2 * Math.PI;
                double sunAlt = m.Apply(NightPlanner.SunOfDate(SkyMath.JulianDate(t))).Lat / SkyMath.Deg;
                double horizonAlt = hrz != null ? Math.Max(0, hrz.AltitudeAt(az)) / SkyMath.Deg : 0;

                double moonAlt = double.NaN, moonSep = double.NaN;
                var moon = SolarSystem.ComputeOne("moon", t);
                if (moon != null) {
                    var mh = SolarSystem.HorizonDirection(moon, m);
                    moonSep = Math.Acos(Math.Max(-1, Math.Min(1, mh.Dot(h)))) / SkyMath.Deg;
                    if (mh.Z < 0) moonSep = double.NaN;   // Lune couchée : pas de gêne
                    if (withMoon) {
                        var mha = refraction && mh.Z > -0.04 ? SkyMath.ApplyRefraction(mh) : mh;
                        moonAlt = mha.Lat / SkyMath.Deg;
                    }
                }
                d.Samples.Add(new AltitudeSample(t, ha.Lat / SkyMath.Deg, az / SkyMath.Deg, sunAlt, moonAlt, horizonAlt, moonSep));
            }

            // Passage au méridien : exact pour un objet fixe, point le plus haut pour la Lune et les planètes
            DateTime? transit = null;
            if (sel.BodyKey == null) {
                transit = NightPlanner.TransitUtc(ofDate, middle, site.longitude);
            } else {
                int best = 0;
                for (int i = 1; i < d.Samples.Count; i++) if (d.Samples[i].AltDeg > d.Samples[best].AltDeg) best = i;
                if (best > 0 && best < d.Samples.Count - 1) transit = d.Samples[best].Utc;
            }
            if (transit.HasValue && transit.Value >= start && transit.Value <= end) {
                d.TransitUtc = transit;
                // Retournement seulement si l'objet est au-dessus de l'horizon au passage
                double transitAlt = d.Samples[Math.Max(0, Math.Min(d.Samples.Count - 1, (int)Math.Round((transit.Value - start).TotalMinutes / StepMinutes)))].AltDeg;
                if (transitAlt > 0) {
                    var flip = PlanitarioPlugin.Current?.MeridianFlip ?? FlipSettings.Default;
                    d.FlipStartUtc = flip.StartUtc(transit.Value);
                    d.FlipEndUtc = flip.EndUtc(transit.Value);
                }
            }

            var (illum, waxing) = SolarSystem.MoonPhase(middle);
            d.MoonLabel = $"Lune {illum * 100:0} %";
            moonPhaseText = $"{SolarSystem.MoonPhaseName(illum, waxing)}, éclairée à {illum * 100:0} %";
            return d;
        }

        private string moonPhaseText;

        /// <summary>Créneau exploitable pendant la nuit astronomique, Lune, méridien et retournement.</summary>
        private string Summary() {
            var s = data.Samples;
            DateTime? first = null, last = null;
            int usable = 0, usableDark = 0;
            double maxAlt = double.MinValue; DateTime maxAt = s[0].Utc;
            double closestMoon = double.NaN;
            foreach (var smp in s) {
                bool dark = smp.SunAltDeg <= NightPlanner.AstroAltDeg;
                if (dark && smp.AltDeg > maxAlt) { maxAlt = smp.AltDeg; maxAt = smp.Utc; }
                if (!Chart.Usable(smp)) continue;
                usable++;
                if (!dark) continue;
                usableDark++;
                if (first == null) first = smp.Utc;
                last = smp.Utc;
                if (!double.IsNaN(smp.MoonSeparationDeg) && (double.IsNaN(closestMoon) || smp.MoonSeparationDeg < closestMoon)) closestMoon = smp.MoonSeparationDeg;
            }
            string T(DateTime t) => t.ToLocalTime().ToString("HH'h'mm");
            string Dur(int n) { var ts = TimeSpan.FromMinutes(n * StepMinutes); return $"{(int)ts.TotalHours} h {ts.Minutes:00}"; }

            var night = map.CurrentNight;
            string nightText = night.AstroStartUtc.HasValue
                ? $"Nuit astronomique du {night.AstroStartUtc.Value.ToLocalTime():dd/MM} {T(night.AstroStartUtc.Value)} au {T(night.AstroEndUtc ?? night.SunriseUtc)}"
                : $"Pas de nuit astronomique (Soleil couché de {T(night.SunsetUtc)} à {T(night.SunriseUtc)})";

            string usableText;
            if (usableDark > 0) {
                usableText = $"Exploitable de nuit (au-dessus de {data.MinAltDeg:0}°" + (data.HasLocalHorizon ? " et de l'horizon local" : "") +
                             $") : {T(first.Value)} – {T(last.Value)}, {Dur(usableDark)} en tout";
                if (usable > usableDark) usableText += $" ({Dur(usable)} en comptant les crépuscules)";
                usableText += $". Hauteur max. de nuit {maxAlt:0}° à {T(maxAt)}.";
            } else if (usable > 0) {
                usableText = $"Au-dessus de {data.MinAltDeg:0}° seulement pendant les crépuscules ({Dur(usable)}).";
            } else {
                usableText = $"Ne dépasse pas {data.MinAltDeg:0}°" + (data.HasLocalHorizon ? " ni l'horizon local" : "") + " cette nuit.";
            }

            string transitText = data.TransitUtc.HasValue
                ? $"Méridien {T(data.TransitUtc.Value)}" + (data.FlipStartUtc.HasValue ? $", retournement {T(data.FlipStartUtc.Value)} – {T(data.FlipEndUtc.Value)}. " : ". ")
                : "Pas de passage au méridien pendant la nuit. ";
            string moonText = $"Lune : {moonPhaseText}" +
                              (double.IsNaN(closestMoon) ? (usableDark > 0 ? ", couchée pendant le créneau." : ".") : $", à {closestMoon:0}° au plus près pendant le créneau.");
            return $"{nightText}. {usableText}\n{transitText}{moonText}";
        }

        #region Réglages du cadre (rotation, mosaïque)

        /// <summary>Recopie les réglages de la fenêtre principale dans les contrôles de droite.</summary>
        private void UpdateFrameControls() {
            if (main == null) return;
            var (rot, h, v, ov) = main.FrameSettings;
            updatingFrameControls = true;
            if (!RotationBox.IsKeyboardFocusWithin) RotationBox.Text = rot.ToString("0.#", CultureInfo.InvariantCulture);
            RotationSlider.Value = Math.Max(0, Math.Min(359, rot));
            MosaicHText.Text = h.ToString(CultureInfo.InvariantCulture);
            MosaicVText.Text = v.ToString(CultureInfo.InvariantCulture);
            MosaicOText.Text = ov.ToString("0.#", CultureInfo.InvariantCulture);
            updatingFrameControls = false;
        }

        // Changement venu de la fenêtre principale (ou d'ici) : contrôles et aperçu à jour
        private void OnMainFrameSettingsChanged(object sender, EventArgs e) {
            UpdateFrameControls();
            OnFrameChanged(sender, e);
        }

        private void RotationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (updatingFrameControls || main == null || !IsLoaded) return;
            main.SetFrameRotation(e.NewValue);
        }

        private void RotationBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) ApplyRotationBox();
        }

        private void RotationBox_LostFocus(object sender, RoutedEventArgs e) => ApplyRotationBox();

        private void ApplyRotationBox() {
            if (main == null) return;
            if (double.TryParse(RotationBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) {
                if (Math.Abs(r - main.FrameSettings.rotation) > 1e-6) main.SetFrameRotation(r);
            } else {
                UpdateFrameControls();
            }
        }

        private void Stepper_Click(object sender, RoutedEventArgs e) {
            if (main == null || !(sender is FrameworkElement fe) || !(fe.Tag is string tag)) return;
            var parts = tag.Split(':');
            if (parts.Length != 2 || !int.TryParse(parts[1], out int step)) return;
            var (_, h, v, ov) = main.FrameSettings;
            switch (parts[0]) {
                case "H": h += step; break;
                case "V": v += step; break;
                case "O": ov = Math.Round(ov) + step; break;
            }
            main.SetMosaic(h, v, ov);
        }

        #endregion

        #region Aperçu du champ

        private CancellationTokenSource previewCts;
        private string previewKey;

        // La rotation change souvent pendant un réglage au curseur : on attend qu'elle se stabilise
        private DispatcherTimer previewDelay;

        private void OnFrameChanged(object sender, EventArgs e) {
            if (previewDelay == null) {
                previewDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                previewDelay.Tick += async (s, a) => { previewDelay.Stop(); await RefreshPreview(); };
            }
            previewDelay.Stop();
            previewDelay.Start();
        }

        /// <summary>
        /// Aperçu centré sur l'objet sélectionné, à la taille du champ (cadre ou mosaïque) et à la rotation du cadre,
        /// tiré du cache Sky Survey hors ligne de NINA. Vide s'il n'y a pas d'image en cache pour cet endroit.
        /// </summary>
        private async Task RefreshPreview() {
            var sel = map.Selection;
            if (sel == null) return;
            // Le cadre (centre de la vue) s'il est sur l'objet sélectionné ; sinon l'objet lui-même :
            // un simple clic sur un objet ne déplace pas la vue, mais l'aperçu montre bien cet objet
            var (vra, vdec) = map.ViewCenterJ2000();
            var frameCenter = Vec3.FromSpherical(vra, vdec);
            var (fw, fh) = map.TotalFrameSize();
            var objectCenter = map.SelectionJ2000();
            double away = Math.Acos(Math.Max(-1, Math.Min(1, frameCenter.Dot(objectCenter)))) / SkyMath.Deg;
            previewOnFrame = away <= Math.Max(Math.Max(fw, fh) / 2, 0.05);
            var center = previewOnFrame ? frameCenter : objectCenter;
            double cra = center.Lon, cdec = center.Lat;
            double rot = map.FrameRotationDeg;
            if (fw <= 0 || fh <= 0) {
                Preview.Set(null, 1.5, rot, "Champ de la caméra inconnu : renseigne la caméra et la focale dans l'assistant de cadrage.");
                PreviewText.Text = string.Empty;
                return;
            }
            string key = $"{sel.Name}|{center.X:0.00000}|{center.Y:0.00000}|{center.Z:0.00000}|{fw:0.0000}|{fh:0.0000}|{rot:0.0}";
            if (key == previewKey) return;
            previewKey = key;

            previewCts?.Cancel();
            var cts = new CancellationTokenSource();
            previewCts = cts;
            previewCenter = center; previewRot = rot; previewFw = fw; previewFh = fh;
            string field = $"{FormatDeg(fw)} × {FormatDeg(fh)}, rotation {rot:0.#}°, centre AD {SkyMath.FormatRa(cra)} Déc {SkyMath.FormatDms(cdec)}";
            PreviewText.Text = $"Aperçu du champ {field} : calcul…";
            try {
                var res = await Task.Run(() => SkyPreview.Render(center, fw, fh, rot, 640, cts.Token), cts.Token);
                if (cts.IsCancellationRequested) return;
                string msg = res.Image == null ? res.Message : null;
                Preview.Set(res.Image, fw / fh, rot, msg);
                if (res.Image == null) {
                    PreviewText.Text = $"Aperçu du champ {field} : {res.Message}";
                } else {
                    string partial = res.Coverage < 0.98 ? $", champ couvert à {res.Coverage * 100:0} % (zones noires : pas d'image en cache)" : "";
                    PreviewText.Text = $"Aperçu du champ {field}, d'après le cache Sky Survey hors ligne de NINA ({res.ImagesUsed} image(s){partial})." +
                                       (previewOnFrame ? "" : " Centré sur l'objet : le cadre de la carte est ailleurs (glisser l'aperçu ou « Pointer et centrer » l'y amène).");
                }
            } catch (OperationCanceledException) {
            } catch (Exception ex) {
                Preview.Set(null, fw / fh, rot, "Aperçu indisponible.");
                PreviewText.Text = $"Aperçu indisponible : {ex.Message}";
            }
        }

        // Champ de l'aperçu affiché (pour convertir un glissé en déplacement sur le ciel)
        private Vec3 previewCenter;
        private double previewRot, previewFw, previewFh;
        private bool previewOnFrame = true;   // faux : aperçu centré sur l'objet, le cadre de la carte est ailleurs

        /// <summary>Glissé dans l'aperçu : le contenu suit la souris, donc le centre du cadre part à l'opposé.</summary>
        private void OnPreviewPan(object sender, (double fx, double fy, bool final) pan) {
            if (previewFw <= 0 || previewFh <= 0) return;
            var c = previewCenter.Normalized();
            double n = Math.Sqrt(c.X * c.X + c.Y * c.Y);
            var east = n < 1e-9 ? new Vec3(0, 1, 0) : new Vec3(-c.Y / n, c.X / n, 0);
            var north = new Vec3(c.Y * east.Z - c.Z * east.Y, c.Z * east.X - c.X * east.Z, c.X * east.Y - c.Y * east.X);
            double r = previewRot * SkyMath.Deg;
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            double tw = Math.Tan(previewFw * SkyMath.Deg / 2), th = Math.Tan(previewFh * SkyMath.Deg / 2);
            double u = -pan.fx * 2 * tw, v = pan.fy * 2 * th;
            var target = (c + u * right + v * up).Normalized();
            string coords = $"AD {SkyMath.FormatRa(target.Lon)} Déc {SkyMath.FormatDms(target.Lat)}";
            if (!pan.final) {
                PreviewText.Text = $"Nouveau centre du cadre : {coords} (relâcher pour valider)";
                return;
            }
            PreviewText.Text = $"Cadre déplacé : {coords}. Mise à jour de l'aperçu…";
            main?.MoveFrameTo(target);
        }

        private void SlewCenter_Click(object sender, RoutedEventArgs e) {
            if (main == null) return;
            // Pointe sur le champ montré par l'aperçu (le cadre, ou l'objet si le cadre est ailleurs)
            if (!previewOnFrame && previewFw > 0) main.MoveFrameTo(previewCenter);
            string error = main.SlewAndCenterFrame();
            if (error != null) ActionText.Text = error;
        }

        private void OnActionStatus(object sender, string text) => ActionText.Text = text;

        private static string FormatDeg(double deg) => deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}'";

        #endregion

        private void ShowHover(int i) {
            if (data == null || i < 0 || i >= data.Samples.Count) { HoverText.Text = string.Empty; return; }
            var smp = data.Samples[i];
            string phase = smp.SunAltDeg > -0.833 ? "jour"
                         : smp.SunAltDeg > -6 ? "crépuscule civil"
                         : smp.SunAltDeg > -12 ? "crépuscule nautique"
                         : smp.SunAltDeg > -18 ? "crépuscule astronomique" : "nuit astronomique";
            string text = $"{smp.Utc.ToLocalTime():HH'h'mm} ({phase})   {objectName} : hauteur {smp.AltDeg:0.0}°, azimut {smp.AzDeg:0}°";
            if (data.HasLocalHorizon) text += $"   Horizon local {smp.HorizonAltDeg:0}°";
            if (!double.IsNaN(smp.MoonSeparationDeg)) text += $"   Lune à {smp.MoonSeparationDeg:0}°";
            else text += "   Lune couchée";
            HoverText.Text = text;
        }
    }
}
