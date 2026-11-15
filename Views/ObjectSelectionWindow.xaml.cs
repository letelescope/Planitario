using Planitario.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Planitario.Views {

    /// <summary>
    /// Outils > Sélection d'objets : objets du ciel profond visibles pendant la nuit et qui tiennent dans le champ
    /// (cadre ou mosaïque). Un clic sur une ligne sélectionne et centre l'objet dans le planétarium.
    /// </summary>
    public partial class ObjectSelectionWindow : Window {

        private readonly SkyMapControl map;
        private readonly Action<SkySelection> select;
        private readonly Action<SkySelection> showChart;

        /// <param name="select">clic sur une ligne : sélection et centrage dans le planétarium</param>
        /// <param name="showChart">clic droit sur une ligne : sélection puis courbe de hauteur</param>
        public ObjectSelectionWindow(SkyMapControl map, Action<SkySelection> select, Action<SkySelection> showChart = null) {
            InitializeComponent();
            // Tri par défaut : les plus populaires d'abord, ou les plus brillants sans données de popularité
            if (!Popularity.IsAvailable) { sortColumn = "Magnitude"; sortAscending = true; }
            // Durée de visibilité minimale : 1 à 10 heures
            for (int hrs = 1; hrs <= 10; hrs++) MinDurationBox.Items.Add(hrs.ToString(CultureInfo.InvariantCulture));
            MinDurationBox.SelectedIndex = 0;
            foreach (var t in new[] { "20", "50", "100", "Tous" }) TopBox.Items.Add(t);
            TopBox.SelectedIndex = 3;
            if (!Popularity.IsAvailable) {
                TopBox.IsEnabled = false;
                TopLabel.Opacity = 0.5;
                TopBox.ToolTip = "Popularité indisponible (fichier popularity.csv.gz absent de la DLL)";
            }
            this.map = map;
            this.select = select;
            this.showChart = showChart;
            Loaded += async (s, e) => await Refresh();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await Refresh();

        // Durée minimale choisie dans la liste : mise à jour immédiate (sauf pendant la construction de la fenêtre)
        private async void MinDuration_Changed(object sender, SelectionChangedEventArgs e) {
            if (!IsLoaded) return;
            await Refresh();
        }

        // Mise à jour immédiate dès qu'une case est cochée ou décochée
        private async void Option_Changed(object sender, RoutedEventArgs e) => await Refresh();

        private async void LargerLabel_Click(object sender, MouseButtonEventArgs e) {
            LargerBox.IsChecked = LargerBox.IsChecked != true;
            await Refresh();
        }


        // Champs numériques : mise à jour sur Entrée ou en quittant le champ, si la valeur a changé
        private string lastOptionsKey;

        private async void OptionBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) await RefreshIfOptionsChanged();
        }

        private async void OptionBox_LostFocus(object sender, RoutedEventArgs e) => await RefreshIfOptionsChanged();

        private async Task RefreshIfOptionsChanged() {
            if (OptionsKey(ReadOptions()) != lastOptionsKey) await Refresh();
        }

        private static string OptionsKey(SelectionOptions o) =>
            $"{o.MinVisibilityHours}|{o.MinAltitudeDeg}|{o.MinFillPercent}|{o.AvoidMoon}|{o.MoonMinDistanceDeg}|{o.Galaxies}|{o.Nebulae}|{o.PlanetaryNebulae}|{o.Clusters}|{o.DarkNebulae}|{o.NarrowbandOnly}|{o.IncludeLarger}";

        // Numéro du calcul en cours : un calcul dépassé par un plus récent n'affiche pas son résultat
        private int refreshId;

        private async Task Refresh() {
            int id = ++refreshId;
            if (!DsoCatalog.Instance.IsLoaded) {
                ConditionsText.Text = "Chargement du catalogue du ciel profond…";
                await DsoCatalog.Instance.EnsureLoadedAsync();
                if (id != refreshId) return;
            }

            (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            var night = map.CurrentNight;
            DateTime start = night.AstroStartUtc ?? night.SunsetUtc, end = night.AstroEndUtc ?? night.SunriseUtc;
            var (fw, fh) = map.TotalFrameSize();
            bool mosaic = map.MosaicHorizontal > 1 || map.MosaicVertical > 1;

            // Horizon local et réfraction, comme pour les heures de lever et de coucher
            var hrz = map.ActiveHorizon;
            double refr = map.Display.Refraction ? 0.57 * SkyMath.Deg : 0;
            Func<double, double> horizonAlt = a => (hrz != null ? Math.Max(0, hrz.AltitudeAt(a)) : 0) - refr;

            string nightKind = night.AstroStartUtc.HasValue ? "nuit astronomique" : "nuit (pas de nuit astronomique)";
            string field = $"{FormatDeg(fw)} × {FormatDeg(fh)}" + (mosaic ? $" (mosaïque {map.MosaicHorizontal} × {map.MosaicVertical})" : "");
            ConditionsText.Text = $"Calcul en cours… {nightKind} du {start.ToLocalTime():dd/MM} {start.ToLocalTime():HH'h'mm} au {end.ToLocalTime():HH'h'mm}, champ {field}";
            ResultList.ItemsSource = null;

            var options = ReadOptions();
            lastOptionsKey = OptionsKey(options);
            List<SelectionCandidate> list;
            try {
                list = await Task.Run(() => ObjectSelector.Compute(options, fw, fh, start, end, site.latitude, site.longitude, horizonAlt));
            } catch (Exception ex) {
                if (id == refreshId) ConditionsText.Text = $"Calcul impossible : {ex.Message}";
                return;
            }
            if (id != refreshId) return;

            current = list;
            ApplySort();
            var (illum, waxing) = SolarSystem.MoonPhase(start + TimeSpan.FromTicks((end - start).Ticks / 2));
            conditionsSuffix = $" – {nightKind} du {start.ToLocalTime():dd/MM} {start.ToLocalTime():HH'h'mm} au {end.ToLocalTime():HH'h'mm}, champ {field}" +
                                  (hrz != null ? ", horizon local" : "") +
                                  $" – Lune : {SolarSystem.MoonPhaseName(illum, waxing).ToLowerInvariant()}, éclairée à {illum * 100:0} %" +
                                  (illum > 0.6 && !options.NarrowbandOnly ? " (pense à « Bande étroite seulement »)" : "");
            UpdateCount();
            FooterText.Text = (options.IncludeLarger ? "Objets de toutes tailles (colonne Mosaïque : panneaux nécessaires avec ton cadre et son recouvrement), " : "Objets plus petits que le champ, ") + $"le remplissant à {options.MinFillPercent:0} % au moins, et au-dessus de {options.MinAltitudeDeg:0}° pendant au moins {options.MinVisibilityHours} h de nuit" +
                              (options.AvoidMoon ? $", à plus de {options.MoonMinDistanceDeg:0}° de la Lune levée. " : ". ") +
                              (options.NarrowbandOnly ? "Bande étroite : seulement les objets en émission (nébuleuses, rémanents, planétaires). " : "") +
                              "Sans magnitude connue, seules les nébuleuses sont gardées. Colonne Lune : plus petite distance à la Lune levée pendant la visibilité. " +
                              "Clic sur un titre de colonne : tri croissant, puis décroissant au deuxième clic (valeurs inconnues toujours en fin de liste). " +
                              (Popularity.IsAvailable ? "Popularité : consultations de la page Wikipédia de l'objet sur 12 mois. " : "") +
                              "Clic sur une ligne : l'objet est sélectionné ; clic droit : son cadrage (courbe de hauteur et aperçu). " +
                              "La liste se met à jour à chaque case cochée, et pour les valeurs sur Entrée. Pour une autre nuit, règle la date dans Planitario puis clique sur Recalculer.";
        }

        #region Tri par colonne

        private List<SelectionCandidate> current = new List<SelectionCandidate>();
        private string sortColumn = "Popularité";   // par défaut : les plus populaires d'abord
        private bool sortAscending = false;
        private readonly Dictionary<GridViewColumn, string> baseHeaders = new Dictionary<GridViewColumn, string>();

        private void Header_Click(object sender, RoutedEventArgs e) {
            if (!(e.OriginalSource is GridViewColumnHeader h) || h.Column == null) return;
            string name = BaseHeader(h.Column);
            if (name == sortColumn) sortAscending = !sortAscending;
            else { sortColumn = name; sortAscending = true; }
            ApplySort();
        }

        private string BaseHeader(GridViewColumn col) {
            if (!baseHeaders.TryGetValue(col, out var name)) baseHeaders[col] = name = (col.Header as string ?? string.Empty).TrimEnd(' ', '▲', '▼');
            return name;
        }

        /// <summary>Clé de tri numérique d'une colonne ; NaN = valeur inconnue (toujours en fin de liste).</summary>
        private static double SortKey(SelectionCandidate c, string column) {
            switch (column) {
                case "Champ": return c.Fill;
                case "Mosaïque": return c.Panels;
                case "Magnitude": return c.Dso.Magnitude;
                case "Brillance surf.": return c.Dso.SurfaceBrightness;
                case "Hauteur max": return c.MaxAltDeg;
                case "Méridien": return c.TransitUtc.Ticks;
                case "Durée de visibilité": return c.Visible.TotalMinutes;
                case "Lune": return c.MoonDistDeg;
                case "Popularité": return c.Popularity > 0 ? c.Popularity : double.NaN;
                default: return double.NaN;
            }
        }

        private string conditionsSuffix = string.Empty;

        /// <summary>Nombre d'objets affichés, puis les conditions de la nuit.</summary>
        private void UpdateCount() {
            int shown = ResultList.Items.Count;
            ConditionsText.Text = (TopLimit > 0 && current.Count > shown
                ? $"{shown} objet(s) les plus populaires sur {current.Count}"
                : $"{current.Count} objet(s)") + conditionsSuffix;
        }

        /// <summary>Limite « les X plus populaires » : 0 = tous.</summary>
        private int TopLimit => TopBox == null || !Popularity.IsAvailable ? 0 : TopBox.SelectedIndex switch { 0 => 20, 1 => 50, 2 => 100, _ => 0 };

        private void TopBox_Changed(object sender, SelectionChangedEventArgs e) {
            if (!IsLoaded) return;
            ApplySort();
            UpdateCount();
        }

        private void ApplySort() {
            // Les X objets les plus populaires parmi ceux qui passent les filtres (les objets sans page Wikipédia en dernier)
            int top = TopLimit;
            var list = top > 0
                ? current.OrderByDescending(c => c.Popularity).Take(top).ToList()
                : new List<SelectionCandidate>(current);
            Comparison<SelectionCandidate> cmp;
            if (sortColumn == "Nom") {
                cmp = (a, b) => NaturalCompare(a.Name, b.Name);
            } else {
                string col = sortColumn;
                cmp = (a, b) => {
                    double x = SortKey(a, col), y = SortKey(b, col);
                    bool nx = double.IsNaN(x), ny = double.IsNaN(y);
                    if (nx || ny) return nx == ny ? NaturalCompare(a.Name, b.Name) * (sortAscending ? 1 : -1) : (nx ? 1 : -1) * (sortAscending ? 1 : -1);
                    int r = x.CompareTo(y);
                    return r != 0 ? r : NaturalCompare(a.Name, b.Name) * (sortAscending ? 1 : -1);
                };
            }
            list.Sort((a, b) => sortAscending ? cmp(a, b) : -cmp(a, b));
            ResultList.ItemsSource = list;

            // Flèche dans le titre de la colonne triée
            if (ResultList.View is GridView gv) {
                foreach (var col in gv.Columns) {
                    string name = BaseHeader(col);
                    col.Header = name == sortColumn ? name + (sortAscending ? " ▲" : " ▼") : name;
                }
            }
        }

        /// <summary>Ordre « naturel » : M 2 avant M 10, NGC 891 avant NGC 7000.</summary>
        private static int NaturalCompare(string a, string b) {
            a = a ?? string.Empty; b = b ?? string.Empty;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length) {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j])) {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string na = a.Substring(si, i - si).TrimStart('0'), nb = b.Substring(sj, j - sj).TrimStart('0');
                    int r = na.Length != nb.Length ? na.Length.CompareTo(nb.Length) : string.CompareOrdinal(na, nb);
                    if (r != 0) return r;
                } else {
                    int r = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (r != 0) return r;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        #endregion

        private void ResultList_RightClick(object sender, MouseButtonEventArgs e) {
            // Ligne sous la souris (le clic droit ne la sélectionne pas toujours)
            var row = System.Windows.Controls.ItemsControl.ContainerFromElement(ResultList, e.OriginalSource as DependencyObject) as FrameworkElement;
            if (row?.DataContext is SelectionCandidate c && c.Dso != null) {
                ResultList.SelectedItem = c;
                (showChart ?? select)(SkySelection.FromDso(c.Dso));
                e.Handled = true;
            }
        }

        private void ResultList_Click(object sender, MouseButtonEventArgs e) {
            // Seulement un clic sur une ligne (pas sur l'en-tête ni la barre de défilement)
            var row = System.Windows.Controls.ItemsControl.ContainerFromElement(ResultList, e.OriginalSource as DependencyObject);
            if (row == null) return;
            if (ResultList.SelectedItem is SelectionCandidate c && c.Dso != null) {
                select(SkySelection.FromDso(c.Dso));
            }
        }

        /// <summary>Réglages saisis en haut de la fenêtre (valeurs par défaut si la saisie est invalide).</summary>
        private SelectionOptions ReadOptions() {
            double Num(TextBox box, double def, double min, double max) =>
                double.TryParse(box.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v)
                    ? Math.Max(min, Math.Min(max, v)) : def;
            return new SelectionOptions {
                MinAltitudeDeg = Num(MinAltBox, 30, 0, 80),
                MinFillPercent = Num(MinFillBox, 15, 0, 100),
                AvoidMoon = AvoidMoonBox.IsChecked == true,
                MoonMinDistanceDeg = Num(MoonDistBox, 30, 0, 180),
                MinVisibilityHours = Math.Max(1, MinDurationBox.SelectedIndex + 1),
                Galaxies = GalaxiesBox.IsChecked == true,
                Nebulae = NebulaeBox.IsChecked == true,
                PlanetaryNebulae = PlanetaryBox.IsChecked == true,
                Clusters = ClustersBox.IsChecked == true,
                DarkNebulae = DarkBox.IsChecked == true,
                NarrowbandOnly = NarrowbandBox.IsChecked == true,
                IncludeLarger = LargerBox.IsChecked == true,
                PanelWidthDeg = map.FrameWidthDeg,
                PanelHeightDeg = map.FrameHeightDeg,
                PanelOverlap = map.MosaicOverlap
            };
        }

        private static string FormatDeg(double deg) => deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}'";
    }
}
