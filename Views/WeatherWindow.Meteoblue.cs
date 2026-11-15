using Microsoft.Web.WebView2.Core;
using NINA.Core.Utility;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;

namespace Planitario.Views {

    /// <summary>
    /// Onglet « meteoblue » : widgets gratuits de meteoblue (Astronomie, Cartes…) affichés tels quels dans un
    /// navigateur intégré (WebView2, déjà fourni avec NINA). Le code d'intégration est généré par l'utilisateur sur
    /// meteoblue.com (compte nécessaire) puis collé ici ; il est utilisé sans modification, comme l'exigent les
    /// conditions des widgets, et rien n'est extrait de leur contenu.
    /// </summary>
    public partial class WeatherWindow {

        private bool mbInitialized, mbReady;

        private static string MbCodePath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario", "meteoblue_widget.html");

        private static string LoadMbCode() {
            try { return File.Exists(MbCodePath) ? File.ReadAllText(MbCodePath) : string.Empty; } catch { return string.Empty; }
        }

        private async Task InitMeteoblueAsync() {
            if (mbInitialized) return;
            mbInitialized = true;
            string code = LoadMbCode();
            MbCodeBox.Text = code;
            if (string.IsNullOrWhiteSpace(code)) {
                MbSetupPanel.Visibility = Visibility.Visible;
                return;
            }
            await ShowMeteoblueAsync(code);
        }

        // Le code fourni par meteoblue fixe souvent une hauteur d'iframe trop faible pour une fenêtre de bureau :
        // on lui donne au moins la hauteur de l'onglet (l'adresse et le contenu du widget restent inchangés).
        private async Task ShowMeteoblueAsync(string code) {
            if (string.IsNullOrWhiteSpace(code)) {
                MbWeb.Visibility = Visibility.Collapsed;
                MbEmptyText.Visibility = Visibility.Visible;
                return;
            }
            try {
                if (!mbReady) {
                    // Dossier de données propre à Planitario : n'interfère pas avec celui de NINA
                    string dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NINA", "Planitario", "WebView2");
                    var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
                    await MbWeb.EnsureCoreWebView2Async(env);
                    // Liens et fenêtres du widget : ouverts dans le navigateur de l'ordinateur
                    MbWeb.CoreWebView2.NewWindowRequested += (s, e) => {
                        e.Handled = true;
                        OpenExternal(e.Uri);
                    };
                    MbWeb.CoreWebView2.NavigationStarting += (s, e) => {
                        if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase) && e.IsUserInitiated) {
                            e.Cancel = true;
                            OpenExternal(e.Uri);
                        }
                    };
                    mbReady = true;
                }
                string html = "<!DOCTYPE html><html><head><meta charset='utf-8'>" +
                              "<style>html,body{margin:0;padding:8px;background:#1e2329;color:#ddd;font-family:Segoe UI,sans-serif}" +
                              "iframe{max-width:100%;display:block;margin:0 auto 12px auto;min-height:calc(100vh - 70px)}" +
                              "a{color:#7fb8ff}</style></head><body>" +
                              code + "</body></html>";
                MbWeb.NavigateToString(html);
                MbEmptyText.Visibility = Visibility.Collapsed;
                MbWeb.Visibility = Visibility.Visible;
            } catch (Exception ex) {
                Logger.Warning($"Planitario : navigateur intégré indisponible pour meteoblue ({ex.Message})");
                MbWeb.Visibility = Visibility.Collapsed;
                MbEmptyText.Visibility = Visibility.Visible;
                MbEmptyText.Text = $"Navigateur intégré (WebView2) indisponible : {ex.Message}\nUtilise le lien « Astronomy Seeing sur meteoblue.com ».";
            }
        }

        private static void OpenExternal(string uri) {
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            } catch { }
        }

        private void MbConfigure_Click(object sender, RoutedEventArgs e) {
            MbCodeBox.Text = LoadMbCode();
            MbSetupPanel.Visibility = MbSetupPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void MbSave_Click(object sender, RoutedEventArgs e) {
            string code = MbCodeBox.Text?.Trim() ?? string.Empty;
            if (code.Length > 0 && code.IndexOf("meteoblue", StringComparison.OrdinalIgnoreCase) < 0) {
                MbEmptyText.Text = "Ce code ne ressemble pas à un widget meteoblue : copie le code HTML fourni par le configurateur.";
                MbEmptyText.Visibility = Visibility.Visible;
                return;
            }
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(MbCodePath));
                File.WriteAllText(MbCodePath, code);
            } catch (Exception ex) {
                Logger.Warning($"Planitario : code du widget meteoblue non enregistré ({ex.Message})");
            }
            MbSetupPanel.Visibility = Visibility.Collapsed;
            MbEmptyText.Text = "Aucun widget meteoblue enregistré. Clique sur « Configurer le widget… ».";
            await ShowMeteoblueAsync(code);
        }

        private void MbCancel_Click(object sender, RoutedEventArgs e) => MbSetupPanel.Visibility = Visibility.Collapsed;

        private async void MbReload_Click(object sender, RoutedEventArgs e) => await ShowMeteoblueAsync(LoadMbCode());
    }
}
