using NINA.Core.Utility;
using Planitario.Core;
using Planitario.Services;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Planitario.Views {

    /// <summary>
    /// Outils › Ajuster la caméra : poses et astrométrie en boucle pour aligner à la main la rotation de la caméra
    /// sur celle du cadre. Chaque image résolue est incrustée dans le planétarium (comme après « Pointer et centrer »)
    /// et la fenêtre indique, sur l'arrière de la caméra, dans quel sens et de combien la tourner.
    /// </summary>
    public partial class CameraRotationWindow : Window {

        private const double ToleranceDeg = 0.5;
        private const int MaxFailures = 3;

        private readonly PlanitarioWindow main;
        private CancellationTokenSource cts;
        private int shots;
        private double? firstPa, lastPa;   // angle de la caméra à la première et à la dernière mesure
        private bool updatingCalibration;

        public CameraRotationWindow(PlanitarioWindow main) {
            InitializeComponent();
            this.main = main;
            Back.ToleranceDeg = ToleranceDeg;
            main.FrameSettingsChanged += OnFrameChanged;
            Closed += (s, e) => {
                cts?.Cancel();
                main.FrameSettingsChanged -= OnFrameChanged;
            };
            UpdateDisplay();
            StatusText.Text = "Clique sur « Ajuster » pour lancer les poses.";

            // Mise à jour de la calibration : seulement avec Internal Guider 0.3.2+ (PHD2 ne le permet pas)
            bool canUpdate = GuideFieldWindow.CanUpdateCalibration(out string why);
            CalibrationBox.IsEnabled = canUpdate;
            CalibrationLabel.Opacity = canUpdate ? 1 : 0.5;
            CalibrationBox.ToolTip = CalibrationLabel.ToolTip = why;
            ToolTipService.SetShowOnDisabled(CalibrationBox, true);
        }

        private double TargetRotation => main.Map.FrameRotationDeg;

        private void OnFrameChanged(object sender, EventArgs e) => UpdateDisplay();

        private void InvertBox_Changed(object sender, RoutedEventArgs e) => UpdateDisplay();

        private async void Adjust_Click(object sender, RoutedEventArgs e) {
            if (cts != null) return;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            AdjustButton.IsEnabled = false;
            main.Map.Display.CameraShot = true;   // l'incrustation doit être visible
            int failures = 0;
            try {
                while (!token.IsCancellationRequested) {
                    shots++;
                    StatusText.Text = $"Pose {shots} : exposition et astrométrie…";
                    var pos = NinaActions.TelescopePosition();
                    Vec3? hint = pos.HasValue ? Vec3.FromSpherical(pos.Value.raDeg * SkyMath.Deg, pos.Value.decDeg * SkyMath.Deg) : (Vec3?)null;
                    string error = await CameraShotService.CaptureAndSolveAsync(hint, TargetRotation, token);
                    if (token.IsCancellationRequested) break;
                    if (error != null) {
                        failures++;
                        StatusText.Text = $"Pose {shots} : {error}" + (failures < MaxFailures ? ". Nouvel essai…" : ".");
                        Logger.Warning($"Planitario : ajustement de la caméra, pose {shots} : {error}");
                        if (failures >= MaxFailures) {
                            StatusText.Text = $"Arrêt après {MaxFailures} échecs consécutifs : {error}. Vérifie la caméra et les réglages d'astrométrie.";
                            break;
                        }
                        await Task.Delay(1500, token);
                        continue;
                    }
                    failures = 0;
                    var s = CameraShotService.Current;
                    if (s != null) { if (!firstPa.HasValue) firstPa = s.PositionAngleDeg; lastPa = s.PositionAngleDeg; }
                    UpdateDisplay();
                    StatusText.Text = $"Pose {shots} résolue à {DateTime.Now:HH'h'mm:ss}. Tourne la caméra, la mesure suivante est en cours…";
                }
            } catch (OperationCanceledException) {
                // Stop ou fermeture
            } catch (Exception ex) {
                StatusText.Text = $"Erreur : {ex.Message}";
                Logger.Error($"Planitario : ajustement de la caméra : {ex.Message}");
            } finally {
                cts = null;
                if (IsLoaded) AdjustButton.IsEnabled = true;
            }
        }

        private void InvertLabel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
            InvertBox.IsChecked = InvertBox.IsChecked != true;

        private void CalibrationLabel_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) {
            if (CalibrationBox.IsEnabled) CalibrationBox.IsChecked = CalibrationBox.IsChecked != true;
        }

        /// <summary>
        /// Stop : arrête les poses ; si demandé, met à jour la calibration d'Internal Guider avec la rotation mesurée
        /// entre la première et la dernière astrométrie, puis ferme la fenêtre (elle reste ouverte en cas d'échec).
        /// </summary>
        private async void Stop_Click(object sender, RoutedEventArgs e) {
            cts?.Cancel();
            if (updatingCalibration) return;
            if (CalibrationBox.IsChecked == true && firstPa.HasValue && lastPa.HasValue) {
                double delta = ((lastPa.Value - firstPa.Value) % 360 + 540) % 360 - 180;
                if (Math.Abs(delta) >= 0.3) {
                    updatingCalibration = true;
                    AdjustButton.IsEnabled = false;
                    StatusText.Text = $"Rotation de {delta:+0.0;-0.0;0.0}° : mise à jour de la calibration d'Internal Guider (une impulsion par axe)…";
                    string err;
                    try {
                        err = await GuideFieldWindow.UpdateInternalGuiderCalibrationAsync(delta, CancellationToken.None);
                    } catch (Exception ex) {
                        err = ex.Message;
                    }
                    updatingCalibration = false;
                    if (err != null) {
                        StatusText.Text = $"Calibration non mise à jour : {err}. Stop pour fermer.";
                        CalibrationBox.IsChecked = false;
                        Logger.Warning($"Planitario : mise à jour de la calibration d'Internal Guider : {err}");
                        return;
                    }
                    Logger.Info($"Planitario : calibration d'Internal Guider mise à jour après une rotation de {delta:0.0}°");
                    NINA.Core.Utility.Notification.Notification.ShowSuccess($"Planitario : calibration du guidage mise à jour (rotation de {delta:+0.0;-0.0;0.0}°).");
                }
            }
            Close();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Stop_Click(sender, e);

        /// <summary>Écart caméra − cadre et sens de rotation, avec la rotation du cadre actuelle.</summary>
        private void UpdateDisplay() {
            double target = TargetRotation;
            TargetText.Text = $"Rotation du cadre : {target:0.0}°";
            var shot = CameraShotService.Current;
            if (shot == null || shot.FileName != null || shots == 0) {
                Back.TurnDeg = double.NaN;
                ResultText.Text = string.Empty;
                return;
            }
            // Écart ramené entre −90° et +90° : un capteur retourné de 180° cadre de la même façon
            double d = ((shot.PositionAngleDeg - target) % 180 + 180) % 180;
            if (d > 90) d -= 180;
            // Angle de position croissant = capteur tourné dans le sens anti-horaire, caméra vue de l'arrière :
            // un écart positif se corrige en tournant dans le sens horaire. Image en miroir : sens inversé.
            double turn = d;
            if (shot.Flipped) turn = -turn;
            if (InvertBox.IsChecked == true) turn = -turn;
            Back.TurnDeg = turn;
            ResultText.Text = Math.Abs(d) <= ToleranceDeg
                ? $"Caméra alignée sur le cadre : {shot.PositionAngleDeg:0.0}° (écart {d:+0.0;-0.0;0.0}°)"
                : $"Caméra à {shot.PositionAngleDeg:0.0}°, écart {d:+0.0;-0.0;0.0}° : tourner de {Math.Abs(d):0.0}° " +
                  (turn > 0 ? "dans le sens horaire" : "dans le sens anti-horaire");
        }
    }
}
