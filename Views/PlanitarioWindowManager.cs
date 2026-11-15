using System.Windows;

namespace Planitario.Views {

    /// <summary>Une seule fenêtre de planétarium à la fois, attachée à la fenêtre principale de NINA.</summary>
    internal static class PlanitarioWindowManager {

        private static PlanitarioWindow window;

        public static bool IsOpen => window != null;

        public static void Show() {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.Invoke(() => {
                if (window == null) {
                    window = new PlanitarioWindow();
                    if (app.MainWindow != null && app.MainWindow != window) {
                        window.Owner = app.MainWindow;
                    }
                    window.Closed += (s, e) => window = null;
                    window.Show();
                    // Ouverture en plein écran, sur l'écran de NINA (après Show : la marge de la fenêtre agrandie s'applique)
                    window.WindowState = WindowState.Maximized;
                } else {
                    if (window.WindowState == WindowState.Minimized) {
                        window.WindowState = WindowState.Maximized;
                    }
                    window.Activate();
                }
            });
        }

        public static void Close() {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.Invoke(() => window?.Close());
        }
    }
}
