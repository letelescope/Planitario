using NINA.Core.Utility;
using Planitario.Core;
using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>
    /// Outils › Météo de la nuit : prévision horaire d'Open-Meteo (nuages bas / moyens / hauts, pluie, température,
    /// point de rosée, humidité, vent) pour le lieu du profil NINA, de la fin du jour au lever du Soleil.
    /// La dernière prévision est gardée sur le disque pour être consultée sans internet.
    /// </summary>
    public partial class WeatherWindow : Window {

        private const double ClearThreshold = 25;       // % de nuages : heure considérée comme dégagée
        private const double MaxCacheAgeMinutes = 60;   // au-delà, on retélécharge à l'ouverture

        private readonly SkyMapControl map;
        private readonly DispatcherTimer nowTimer;
        private WeatherForecast forecast;
        private SeeingForecast seeing;   // 7Timer! (seeing, transparence), facultatif
        private WeatherChartData data;
        private int nightOffset;
        private bool loading, ready;
        private CancellationTokenSource cts;
        private string lastError;

        public WeatherWindow(SkyMapControl map) {
            InitializeComponent();
            this.map = map;
            foreach (var m in WeatherService.Models) ModelBox.Items.Add(new ComboBoxItem { Content = m.label, Tag = m.id });
            Chart.HoverChanged += (s, i) => ShowHover(i);
            map.TimeChanged += OnMapTimeChanged;

            nowTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            nowTimer.Tick += (s, e) => {
                if (data == null) return;
                data.NowUtc = map.CurrentTimeUtc;
                Chart.Data = data;
                UpdateSourceText();
            };

            Loaded += async (s, e) => {
                forecast = WeatherService.LoadCache();
                seeing = SeeingService.LoadCache();
                SelectModel(forecast?.Model ?? "best_match");
                ready = true;
                Render();
                nowTimer.Start();
                if (NeedsDownload()) await DownloadAsync();
            };
            Closed += (s, e) => {
                nowTimer.Stop();
                map.TimeChanged -= OnMapTimeChanged;
                cts?.Cancel();
            };
        }

        private (double lat, double lon) Site {
            get {
                var s = PlanitarioPlugin.Current?.Site;
                return s.HasValue ? (s.Value.latitude, s.Value.longitude) : (45.0, 0.0);
            }
        }

        private string SelectedModel => (ModelBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "best_match";

        private void SelectModel(string id) {
            foreach (ComboBoxItem it in ModelBox.Items)
                if ((string)it.Tag == id) { ModelBox.SelectedItem = it; return; }
            ModelBox.SelectedIndex = 0;
        }

        /// <summary>Faut-il retélécharger : pas de prévision, autre lieu, autre modèle, trop ancienne ?</summary>
        private bool NeedsDownload() {
            if (forecast == null) return true;
            var (lat, lon) = Site;
            if (Math.Abs(forecast.Latitude - lat) > 0.02 || Math.Abs(forecast.Longitude - lon) > 0.02) return true;
            if (forecast.Model != SelectedModel) return true;
            return (DateTime.UtcNow - forecast.FetchedUtc).TotalMinutes > MaxCacheAgeMinutes;
        }

        private async Task DownloadAsync() {
            if (loading) return;
            loading = true;
            lastError = null;
            cts?.Cancel();
            cts = new CancellationTokenSource();
            var token = cts.Token;
            SourceText.Text = "Téléchargement de la prévision Open-Meteo…";
            // 7Timer! en parallèle : son échec n'empêche pas la prévision Open-Meteo
            var (slat, slon) = Site;
            var seeingTask = SeeingService.FetchAsync(slat, slon, token);
            try {
                var (lat, lon) = Site;
                var fc = await WeatherService.FetchAsync(lat, lon, SelectedModel, token);
                if (token.IsCancellationRequested) return;
                forecast = fc;
                Logger.Debug($"Planitario : météo reçue ({fc.Hours.Count} heures, modèle {fc.Model})");
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                return;   // fenêtre fermée ou nouvelle demande
            } catch (Exception ex) {
                lastError = ex is TaskCanceledException ? "délai dépassé" : ex.Message;
                Logger.Warning($"Planitario : prévision météo indisponible ({lastError})");
            } finally {
                loading = false;
            }
            try {
                seeing = await seeingTask;
            } catch (Exception ex) when (!token.IsCancellationRequested) {
                Logger.Debug($"Planitario : seeing 7Timer! indisponible ({ex.Message})");
            } catch (OperationCanceledException) {
                return;
            }
            Render();
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e) => await DownloadAsync();

        private async void ModelBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (!ready) return;
            if (forecast == null || forecast.Model != SelectedModel) await DownloadAsync();
        }

        private void PrevNight_Click(object sender, RoutedEventArgs e) { if (nightOffset > -1) { nightOffset--; Render(); } }
        private void NextNight_Click(object sender, RoutedEventArgs e) { if (nightOffset < 3) { nightOffset++; Render(); } }

        private bool renderPending;

        private void OnMapTimeChanged(object sender, EventArgs e) {
            if (renderPending) return;
            renderPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { renderPending = false; Render(); }));
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e) {
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            } catch { }
            e.Handled = true;
        }

        #region Calcul et affichage

        /// <summary>Nuit affichée : celle de Planitario (heure réelle ou simulée), décalée de nightOffset nuits.</summary>
        private NightWindow Night() {
            var (lat, lon) = Site;
            var night = map.CurrentNight;
            if (nightOffset == 0) return night;
            // Une heure après le coucher de la nuit voulue : la nuit est commencée, NightAround la retrouve
            return NightPlanner.NightAround(night.SunsetUtc.AddDays(nightOffset).AddHours(1), lat, lon);
        }

        private void Render() {
            var (lat, lon) = Site;
            var night = Night();
            var sunsetLocal = night.SunsetUtc.ToLocalTime();
            var sunriseLocal = night.SunriseUtc.ToLocalTime();
            NightText.Text = $"Nuit du {sunsetLocal:ddd d} au {sunriseLocal:ddd d MMM}";

            // Une colonne par heure, de l'heure du coucher du Soleil à celle de son lever
            var startLocal = new DateTime(sunsetLocal.Year, sunsetLocal.Month, sunsetLocal.Day, sunsetLocal.Hour, 0, 0, DateTimeKind.Local);
            var start = startLocal.ToUniversalTime();
            var (illum, waxing) = SolarSystem.MoonPhase(night.SunsetUtc.AddHours((night.SunriseUtc - night.SunsetUtc).TotalHours / 2));
            var d = new WeatherChartData { MoonIllumination = illum, NowUtc = map.CurrentTimeUtc, ClearThreshold = ClearThreshold };
            for (var t = start; t < night.SunriseUtc; t = t.AddHours(1)) {
                var mid = t.AddMinutes(30);
                var m = NightPlanner.DateToHorizon(mid, lat, lon);
                double sunAlt = m.Apply(NightPlanner.SunOfDate(SkyMath.JulianDate(mid))).Lat / SkyMath.Deg;
                double moonAlt = double.NaN;
                var moon = SolarSystem.ComputeOne("moon", mid);
                if (moon != null) moonAlt = SolarSystem.HorizonDirection(moon, m).Lat / SkyMath.Deg;
                var sp = SeeingFor(lat, lon)?.At(mid);
                d.Columns.Add(new WeatherColumn {
                    Utc = t, Hour = forecast?.At(t), SunAltDeg = sunAlt, MoonAltDeg = moonAlt,
                    Seeing = sp?.Seeing ?? 0, Transparency = sp?.Transparency ?? 0
                });
            }
            data = d;
            Chart.Data = d;
            HoverText.Text = string.Empty;
            UpdateSourceText();
            SummaryText.Text = Summary(night, illum, waxing);
        }

        /// <summary>Prévision 7Timer! si elle concerne ce lieu.</summary>
        private SeeingForecast SeeingFor(double lat, double lon) =>
            seeing != null && Math.Abs(seeing.Latitude - lat) < 0.02 && Math.Abs(seeing.Longitude - lon) < 0.02 ? seeing : null;

        private void UpdateSourceText() {
            if (loading) return;
            var (lat, lon) = Site;
            string place = $"Lieu : {Math.Abs(lat):0.00}° {(lat >= 0 ? "N" : "S")}, {Math.Abs(lon):0.00}° {(lon >= 0 ? "E" : "O")}";
            if (forecast == null) {
                SourceText.Text = place + (lastError != null
                    ? $" · aucune prévision : {lastError}. Vérifie la connexion internet puis clique sur Actualiser."
                    : " · aucune prévision enregistrée.");
                return;
            }
            var sb = new StringBuilder(place);
            sb.Append($" · Open-Meteo, {WeatherService.ModelLabel(forecast.Model)}");
            var used = data?.Columns.Where(c => c.Hour?.Source != null).Select(c => c.Hour.Source).Distinct().ToList();
            if (used != null && used.Count > 1) {
                var switchCol = data.Columns.First(c => c.Hour?.Source == used[1]);
                sb.Append($" ({used[0]} jusqu'à {switchCol.Utc.ToLocalTime():HH'h'}, puis {used[1]})");
            } else if (used != null && used.Count == 1 && forecast.Model == "meteofrance") {
                sb.Append($" ({used[0]} cette nuit)");
            }
            var local = forecast.FetchedUtc.ToLocalTime();
            sb.Append($" · prévision du {local:dd/MM} à {local:HH'h'mm} ({Age(DateTime.UtcNow - forecast.FetchedUtc)})");
            if (Math.Abs(forecast.Latitude - lat) > 0.02 || Math.Abs(forecast.Longitude - lon) > 0.02)
                sb.Append($" · ATTENTION : prévision enregistrée pour un autre lieu ({forecast.Latitude:0.00}°, {forecast.Longitude:0.00}°)");
            if (lastError != null) sb.Append($" · actualisation impossible ({lastError}), dernière prévision affichée");
            var sf = SeeingFor(lat, lon);
            if (sf != null) sb.Append($" · seeing 7Timer! du {sf.FetchedUtc.ToLocalTime():dd/MM HH'h'mm}");
            SourceText.Text = sb.ToString();
        }

        private static string Age(TimeSpan a) {
            if (a.TotalMinutes < 2) return "à l'instant";
            if (a.TotalMinutes < 90) return $"il y a {a.TotalMinutes:0} min";
            if (a.TotalHours < 48) return $"il y a {a.TotalHours:0} h";
            return $"il y a {a.TotalDays:0} jours";
        }

        /// <summary>Résumé : créneaux dégagés de nuit, risque de buée, vent, Lune.</summary>
        private string Summary(NightWindow night, double illum, bool waxing) {
            string moonText = $"Lune : {SolarSystem.MoonPhaseName(illum, waxing)}, éclairée à {illum * 100:0} %.";
            if (forecast == null) return moonText;
            if (!forecast.Covers(night.SunsetUtc, night.SunriseUtc)) {
                bool partly = data.Columns.Any(c => c.Hour != null);
                return (partly ? "La prévision ne couvre qu'une partie de cette nuit. " : "La prévision ne couvre pas cette nuit. ") + moonText;
            }

            // Heures de nuit noire (Soleil sous −12°) avec une prévision
            var dark = data.Columns.Where(c => c.SunAltDeg < -12 && c.Hour != null && !double.IsNaN(c.Hour.CloudMax)).ToList();
            if (dark.Count == 0) return "Pas de nuit noire (Soleil toujours au-dessus de −12°). " + moonText;

            // Créneaux dégagés consécutifs
            var runs = new List<(DateTime from, DateTime to)>();
            DateTime? runStart = null; DateTime last = default;
            foreach (var c in dark) {
                bool clear = c.Hour.CloudMax <= ClearThreshold;   // total ET couches sous le seuil
                if (clear && runStart.HasValue && c.Utc != last.AddHours(1)) { runs.Add((runStart.Value, last.AddHours(1))); runStart = null; }
                if (clear && !runStart.HasValue) runStart = c.Utc;
                if (!clear && runStart.HasValue) { runs.Add((runStart.Value, last.AddHours(1))); runStart = null; }
                last = c.Utc;
            }
            if (runStart.HasValue) runs.Add((runStart.Value, last.AddHours(1)));

            var sb = new StringBuilder();
            double clearHours = runs.Sum(r => (r.to - r.from).TotalHours);
            double meanCloud = dark.Average(c => c.Hour.CloudTotal);
            if (runs.Count == 0) {
                sb.Append($"Aucune heure dégagée de nuit (nuages ≤ {ClearThreshold:0} %) ; couverture moyenne {meanCloud:0} %. ");
            } else {
                sb.Append($"Ciel dégagé ({clearHours:0} h sur {dark.Count} h de nuit) : ");
                sb.Append(string.Join(", ", runs.Select(r => $"{r.from.ToLocalTime():HH'h'}–{r.to.ToLocalTime():HH'h'}")));
                sb.Append(". ");
            }

            // Nuages hauts dominants pendant les créneaux « nuageux » : souvent des voiles (cirrus)
            var cloudy = dark.Where(c => c.Hour.CloudMax > ClearThreshold).ToList();
            if (cloudy.Count > 0 && cloudy.All(c => double.IsNaN(c.Hour.CloudLow) || c.Hour.CloudLow + c.Hour.CloudMid < 15))
                sb.Append("Les nuages prévus sont surtout des nuages hauts (voiles). ");

            int odd = dark.Count(c => c.Hour.CloudInconsistent);
            if (odd > 0) sb.Append($"{odd} h où le total ne correspond pas aux couches (cases orange) : prudence. ");

            // Buée
            var dew = dark.FirstOrDefault(c => !double.IsNaN(c.Hour.DewSpread) && c.Hour.DewSpread < 2);
            if (dew != null) sb.Append($"Risque de buée à partir de {dew.Utc.ToLocalTime():HH'h'} (écart température – rosée sous 2 °C). ");

            // Vent
            double gust = dark.Where(c => !double.IsNaN(c.Hour.Gust)).Select(c => c.Hour.Gust).DefaultIfEmpty(double.NaN).Max();
            if (!double.IsNaN(gust) && gust >= 30) sb.Append($"Rafales jusqu'à {gust:0} km/h. ");

            // Seeing moyen pendant les heures dégagées (ou toute la nuit noire) d'après 7Timer!
            var seeingCols = dark.Where(c => c.Seeing > 0 && (runs.Count == 0 || c.Hour.CloudMax <= ClearThreshold)).ToList();
            if (seeingCols.Count > 0) {
                int k = (int)Math.Round(seeingCols.Average(c => c.Seeing));
                int tr = (int)Math.Round(seeingCols.Where(c => c.Transparency > 0).Select(c => (double)c.Transparency).DefaultIfEmpty(0).Average());
                sb.Append($"Seeing prévu ≈ {SeeingService.SeeingLabels[k]}" + (tr > 0 ? $", transparence {SeeingService.TransparencyLabels[tr]} mag/masse d'air" : "") + " (7Timer!). ");
            }

            sb.Append(moonText);
            return sb.ToString();
        }

        private void ShowHover(int i) {
            if (data == null || i < 0 || i >= data.Columns.Count) { HoverText.Text = string.Empty; return; }
            var c = data.Columns[i];
            var t0 = c.Utc.ToLocalTime();
            string head = $"{t0:HH'h'}–{t0.AddHours(1):HH'h'} : ";
            var h = c.Hour;
            if (h == null) { HoverText.Text = head + "pas de prévision pour cette heure."; return; }
            string F(double v, string fmt) => double.IsNaN(v) ? "–" : v.ToString(fmt, CultureInfo.CurrentCulture);
            var parts = new List<string> {
                $"nuages {F(h.CloudTotal, "0")} % (bas {F(h.CloudLow, "0")}, moyens {F(h.CloudMid, "0")}, hauts {F(h.CloudHigh, "0")})",
                double.IsNaN(h.PrecipProbability) ? $"pluie {F(h.Precipitation, "0.#")} mm" : $"pluie {F(h.PrecipProbability, "0")} % ({F(h.Precipitation, "0.#")} mm)",
                $"{F(h.Temperature, "0.#")} °C, rosée {F(h.DewPoint, "0.#")} °C (écart {F(h.DewSpread, "0.#")})",
                $"humidité {F(h.Humidity, "0")} %",
                $"vent {F(h.Wind, "0")} km/h, rafales {F(h.Gust, "0")}",
                c.MoonAltDeg > 0 ? $"Lune à {c.MoonAltDeg:0}°" : "Lune couchée"
            };
            if (c.Seeing > 0) parts.Add($"seeing {SeeingService.SeeingLabels[c.Seeing]}");
            if (c.Transparency > 0) parts.Add($"transparence {SeeingService.TransparencyLabels[c.Transparency]} mag/masse d'air");
            if (h.CloudInconsistent) parts.Insert(1, "total incohérent avec les couches");
            if (!string.IsNullOrEmpty(h.Source)) parts.Add(h.Source);
            HoverText.Text = head + string.Join(" · ", parts);
        }

        #endregion
    }
}
