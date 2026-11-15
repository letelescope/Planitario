using NINA.Core.Locale;
using NINA.Core.Utility;
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace Planitario.Services {

    /// <summary>
    /// Fait disparaître la notification « Coordonnées acquises à partir de Stellarium » que le cadrage NINA affiche
    /// après chaque Import, inutile quand c'est Planitario qui répond.
    /// NINA ne permet pas de la désactiver : on la ferme dès qu'elle apparaît, par réflexion sur le gestionnaire
    /// de notifications de NINA (bibliothèque ToastNotifications en 3.2, gestionnaire maison dans les versions suivantes).
    /// En cas d'échec, rien ne se passe : la notification reste affichée comme avant.
    /// </summary>
    internal static class NotificationSuppressor {

        private static int generation;
        private static bool failed;

        /// <summary>À appeler quand NINA interroge le planétarium pour un Import.</summary>
        public static void SuppressPlanetariumSuccess() {
            if (failed) return;
            var app = Application.Current;
            if (app == null) return;

            string message;
            try {
                message = string.Format(Loc.Instance["LblPlanetariumCoordsOk"], "Stellarium");
            } catch {
                return;
            }

            // Surveillance pendant quelques secondes : la notification arrive après la réponse du serveur
            int gen = Interlocked.Increment(ref generation);
            Task.Run(async () => {
                var until = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < until && gen == Volatile.Read(ref generation) && !failed) {
                    await Task.Delay(50);
                    try {
                        bool closed = await app.Dispatcher.InvokeAsync(() => TryClose(message));
                        if (closed) return;
                    } catch (Exception ex) {
                        failed = true;
                        Logger.Debug($"Planitario : notification Stellarium non masquée : {ex.Message}");
                    }
                }
            });
        }

        private static bool TryClose(string message) {
            var notificationType = typeof(NINA.Core.Utility.Notification.Notification);
            const BindingFlags staticField = BindingFlags.NonPublic | BindingFlags.Static;

            // NINA 3.3 et suivants : NotificationManager avec Notifications et Close(n)
            var manager = notificationType.GetField("manager", staticField)?.GetValue(null);
            if (manager != null) {
                var list = manager.GetType().GetProperty("Notifications")?.GetValue(manager) as IEnumerable;
                var close = manager.GetType().GetMethod("Close");
                if (list == null || close == null) { failed = true; return true; }
                var targets = list.Cast<object>().Where(n => Equals(n.GetType().GetProperty("Message")?.GetValue(n), message)).ToList();
                foreach (var n in targets) close.Invoke(manager, new[] { n });
                return targets.Count > 0;
            }

            // NINA 3.2 : Notifier (ToastNotifications) et ClearMessages(new ClearByMessage(message))
            var notifier = notificationType.GetField("notifier", staticField)?.GetValue(null);
            if (notifier == null) { failed = true; return true; }
            var clearType = notifier.GetType().Assembly.GetType("ToastNotifications.Lifetime.Clear.ClearByMessage");
            var clearMethod = notifier.GetType().GetMethods()
                .FirstOrDefault(m => m.Name == "ClearMessages" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IClearStrategy");
            if (clearType == null || clearMethod == null) { failed = true; return true; }
            clearMethod.Invoke(notifier, new[] { Activator.CreateInstance(clearType, message) });
            return false; // pas de moyen simple de savoir si elle était là : on continue de surveiller
        }
    }
}
