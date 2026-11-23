using Planitario.Core;
using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>Une ligne de la liste des étoiles de collimation.</summary>
    public sealed class CollimationCandidate {
        internal CollimStarEntry Star;
        public int CatalogIndex { get; set; } = -1;
        public string Name { get; set; }
        public string MagText { get; set; }
        public string AltText { get; set; }
        public string DirectionText { get; set; }
        public string MeridianText { get; set; }
        public string ScopeText { get; set; }
        public double AltDeg { get; set; }
        public double HaHours { get; set; }
        public double DistDeg { get; set; } = double.NaN;

        /// <summary>Nom passé à NINA et à Pianeta : nom propre, sinon désignation de Bayer.</summary>
        public string ShortName => string.IsNullOrEmpty(Star.Name) ? Star.Designation : Star.Name;
    }

    /// <summary>
    /// Outils > Étoiles de collimation (1.9.0) : étoiles brillantes et isolées (la liste intégrée commune avec Pianeta), triées pour
    /// l'heure de la carte : près du télescope, les plus hautes ou près du méridien. Un clic sélectionne l'étoile sur la carte ;
    /// « Pointer et centrer » passe par l'assistant de cadrage de NINA, et le pointage est annoncé à Pianeta.
    /// </summary>
    public partial class CollimationStarsWindow : Window {

        private const string SortNearScope = "Près du télescope";
        private const string SortHighest = "Les plus hautes";
        private const string SortMeridian = "Près du méridien";

        private readonly SkyMapControl map;
        private readonly Action<SkySelection> select;
        private readonly Action<CollimationCandidate, SlewMode> point;
        private readonly DispatcherTimer timer;

        /// <param name="select">clic sur une ligne : sélection de l'étoile sur la carte</param>
        /// <param name="point">boutons Pointer et Pointer et centrer</param>
        public CollimationStarsWindow(SkyMapControl map, Action<SkySelection> select, Action<CollimationCandidate, SlewMode> point) {
            InitializeComponent();
            this.map = map;
            this.select = select;
            this.point = point;
            foreach (var s in new[] { SortNearScope, SortHighest, SortMeridian }) SortBox.Items.Add(s);
            SortBox.SelectedIndex = 0;
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += (s, e) => Refresh();
            Loaded += (s, e) => { Refresh(); timer.Start(); };
            Closed += (s, e) => timer.Stop();
        }

        /// <summary>Message d'action de la fenêtre principale (pointage en cours, terminé…).</summary>
        public void ShowStatus(string text) => StatusText.Text = text ?? string.Empty;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();

        private void Sort_Changed(object sender, SelectionChangedEventArgs e) {
            if (IsLoaded) Refresh();
        }

        private void MinAlt_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) Refresh();
        }

        private void MinAlt_LostFocus(object sender, RoutedEventArgs e) => Refresh();

        private double MinAltitude =>
            double.TryParse(MinAltBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? Math.Max(0, Math.Min(85, v)) : 40;

        private void Refresh() {
            try {
                (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
                DateTime utc = map.CurrentTimeUtc;
                bool simulated = map.SimulatedUtc.HasValue;
                var toHorizon = SkyMath.J2000ToHorizon(utc, site.latitude, site.longitude);
                double jd = SkyMath.JulianDate(utc);
                var precession = SkyMath.Precession(jd);
                double lst = SkyMath.Gmst(jd) + site.longitude * SkyMath.Deg;
                // Distance au télescope seulement à l'heure réelle (en heure simulée, la monture n'y est pas)
                var scope = simulated ? null : NinaActions.TelescopePosition();
                Vec3? scopeV = scope.HasValue ? Vec3.FromSpherical(scope.Value.raDeg * SkyMath.Deg, scope.Value.decDeg * SkyMath.Deg) : (Vec3?)null;
                double minAlt = MinAltitude;

                var list = new List<CollimationCandidate>();
                foreach (var s in CollimationStars.All) {
                    var v = Vec3.FromSpherical(s.RaDeg * SkyMath.Deg, s.DecDeg * SkyMath.Deg);
                    var h = toHorizon.Apply(v);
                    double alt = h.Lat / SkyMath.Deg;
                    if (alt < minAlt) continue;
                    double az = Math.Atan2(h.Y, h.X) / SkyMath.Deg;
                    if (az < 0) az += 360;
                    double ha = (lst - precession.Apply(v).Lon) / SkyMath.Deg;
                    ha = ((ha % 360) + 360) % 360;
                    if (ha > 180) ha -= 360;
                    double dist = scopeV.HasValue ? Math.Acos(Math.Max(-1, Math.Min(1, scopeV.Value.Dot(v)))) / SkyMath.Deg : double.NaN;
                    list.Add(new CollimationCandidate {
                        Star = s,
                        CatalogIndex = CatalogIndexOfHip(s.Hip),
                        Name = string.IsNullOrEmpty(s.Name) ? s.Designation : $"{s.Name} ({s.Designation})",
                        MagText = s.Mag.ToString("0.0", CultureInfo.CurrentCulture),
                        AltText = $"{alt:0}°",
                        DirectionText = $"{Compass(az)} ({az:0}°)",
                        MeridianText = Meridian(ha / 15),
                        ScopeText = double.IsNaN(dist) ? "–" : dist < 0.5 ? "il y est" : $"à {dist:0}°",
                        AltDeg = alt,
                        HaHours = ha / 15,
                        DistDeg = dist
                    });
                }

                string sort = SortBox.SelectedItem as string ?? SortNearScope;
                bool noScope = sort == SortNearScope && !scopeV.HasValue;
                IEnumerable<CollimationCandidate> sorted =
                    sort == SortNearScope && scopeV.HasValue ? list.OrderBy(c => c.DistDeg)
                    : sort == SortMeridian ? list.OrderBy(c => Math.Abs(c.HaHours))
                    : list.OrderByDescending(c => c.AltDeg);
                var rows = sorted.ToList();

                // La ligne choisie reste choisie d'un calcul à l'autre
                int keep = (ResultList.SelectedItem as CollimationCandidate)?.Star.Hip ?? 0;
                ResultList.ItemsSource = rows;
                if (keep != 0) ResultList.SelectedItem = rows.FirstOrDefault(r => r.Star.Hip == keep);

                ConditionsText.Text = $"{rows.Count} étoile(s) au-dessus de {minAlt:0}° le {utc.ToLocalTime():dd/MM à HH'h'mm}" +
                                      (simulated ? " (heure simulée de la carte)" : "") +
                                      (scopeV.HasValue ? "" : simulated ? " – distance au télescope seulement à l'heure réelle" : " – monture non connectée") +
                                      (noScope ? " : tri par hauteur" : "");
            } catch (Exception ex) {
                ConditionsText.Text = $"Calcul impossible : {ex.Message}";
            }
        }

        private static string Compass(double azDeg) {
            string[] p = { "N", "NE", "E", "SE", "S", "SO", "O", "NO" };
            return p[(int)Math.Floor(((azDeg + 22.5) % 360 + 360) % 360 / 45) % 8];
        }

        private static string Meridian(double haHours) {
            double m = Math.Abs(haHours) * 60;
            string t = $"{(int)(m / 60)} h {(int)(m % 60):00}";
            return haHours < 0 ? $"dans {t}" + (haHours > -0.5 ? " (bientôt)" : "") : $"passé de {t}";
        }

        private static Dictionary<int, int> hipIndex;

        /// <summary>Indice d'une étoile dans le catalogue de Planitario par son numéro Hipparcos (-1 si absente).</summary>
        internal static int CatalogIndexOfHip(int hip) {
            if (hip <= 0) return -1;
            var cat = StarCatalog.Instance;
            if (hipIndex == null) {
                var d = new Dictionary<int, int>();
                int n = cat.CountBrighterThan(6.5);
                for (int i = 0; i < n; i++) if (!d.ContainsKey(cat.Hip[i])) d[cat.Hip[i]] = i;
                hipIndex = d;
            }
            if (hipIndex.TryGetValue(hip, out int k)) return k;
            for (int i = 0; i < cat.Count; i++) if (cat.Hip[i] == hip) return i;
            return -1;
        }

        private CollimationCandidate Selected => ResultList.SelectedItem as CollimationCandidate;

        private void ResultList_Click(object sender, MouseButtonEventArgs e) {
            // Seulement un clic sur une ligne (pas sur l'en-tête ni la barre de défilement)
            var row = ItemsControl.ContainerFromElement(ResultList, e.OriginalSource as DependencyObject);
            if (row == null || Selected == null) return;
            var c = Selected;
            select(c.CatalogIndex >= 0 ? SkySelection.FromStar(StarCatalog.Instance, c.CatalogIndex)
                                       : SkySelection.FromPoint(c.ShortName, Vec3.FromSpherical(c.Star.RaDeg * SkyMath.Deg, c.Star.DecDeg * SkyMath.Deg)));
        }

        private void ResultList_DoubleClick(object sender, MouseButtonEventArgs e) {
            var row = ItemsControl.ContainerFromElement(ResultList, e.OriginalSource as DependencyObject);
            if (row == null || Selected == null) return;
            point(Selected, SlewMode.Center);
        }

        private void PointCenter_Click(object sender, RoutedEventArgs e) {
            if (Selected == null) { ShowStatus("Choisis d'abord une étoile dans la liste."); return; }
            point(Selected, SlewMode.Center);
        }

        private void Point_Click(object sender, RoutedEventArgs e) {
            if (Selected == null) { ShowStatus("Choisis d'abord une étoile dans la liste."); return; }
            point(Selected, SlewMode.Slew);
        }
    }
}
