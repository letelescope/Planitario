using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>Onglet « Satellite » de la fenêtre Météo : images Meteosat d'EUMETView, animées.</summary>
    public partial class WeatherWindow {

        private const double SatMaxAgeMinutes = 15;   // au-delà, nouvelle série à l'ouverture de l'onglet

        private static readonly (string label, double half)[] SatZooms = {
            ("Proche (±1,5°)", 1.5), ("Région (±3°)", 3), ("Large (±6°)", 6), ("Europe de l'Ouest (±12°)", 12)
        };

        private static readonly (string label, int hours, int step)[] SatSpans = {
            ("Dernière heure (pas de 10 min)", 1, 10), ("3 heures (pas de 20 min)", 3, 20), ("6 heures (pas de 30 min)", 6, 30)
        };

        private SatelliteLoop satLoop;
        private int satIndex;
        private bool satInitialized, satReady;
        private DispatcherTimer satTimer;
        private CancellationTokenSource satCts;
        private string satError;

        private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            // Les ComboBox des onglets remontent aussi leur SelectionChanged jusqu'ici
            if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
            if (Tabs.SelectedItem == SatelliteTab) _ = InitSatelliteAsync();
            else satTimer?.Stop();
            if (Tabs.SelectedItem == MeteoblueTab) _ = InitMeteoblueAsync();
        }

        private async Task InitSatelliteAsync() {
            if (satInitialized) {
                if (SatNeedsDownload()) await SatDownloadAsync();
                return;
            }
            satInitialized = true;
            foreach (var l in SatelliteService.Layers) SatLayerBox.Items.Add(new ComboBoxItem { Content = l.label, Tag = l.id });
            foreach (var z in SatZooms) SatZoomBox.Items.Add(new ComboBoxItem { Content = z.label, Tag = z.half });
            foreach (var s in SatSpans) SatSpanBox.Items.Add(new ComboBoxItem { Content = s.label });
            SatSpanBox.SelectedIndex = 1;

            satTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            satTimer.Tick += (s, e) => {
                if (FrameCount < 2) { StopSatAnimation(); return; }
                // Petite pause sur la dernière image avant de reboucler
                if (satIndex == FrameCount - 1 && satTimer.Tag == null) { satTimer.Tag = 1; return; }
                satTimer.Tag = null;
                ShowSatFrame((satIndex + 1) % FrameCount);
            };
            Closed += (s, e) => { satTimer.Stop(); satCts?.Cancel(); };

            satLoop = SatelliteService.LoadCache();
            SelectCombo(SatLayerBox, satLoop?.Layer ?? SatelliteService.Layers[0].id);
            SelectZoom(satLoop?.HalfSizeDeg ?? 3);
            satReady = true;
            ShowLoop();
            if (SatNeedsDownload()) await SatDownloadAsync();
        }

        private static void SelectCombo(ComboBox box, string tag) {
            foreach (ComboBoxItem it in box.Items) if ((string)it.Tag == tag) { box.SelectedItem = it; return; }
            box.SelectedIndex = 0;
        }

        private void SelectZoom(double half) {
            foreach (ComboBoxItem it in SatZoomBox.Items) if (Math.Abs((double)it.Tag - half) < 1e-6) { SatZoomBox.SelectedItem = it; return; }
            SatZoomBox.SelectedIndex = 1;
        }

        private string SatLayer => (SatLayerBox.SelectedItem as ComboBoxItem)?.Tag as string ?? SatelliteService.Layers[0].id;
        private double SatHalf => (SatZoomBox.SelectedItem as ComboBoxItem)?.Tag is double d ? d : 3;
        private (string label, int hours, int step) SatSpan => SatSpans[Math.Max(0, SatSpanBox.SelectedIndex)];

        private bool SatNeedsDownload() {
            if (satLoop == null) return true;
            var (lat, lon) = Site;
            if (Math.Abs(satLoop.Latitude - lat) > 0.02 || Math.Abs(satLoop.Longitude - lon) > 0.02) return true;
            if (satLoop.Layer != SatLayer || Math.Abs(satLoop.HalfSizeDeg - SatHalf) > 1e-6) return true;
            return (DateTime.UtcNow - satLoop.FetchedUtc).TotalMinutes > SatMaxAgeMinutes;
        }

        private async void SatOption_Changed(object sender, SelectionChangedEventArgs e) {
            e.Handled = true;   // ne pas remonter jusqu'au TabControl
            if (!satReady) return;
            await SatDownloadAsync();
        }

        private async void SatRefresh_Click(object sender, RoutedEventArgs e) => await SatDownloadAsync();

        private async Task SatDownloadAsync() {
            satCts?.Cancel();
            satCts = new CancellationTokenSource();
            var token = satCts.Token;
            satError = null;
            bool wasPlaying = satTimer.IsEnabled;
            StopSatAnimation();
            var (lat, lon) = Site;
            var span = SatSpan;
            int count = span.hours * 60 / span.step + 1;
            var progress = new Progress<string>(t => { if (!token.IsCancellationRequested) SatStatusText.Text = t; });
            double half = SatHalf;
            string layer = SatLayer;
            NINA.Core.Utility.Logger.Debug($"Planitario : satellite, nouvelle série {layer} ±{half}° ({count} images)");
            SatTimeText.Text = $"Chargement : {SatelliteService.LayerLabel(layer)}, ±{half:0.#}°…";

            // D'abord la dernière image seule, affichée tout de suite : la nouvelle zone se voit sans attendre toute la série
            if (satLoop == null || satLoop.Layer != layer || Math.Abs(satLoop.HalfSizeDeg - half) > 1e-6) {
                try {
                    var first = await SatelliteService.FetchLoopAsync(layer, lat, lon, half, 2, span.step, progress, token, saveCache: false);
                    if (token.IsCancellationRequested) return;
                    first.Frames.RemoveRange(0, first.Frames.Count - 1);
                    satLoop = first;
                    if (!RadarOn) ShowLoop();
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    return;
                } catch (Exception ex) {
                    NINA.Core.Utility.Logger.Debug($"Planitario : satellite, première image indisponible ({ex.Message})");
                }
            }

            try {
                var loop = await SatelliteService.FetchLoopAsync(layer, lat, lon, half, count, span.step, progress, token);
                if (token.IsCancellationRequested) return;
                satLoop = loop;
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                return;
            } catch (Exception ex) {
                satError = ex.Message;
                NINA.Core.Utility.Logger.Warning($"Planitario : images satellite indisponibles ({satError})");
            }
            ShowLoop();
            if (RadarOn) {
                await RadarDownloadAsync(token);
                if (token.IsCancellationRequested) return;
                string radarStatus = SatStatusText.Text;
                ShowLoop();
                SatStatusText.Text = radarStatus;
            }
            if (wasPlaying || (satError == null && FrameCount > 1)) StartSatAnimation();
        }

        private void ShowLoop() {
            if (FrameCount == 0) {
                RadarImage.Source = null;
                SatImage.Source = null;
                SatOverlayText.Text = string.Empty;
                SatTimeText.Text = string.Empty;
                SatSlider.Maximum = 0;
                SatStatusText.Text = satError != null
                    ? $"Aucune image : {satError}. Vérifie la connexion internet puis clique sur Actualiser."
                    : "Aucune image enregistrée.";
                return;
            }
            SatSlider.Maximum = Math.Max(0, FrameCount - 1);
            ShowSatFrame(FrameCount - 1);
            UpdateSatStatus();
        }

        private void UpdateSatStatus() {
            if (satLoop == null) return;
            var (lat, lon) = Site;
            var local = satLoop.FetchedUtc.ToLocalTime();
            string text = $"{SatelliteService.LayerLabel(satLoop.Layer)}, ±{satLoop.HalfSizeDeg:0.#}° autour de " +
                          $"{Math.Abs(satLoop.Latitude):0.00}° {(satLoop.Latitude >= 0 ? "N" : "S")}, {Math.Abs(satLoop.Longitude):0.00}° {(satLoop.Longitude >= 0 ? "E" : "O")}. " +
                          $"Téléchargé le {local:dd/MM} à {local:HH'h'mm}.";
            if (Math.Abs(satLoop.Latitude - lat) > 0.02 || Math.Abs(satLoop.Longitude - lon) > 0.02)
                text += " ATTENTION : images enregistrées pour un autre lieu.";
            if (satError != null) text += $" Actualisation impossible ({satError}), dernières images affichées.";
            SatStatusText.Text = text;
        }

        private bool updatingSlider;

        private void ShowSatFrame(int i) {
            if (FrameCount == 0) return;
            satIndex = Math.Max(0, Math.Min(FrameCount - 1, i));
            if (RadarOn && radarFrames != null && radarFrames.Count > 0) {
                // Radar animé, sur l'image satellite la plus proche dans le temps
                var rf = radarFrames[satIndex];
                RadarImage.Source = rf.Image;
                SatelliteFrame best = null;
                if (satLoop != null)
                    foreach (var sf in satLoop.Frames)
                        if (best == null || Math.Abs((sf.Utc - rf.Utc).TotalMinutes) < Math.Abs((best.Utc - rf.Utc).TotalMinutes)) best = sf;
                SatImage.Source = best?.Image;
                var rl = rf.Utc.ToLocalTime();
                SatOverlayText.Text = $"Radar {rl:ddd d MMM HH'h'mm}";
                SatTimeText.Text = $"Radar de {rl:HH'h'mm} ({Ago(rf.Utc)}) · {satIndex + 1}/{FrameCount}" +
                                   (best != null ? $" ; satellite de {best.Utc.ToLocalTime():HH'h'mm}" : "");
            } else {
                RadarImage.Source = null;
                var f = satLoop.Frames[satIndex];
                SatImage.Source = f.Image;
                var local = f.Utc.ToLocalTime();
                SatOverlayText.Text = $"{local:ddd d MMM HH'h'mm}";
                SatTimeText.Text = $"Image de {local:HH'h'mm} ({Ago(f.Utc)}) · {satIndex + 1}/{FrameCount}";
            }
            updatingSlider = true;
            SatSlider.Value = satIndex;
            updatingSlider = false;
        }

        private void SatSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (updatingSlider || FrameCount == 0) return;
            StopSatAnimation();
            ShowSatFrame((int)Math.Round(e.NewValue));
        }

        private void SatPlay_Click(object sender, RoutedEventArgs e) {
            if (satTimer == null) return;
            if (satTimer.IsEnabled) StopSatAnimation(); else StartSatAnimation();
        }

        private void SatPrev_Click(object sender, RoutedEventArgs e) {
            if (FrameCount == 0) return;
            StopSatAnimation();
            ShowSatFrame((satIndex - 1 + FrameCount) % FrameCount);
        }

        private void SatNext_Click(object sender, RoutedEventArgs e) {
            if (FrameCount == 0) return;
            StopSatAnimation();
            ShowSatFrame((satIndex + 1) % FrameCount);
        }

        #region Radar de précipitations (RainViewer)

        private List<RadarFrame> radarFrames;
        private string radarError;

        private bool RadarOn => RadarBox?.IsChecked == true;

        /// <summary>Nombre d'images de l'animation : radar s'il est affiché, sinon satellite.</summary>
        private int FrameCount => RadarOn && radarFrames != null && radarFrames.Count > 0 ? radarFrames.Count : (satLoop?.Frames.Count ?? 0);

        private static string Ago(DateTime utc) {
            var age = DateTime.UtcNow - utc;
            return age.TotalMinutes < 90 ? $"il y a {age.TotalMinutes:0} min" : age.TotalHours < 48 ? $"il y a {age.TotalHours:0.#} h" : $"il y a {age.TotalDays:0} jours";
        }

        private void RadarLabel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
            RadarBox.IsChecked = RadarBox.IsChecked != true;   // déclenche RadarBox_Changed

        private async void RadarBox_Changed(object sender, RoutedEventArgs e) {
            if (!satReady) return;
            RadarLink.Visibility = RadarOn ? Visibility.Visible : Visibility.Collapsed;
            StopSatAnimation();
            if (RadarOn) {
                satCts?.Cancel();
                satCts = new CancellationTokenSource();
                await RadarDownloadAsync(satCts.Token);
            }
            ShowLoop();
            if (FrameCount > 1) StartSatAnimation();
        }

        /// <summary>Images radar récentes sur la même zone que l'image satellite.</summary>
        private async Task RadarDownloadAsync(CancellationToken token) {
            radarError = null;
            var (siteLat, siteLon) = Site;
            double lat = satLoop?.Latitude ?? siteLat, lon = satLoop?.Longitude ?? siteLon, half = satLoop?.HalfSizeDeg ?? SatHalf;
            var progress = new Progress<string>(t => { if (!token.IsCancellationRequested) SatStatusText.Text = t; });
            try {
                radarFrames = await RadarService.FetchAsync(lat, lon, half, SatelliteService.HalfLonDeg(lat, half), SatelliteService.ImageSize,
                                                            13, progress, token);
                if (radarFrames.Count == 0) radarError = "aucune image radar disponible";
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                return;
            } catch (Exception ex) {
                radarError = ex.Message;
                radarFrames = null;
                NINA.Core.Utility.Logger.Warning($"Planitario : radar RainViewer indisponible ({radarError})");
            }
            UpdateSatStatus();
            if (radarError != null) SatStatusText.Text += $" Radar indisponible ({radarError}).";
            else if (radarFrames != null) SatStatusText.Text += $" Radar : {radarFrames.Count} image(s), de {radarFrames[0].Utc.ToLocalTime():HH'h'mm} à {radarFrames[radarFrames.Count - 1].Utc.ToLocalTime():HH'h'mm}.";
        }

        #endregion

        private void StartSatAnimation() {
            if (satTimer == null || FrameCount < 2) return;
            satTimer.Tag = null;
            satTimer.Start();
            SatPlayButton.Content = "Pause";
        }

        private void StopSatAnimation() {
            satTimer?.Stop();
            SatPlayButton.Content = "Lecture";
        }
    }
}
