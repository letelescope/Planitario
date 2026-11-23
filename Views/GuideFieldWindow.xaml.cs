using NINA.Core.Utility;
using Planitario.Core;
using Planitario.Services;
using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Planitario.Views {

    /// <summary>
    /// Outils › Champ du guidage : astrométrie de la caméra principale puis de la caméra de guidage (via PHD2),
    /// différence d'orientation et cadre bleu sur le planétarium. Le résultat est mémorisé d'une session à l'autre
    /// et n'est remesuré qu'avec le bouton.
    /// </summary>
    public partial class GuideFieldWindow : Window {

        private readonly PlanitarioWindow main;
        private CancellationTokenSource cts;

        public GuideFieldWindow(PlanitarioWindow main) {
            InitializeComponent();
            this.main = main;
            foreach (var t in new[] { "Actuelle", "2 s", "3 s", "5 s", "8 s" }) ExposureBox.Items.Add(t);
            ExposureBox.SelectedIndex = 2;
            Closed += (s, e) => cts?.Cancel();
            UpdateGuider();
            ShowField(GuideFieldService.Current);
        }

        #region Guidage connecté

        private enum GuiderKind { None, Phd2, InternalGuider, Other }

        private static GuiderKind Detect(out string description) {
            description = "Aucun guidage connecté dans NINA.";
            try {
                var g = PlanitarioPlugin.Current?.Guider;
                if (g == null) return GuiderKind.None;
                var info = g.GetInfo();
                if (info == null || !info.Connected) return GuiderKind.None;
                var device = g.GetType().GetMethod("GetDevice")?.Invoke(g, null);
                string typeName = device?.GetType().Name ?? string.Empty;
                string name = info.Name ?? string.Empty;
                if (typeName.IndexOf("PHD2", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("PHD2", StringComparison.OrdinalIgnoreCase) >= 0) {
                    description = "Guidage : PHD2 (connecté).";
                    return GuiderKind.Phd2;
                }
                if (name.IndexOf("Internal Guider", StringComparison.OrdinalIgnoreCase) >= 0 || typeName.IndexOf("InternalGuider", StringComparison.OrdinalIgnoreCase) >= 0) {
                    description = InternalGuiderExport() != null
                        ? "Guidage : Internal Guider (connecté)."
                        : "Guidage : Internal Guider (connecté), mais cette version ne transmet pas ses images : mets Internal Guider à jour (0.3.1 ou plus).";
                    return GuiderKind.InternalGuider;
                }
                description = $"Guidage : {name} : cet outil ne peut pas récupérer ses images.";
                return GuiderKind.Other;
            } catch (Exception ex) {
                description = $"Guidage : état inconnu ({ex.Message}).";
                return GuiderKind.None;
            }
        }

        /// <summary>L'outil est-il utilisable avec le guidage connecté ? (pour le menu Outils)</summary>
        public static bool GuiderSupported(out string description) {
            var kind = Detect(out description);
            return kind == GuiderKind.Phd2 || (kind == GuiderKind.InternalGuider && InternalGuiderExport() != null);
        }

        /// <summary>
        /// Internal Guider connecté et capable de mettre à jour sa calibration après une rotation (0.3.2 et suivantes) ?
        /// Sinon, description donne la raison (PHD2 : impossible sans rotateur connecté dans PHD2).
        /// </summary>
        public static bool CanUpdateCalibration(out string description) {
            var kind = Detect(out description);
            if (kind == GuiderKind.Phd2) {
                description = "PHD2 ne permet pas de modifier sa calibration de l'extérieur : il la corrige seul uniquement avec un rotateur connecté dans PHD2. Après une rotation à la main, recalibre dans PHD2.";
                return false;
            }
            if (kind != GuiderKind.InternalGuider) { description = "Demande Internal Guider connecté dans NINA."; return false; }
            if (InternalGuiderExport()?.GetMethod("UpdateCalibrationForRotationAsync") == null) {
                description = "Mets Internal Guider à jour (0.3.2 ou plus) pour cette fonction.";
                return false;
            }
            description = "Après la rotation, Internal Guider garde ses vitesses de calibration et remesure l'orientation des axes avec une impulsion par axe.";
            return true;
        }

        /// <summary>Demande à Internal Guider de mettre à jour sa calibration ; null si c'est fait, sinon la raison.</summary>
        public static async System.Threading.Tasks.Task<string> UpdateInternalGuiderCalibrationAsync(double deltaDeg, CancellationToken token) {
            var m = InternalGuiderExport()?.GetMethod("UpdateCalibrationForRotationAsync");
            if (m == null) return "Internal Guider ne propose pas cette fonction : mets-le à jour";
            try {
                return await (System.Threading.Tasks.Task<string>)m.Invoke(null, new object[] { deltaDeg, token });
            } catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null) {
                return ex.InnerException.Message;
            }
        }

        /// <summary>Classe d'export d'Internal Guider (version 0.3.1 et suivantes), cherchée par réflexion : aucune dépendance de compilation.</summary>
        private static Type InternalGuiderExport() {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) {
                var t = asm.GetType("NINA.Plugin.InternalGuider.GuideFrameExport", false);
                if (t != null) return t;
            }
            return null;
        }

        /// <summary>Dernière image d'Internal Guider : pixels, dimensions, profondeur et échelle.</summary>
        private static (ushort[] pixels, int w, int h, int depth, double scale) GrabInternalGuider() {
            var t = InternalGuiderExport() ?? throw new InvalidOperationException("Internal Guider ne transmet pas ses images : mets-le à jour");
            try {
                var r = (object[])t.GetMethod("GetLastFrame").Invoke(null, new object[] { 60.0 });
                return ((ushort[])r[0], (int)r[1], (int)r[2], (int)r[3], (double)r[4]);
            } catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException != null) {
                throw new InvalidOperationException(ex.InnerException.Message);
            }
        }

        private void UpdateGuider() {
            bool ok = GuiderSupported(out string d);
            GuiderText.Text = d;
            MeasureButton.IsEnabled = ok && cts == null;
            // La durée de pose ne s'applique qu'à PHD2 (Internal Guider : on prend sa dernière image telle quelle)
            ExposureBox.IsEnabled = Detect(out _) == GuiderKind.Phd2;
        }

        #endregion

        private int ExposureMs => ExposureBox.SelectedIndex switch { 1 => 2000, 2 => 3000, 3 => 5000, 4 => 8000, _ => 0 };

        private async void Measure_Click(object sender, RoutedEventArgs e) {
            UpdateGuider();
            if (!MeasureButton.IsEnabled) return;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            MeasureButton.IsEnabled = false;
            string guidePath = null;
            var progress = new Progress<string>(t => { if (!token.IsCancellationRequested) StatusText.Text = t; });
            try {
                // 1. Caméra principale : pose et astrométrie (image incrustée comme après « Pointer et centrer »)
                StatusText.Text = "Caméra principale : pose et astrométrie…";
                main.Map.Display.CameraShot = true;
                var pos = NinaActions.TelescopePosition();
                Vec3? hint = pos.HasValue ? Vec3.FromSpherical(pos.Value.raDeg * SkyMath.Deg, pos.Value.decDeg * SkyMath.Deg) : (Vec3?)null;
                string err = await CameraShotService.CaptureAndSolveAsync(hint, main.Map.FrameRotationDeg, token);
                if (err != null) { StatusText.Text = $"Caméra principale : {err}."; return; }
                var shot = CameraShotService.Current;
                if (shot == null) { StatusText.Text = "Caméra principale : pas de résultat d'astrométrie."; return; }

                // 2. Caméra de guidage : image et échelle fournies par PHD2 ou par Internal Guider
                var kind = Detect(out _);
                string source;
                CameraShotService.SolveOutcome g;
                string gerr;
                if (kind == GuiderKind.InternalGuider) {
                    source = "Internal Guider";
                    StatusText.Text = "Caméra de guidage : dernière image d'Internal Guider…";
                    var (pixels, w, h, depth, scale) = GrabInternalGuider();
                    StatusText.Text = $"Caméra de guidage : astrométrie ({scale:0.00}″/px)…";
                    (g, gerr) = await CameraShotService.SolveRawAsync(pixels, w, h, depth, scale, shot.CenterJ2000, token);
                } else {
                    source = "PHD2";
                    var gs = PlanitarioPlugin.Current.Profiles.ActiveProfile.GuiderSettings;
                    string host = string.IsNullOrWhiteSpace(gs.PHD2ServerUrl) ? "localhost" : gs.PHD2ServerUrl;
                    var (path, scale) = await Phd2Frame.GrabAsync(host, gs.PHD2ServerPort, ExposureMs, progress, token);
                    guidePath = path;
                    // 3. Astrométrie de l'image de guidage (le centre principal sert d'indice)
                    StatusText.Text = $"Caméra de guidage : astrométrie ({scale:0.00}″/px)…";
                    (g, gerr) = await CameraShotService.SolveFileAsync(path, scale, shot.CenterJ2000, token);
                }
                if (gerr != null) { StatusText.Text = $"Caméra de guidage : {gerr}."; return; }

                var field = GuideFieldService.Relative(shot.CenterJ2000, shot.PositionAngleDeg, g.CenterJ2000, g.PositionAngleDeg,
                                                       g.WidthDeg, g.HeightDeg, g.PixScaleArcsec, source);
                GuideFieldService.Set(field);
                main.Map.Display.GuideField = true;
                ShowField(field);
                StatusText.Text = "Mesure terminée : le cadre bleu est affiché sur le planétarium.";
                Logger.Info($"Planitario : champ du guidage mesuré, écart d'orientation {field.RotationDiffDeg:0.0}°, écart des centres {field.SeparationArcmin:0.0}'");
            } catch (OperationCanceledException) {
                // fenêtre fermée
            } catch (Exception ex) {
                StatusText.Text = ex.Message;
                Logger.Warning($"Planitario : champ du guidage : {ex.Message}");
            } finally {
                if (guidePath != null) { try { File.Delete(guidePath); } catch { } }
                cts = null;
                if (IsLoaded) UpdateGuider();
            }
        }

        private void ShowField(GuideField f) {
            if (f == null) {
                DiffText.Text = MainText.Text = GuideText.Text = FieldText.Text = OffsetText.Text = DateText.Text = "–";
                return;
            }
            DiffText.Text = $"{f.RotationDiffDeg:+0.0;-0.0;0.0}°";
            MainText.Text = $"angle {f.MainPositionAngleDeg:0.0}°";
            GuideText.Text = $"angle {f.GuidePositionAngleDeg:0.0}°, {f.PixScaleArcsec:0.00}″/px ({f.Source})";
            FieldText.Text = $"{Size(f.WidthDeg)} × {Size(f.HeightDeg)}";
            OffsetText.Text = f.SeparationArcmin >= 60 ? $"{f.SeparationArcmin / 60:0.00}°" : $"{f.SeparationArcmin:0.0}′";
            DateText.Text = $"{f.MeasuredLocal:dd/MM/yyyy HH'h'mm}";
        }

        private static string Size(double deg) => deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}′";

        private void Clear_Click(object sender, RoutedEventArgs e) {
            GuideFieldService.Clear();
            ShowField(null);
            StatusText.Text = "Champ du guidage effacé.";
        }

        private void Close_Click(object sender, RoutedEventArgs e) {
            cts?.Cancel();
            Close();
        }
    }
}
