using NINA.Astrometry;
using NINA.Core.Utility;
using NINA.Core.Utility.Notification;
using NINA.Sequencer.Container;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Planitario.Services {

    public enum SlewMode { Slew, Center, CenterAndRotate }

    /// <summary>
    /// Actions vers NINA : on passe par l'assistant de cadrage pour profiter de toute sa logique
    /// (pointage, astrométrie, synchronisation, rotateur, ajout au séquenceur) au lieu de la refaire.
    /// À appeler sur le fil de l'interface.
    /// </summary>
    public static class NinaActions {

        public static bool TelescopeConnected {
            get {
                try { return PlanitarioPlugin.Current?.Telescope?.GetInfo()?.Connected == true; } catch { return false; }
            }
        }

        public static bool RotatorConnected {
            get {
                try { return PlanitarioPlugin.Current?.Rotator?.GetInfo()?.Connected == true; } catch { return false; }
            }
        }

        // Dernière position lue directement sur la monture (voir ReadLivePosition)
        private static (double raDeg, double decDeg, DateTime atUtc)? livePosition;

        /// <summary>
        /// Lecture directe désactivée : elle s'est révélée figée alors que NINA voyait la monture bouger.
        /// On revient alors à la position de NINA jusqu'au redémarrage du plugin.
        /// </summary>
        public static bool LiveDisabled { get; private set; }

        public static void DisableLive(string reason) {
            if (LiveDisabled) return;
            LiveDisabled = true;
            livePosition = null;
            Logger.Info($"Planitario : lecture directe de la position désactivée ({reason}), position de NINA utilisée");
        }

        private static DateTime lastLiveLog;

        /// <summary>
        /// Lit la position directement sur la monture, sans attendre le rafraîchissement de NINA
        /// (toutes les 2 s par défaut). Coordonnées J2000 en degrés, hauteur et azimut en degrés.
        /// À appeler hors du fil de l'interface : c'est un appel au pilote.
        /// </summary>
        public static (double raDeg, double decDeg, double altDeg, double azDeg)? ReadLivePosition() {
            if (LiveDisabled) return null;
            try {
                var device = PlanitarioPlugin.Current?.Telescope?.GetDevice() as NINA.Equipment.Interfaces.ITelescope;
                if (device == null || !device.Connected) return null;
                double raH = device.RightAscension, dec = device.Declination;
                // Valeurs par défaut de NINA quand le pilote ne répond pas (-1) ou hors limites : on ignore
                if (double.IsNaN(raH) || double.IsNaN(dec) || raH < 0 || raH >= 24.0001 || dec < -90 || dec > 90) {
                    Logger.Debug($"Planitario : lecture directe invalide (AD {raH} h, Déc {dec}°)");
                    return null;
                }
                // Même système de coordonnées que NINA : une monture qui annonce « Other / inconnu » (EQMOD…)
                // est traitée en J2000 par NINA ; prendre celui du pilote décalerait la mire d'environ 20'
                var epoch = PlanitarioPlugin.Current?.Telescope?.GetInfo()?.EquatorialSystem ?? device.EquatorialSystem;
                var c = new Coordinates(Angle.ByHours(raH), Angle.ByDegree(dec), epoch).Transform(Epoch.J2000);
                double alt = device.Altitude, az = device.Azimuth;
                livePosition = (c.RADegrees, c.Dec, DateTime.UtcNow);
                if ((DateTime.UtcNow - lastLiveLog).TotalSeconds >= 1) {
                    lastLiveLog = DateTime.UtcNow;
                    Logger.Debug($"Planitario : lecture directe AD {raH:0.00000} h Déc {dec:0.0000}° ({epoch})");
                }
                return (c.RADegrees, c.Dec, alt, az);
            } catch (Exception ex) {
                Logger.Debug($"Planitario : lecture directe de la position : {ex.Message}");
                return null;
            }
        }

        /// <summary>Position de la monture telle que NINA la connaît (rafraîchie à son rythme), J2000 en degrés.</summary>
        public static (double raDeg, double decDeg)? NinaPosition() {
            try {
                var info = PlanitarioPlugin.Current?.Telescope?.GetInfo();
                if (info == null || !info.Connected || info.Coordinates == null) return null;
                var c = info.Coordinates.Transform(Epoch.J2000);
                return (c.RADegrees, c.Dec);
            } catch {
                return null;
            }
        }

        /// <summary>Position actuelle du télescope en J2000 (degrés), ou null.</summary>
        public static (double raDeg, double decDeg)? TelescopePosition() {
            // Une lecture directe récente est plus à jour que celle de NINA
            var live = livePosition;
            if (!LiveDisabled && live.HasValue && (DateTime.UtcNow - live.Value.atUtc).TotalSeconds < 2) return (live.Value.raDeg, live.Value.decDeg);
            return NinaPosition();
        }

        /// <summary>Place la cible (coordonnées J2000 en degrés, rotation NINA, nom) dans l'assistant de cadrage.</summary>
        public static async Task<bool> SetFramingTarget(double raDeg, double decDeg, double rotationDeg, string name) {
            var plugin = PlanitarioPlugin.Current;
            var fa = plugin?.Framing;
            if (fa == null) return false;
            var coords = new Coordinates(raDeg, decDeg, Epoch.J2000, Coordinates.RAType.Degrees);
            var dso = new DeepSkyObject(string.IsNullOrWhiteSpace(name) ? coords.ToString() : name, coords,
                                        plugin.Profile.ActiveProfile.AstrometrySettings.Horizon) {
                // SetCoordinates applique "360 - RotationPositionAngle" au rectangle, ce qui redonne cette valeur à l'affichage
                RotationPositionAngle = ((rotationDeg % 360) + 360) % 360
            };
            // Mosaïque de Planitario : mêmes panneaux et recouvrement dans le cadrage de NINA
            plugin.ApplyMosaicToNina();

            // NINA attend que la vue du cadrage ait une taille (BoundWidth/BoundHeight) avant de charger l'image.
            // Si l'onglet Cadrage n'a jamais été affiché (Planitario ouvert depuis l'onglet Acquisition),
            // cette taille reste à 0 et l'attente ne finit jamais : on donne une taille provisoire.
            // Dès que l'onglet Cadrage sera affiché, la vue la remplacera par sa vraie taille.
            if (fa.BoundWidth < 1 || fa.BoundHeight < 1) {
                fa.BoundWidth = 1200;
                fa.BoundHeight = 900;
                Logger.Debug("Planitario : vue du cadrage de NINA jamais affichée, taille provisoire 1200×900");
            }

            var setTask = fa.SetCoordinates(dso);
            var done = await Task.WhenAny(setTask, Task.Delay(TimeSpan.FromSeconds(60)));
            if (done != setTask) {
                Notification.ShowWarning("Planitario : le cadrage de NINA ne répond pas (chargement de l'image ?). Ouvre l'onglet Cadrage puis recommence.");
                return false;
            }
            return await setTask;
        }

        public static async Task<bool> SlewTo(double raDeg, double decDeg, double rotationDeg, string name, SlewMode mode) {
            if (!TelescopeConnected) {
                Notification.ShowWarning("Planitario : la monture n'est pas connectée.");
                return false;
            }
            // 1.9.0 : pointage annoncé aux autres plugins (Pianeta met son aperçu en pause pour que l'astrométrie ait la caméra,
            // puis note l'étoile de collimation) ; on attend sa réponse 10 s au plus
            var headers = PluginMessages.TargetHeaders(raDeg, decDeg, mode);
            await PluginMessages.PublishAsync(PluginMessages.SlewStarted, name, headers, TimeSpan.FromSeconds(10));
            bool ok = false;
            try {
                ok = await SlewToCore(raDeg, decDeg, rotationDeg, name, mode);
                return ok;
            } finally {
                headers["Success"] = ok;
                _ = PluginMessages.PublishAsync(PluginMessages.SlewEnded, name, headers, TimeSpan.FromSeconds(5));
            }
        }

        private static async Task<bool> SlewToCore(double raDeg, double decDeg, double rotationDeg, string name, SlewMode mode) {
            try {
                if (!await SetFramingTarget(raDeg, decDeg, rotationDeg, name)) return false;
                var fa = PlanitarioPlugin.Current.Framing;
                string parameter = mode == SlewMode.Center ? "Center" : mode == SlewMode.CenterAndRotate ? "Rotate" : "Slew";
                Logger.Info($"Planitario : {parameter} vers {name} (AD {raDeg:0.0000}°, Déc {decDeg:0.0000}°, rotation {rotationDeg:0.#}°)");
                var cmd = fa.SlewToCoordinatesCommand;
                await cmd.ExecuteAsync(parameter);
                // L'assistant de cadrage renvoie vrai/faux selon la réussite du pointage (et de l'astrométrie)
                if (cmd is AsyncCommand<bool> typed && typed.Execution != null) return typed.Execution.Result;
                return true;
            } catch (Exception ex) {
                Logger.Error($"Planitario : échec du pointage : {ex.Message}");
                Notification.ShowError($"Planitario : échec du pointage ({ex.Message})");
                return false;
            }
        }

        /// <summary>
        /// Annule le pointage / centrage en cours dans l'assistant de cadrage (même effet que sa croix d'annulation).
        /// La commande n'est pas dans l'interface publique : on la récupère par réflexion.
        /// </summary>
        public static void CancelSlew() {
            try {
                var fa = PlanitarioPlugin.Current?.Framing;
                var cmd = fa?.GetType().GetProperty("CancelSlewToCoordinatesCommand")?.GetValue(fa) as System.Windows.Input.ICommand;
                if (cmd != null && cmd.CanExecute(null)) {
                    cmd.Execute(null);
                    Logger.Info("Planitario : pointage annulé");
                }
            } catch (Exception ex) {
                Logger.Error($"Planitario : annulation impossible : {ex.Message}");
            }
        }

        /// <summary>
        /// Modèles de cible du séquenceur avancé (le conteneur « Deep Sky Object » de base, puis tes modèles),
        /// les mêmes que dans le menu « Ajouter la cible à la séquence » du cadrage.
        /// </summary>
        public static IList<IDeepSkyObjectContainer> SequenceTemplates() {
            try {
                var seq = PlanitarioPlugin.Current?.Sequence;
                if (seq == null || !seq.Initialized) return new List<IDeepSkyObjectContainer>();
                return seq.GetDeepSkyObjectContainerTemplates() ?? new List<IDeepSkyObjectContainer>();
            } catch (Exception ex) {
                Logger.Error($"Planitario : lecture des modèles de séquence impossible : {ex.Message}");
                return new List<IDeepSkyObjectContainer>();
            }
        }

        /// <summary>Libellé NINA dans la langue de l'utilisateur (repli si la clé manque).</summary>
        public static string Label(string key, string fallback) {
            try {
                var text = NINA.Core.Locale.Loc.Instance[key];
                return string.IsNullOrWhiteSpace(text) || text == key ? fallback : text;
            } catch {
                return fallback;
            }
        }

        /// <summary>Cibles déjà présentes dans les séquenceurs (simple et avancé), comme le menu du cadrage.</summary>
        public static IList<IDeepSkyObjectContainer> ExistingTargets() {
            try {
                var seq = PlanitarioPlugin.Current?.Sequence;
                if (seq == null || !seq.Initialized) return new List<IDeepSkyObjectContainer>();
                var list = new List<IDeepSkyObjectContainer>(seq.GetAllTargetsInSimpleSequence() ?? new List<IDeepSkyObjectContainer>());
                list.AddRange((seq.GetAllTargetsInAdvancedSequence() ?? new List<IDeepSkyObjectContainer>())
                    .Where(a => a.Target?.DeepSkyObject is DeepSkyObject));
                return list;
            } catch (Exception ex) {
                Logger.Error($"Planitario : lecture des cibles existantes impossible : {ex.Message}");
                return new List<IDeepSkyObjectContainer>();
            }
        }

        /// <summary>Séquenceur simple : même commande que « Séquenceur simple » du cadrage.</summary>
        public static Task<bool> AddToSimpleSequence(double raDeg, double decDeg, double rotationDeg, string name) =>
            RunFramingCommand(raDeg, decDeg, rotationDeg, name, "SetOldSequencerTargetCommand", null);

        /// <summary>Séquenceur avancé, avec le modèle choisi.</summary>
        public static Task<bool> AddToAdvancedSequence(double raDeg, double decDeg, double rotationDeg, string name, IDeepSkyObjectContainer template) =>
            RunFramingCommand(raDeg, decDeg, rotationDeg, name, "SetSequencerTargetCommand", template);

        /// <summary>Liste de cibles, avec le modèle choisi.</summary>
        public static Task<bool> AddToTargetList(double raDeg, double decDeg, double rotationDeg, string name, IDeepSkyObjectContainer template) =>
            RunFramingCommand(raDeg, decDeg, rotationDeg, name, "AddTargetToTargetListCommand", template);

        /// <summary>Remplace les coordonnées et la rotation d'une cible déjà dans un séquenceur.</summary>
        public static async Task<bool> UpdateExistingTarget(double raDeg, double decDeg, double rotationDeg, string name, IDeepSkyObjectContainer existing) {
            // La commande du cadrage s'appuie sur sa liste ExistingTargets : on la fait d'abord remplir
            if (!await SetFramingTarget(raDeg, decDeg, rotationDeg, name)) return false;
            var fa = PlanitarioPlugin.Current.Framing;
            if (!ExecuteByName(fa, "GetExistingSequencerTargetsCommand", null)) return false;
            return ExecuteByName(fa, "UpdateExistingTargetInSequencerCommand", existing);
        }

        /// <summary>Place la cible dans le cadrage, puis exécute une de ses commandes de séquence.</summary>
        private static async Task<bool> RunFramingCommand(double raDeg, double decDeg, double rotationDeg, string name, string command, object parameter) {
            try {
                if (!await SetFramingTarget(raDeg, decDeg, rotationDeg, name)) return false;
                return ExecuteByName(PlanitarioPlugin.Current.Framing, command, parameter);
            } catch (Exception ex) {
                Logger.Error($"Planitario : échec de l'ajout à la séquence : {ex.Message}");
                Notification.ShowError($"Planitario : échec de l'ajout à la séquence ({ex.Message})");
                return false;
            }
        }

        /// <summary>
        /// Exécute une commande de l'assistant de cadrage par son nom. Certaines ne sont pas dans son interface publique
        /// (séquenceur simple, liste de cibles…), on les récupère donc par réflexion.
        /// </summary>
        private static bool ExecuteByName(object framing, string command, object parameter) {
            var cmd = framing?.GetType().GetProperty(command)?.GetValue(framing) as System.Windows.Input.ICommand;
            if (cmd == null) {
                Logger.Error($"Planitario : commande {command} introuvable dans cette version de NINA");
                Notification.ShowError("Planitario : fonction indisponible dans cette version de NINA.");
                return false;
            }
            if (!cmd.CanExecute(parameter)) {
                Notification.ShowWarning("Planitario : le séquenceur n'est pas prêt (ouvre une fois l'onglet Séquenceur).");
                return false;
            }
            Logger.Debug($"Planitario : {command}");
            cmd.Execute(parameter);
            return true;
        }
    }
}
