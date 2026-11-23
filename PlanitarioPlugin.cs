using NINA.Astrometry;
using NINA.Core.Enum;
using NINA.Core.Utility;
using NINA.Equipment.Interfaces.Mediator;
using NINA.PlateSolving.Interfaces;
using NINA.Image.Interfaces;
using NINA.Sequencer.Interfaces.Mediator;
using NINA.Plugin;
using NINA.Plugin.Interfaces;
using NINA.Profile;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.Interfaces.ViewModel;
using Planitario.Core;
using Planitario.Server;
using Planitario.Views;
using System;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;

namespace Planitario {

    /// <summary>
    /// Point d'entrée du plugin. Gère le choix "Stellarium (logiciel)" / "Planétarium intégré" :
    /// en mode intégré, le plugin écoute sur 127.0.0.1:port et règle l'hôte et le port Stellarium
    /// du profil NINA sur lui-même ; il remet les anciennes valeurs quand on revient au vrai Stellarium.
    /// </summary>
    [Export(typeof(IPluginManifest))]
    public class PlanitarioPlugin : PluginBase, INotifyPropertyChanged {

        internal const string LoopbackHost = "127.0.0.1";
        internal const int DefaultServerPort = 8091;
        internal const int DefaultStellariumPort = 8090;
        internal const string DefaultStellariumHost = "localhost";

        private readonly IProfileService profileService;
        private readonly PluginOptionsAccessor options;
        private readonly StellariumEmulator emulator;

        /// <summary>Assistant de cadrage de NINA (pour lire sa cible et déclencher l'Import).</summary>
        internal IFramingAssistantVM Framing { get; }

        internal ITelescopeMediator Telescope { get; }
        internal IRotatorMediator Rotator { get; }
        internal ISequenceMediator Sequence { get; }

        internal IProfileService Profile => profileService;

        /// <summary>
        /// Retournement au méridien selon le profil actif (Options › Imagerie de NINA), en minutes :
        /// pause avant le méridien, délai minimal et maximal après le méridien.
        /// </summary>
        internal FlipSettings MeridianFlip {
            get {
                try {
                    var m = profileService.ActiveProfile.MeridianFlipSettings;
                    return new FlipSettings(m.PauseTimeBeforeMeridian, m.MinutesAfterMeridian, m.MaxMinutesAfterMeridian);
                } catch {
                    return FlipSettings.Default;
                }
            }
        }

        /// <summary>Mosaïque en cours dans Planitario : panneaux horizontaux, verticaux, recouvrement (fraction).</summary>
        internal (int horizontal, int vertical, double overlap) Mosaic { get; set; } = (1, 1, 0.2);

        /// <summary>Recopie la mosaïque dans l'assistant de cadrage de NINA (sur le fil de l'interface).</summary>
        internal void ApplyMosaicToNina() {
            try {
                var fa = Framing;
                if (fa == null) return;
                if (fa.SelectedOverlapUnit != "%") fa.SelectedOverlapUnit = "%";
                if (fa.HorizontalPanels != Mosaic.horizontal) fa.HorizontalPanels = Mosaic.horizontal;
                if (fa.VerticalPanels != Mosaic.vertical) fa.VerticalPanels = Mosaic.vertical;
                if (Math.Abs(fa.OverlapPercentage - Mosaic.overlap) > 1e-6) fa.OverlapPercentage = Mosaic.overlap;
            } catch (Exception ex) {
                Logger.Error($"Planitario : mosaïque non transmise au cadrage : {ex.Message}");
            }
        }

        /// <summary>Choix du menu Affichage, enregistrés dans le profil NINA.</summary>
        internal DisplaySettings Display { get; } = new DisplaySettings();

        internal void LoadDisplay() => Display.Load(options.GetValueBoolean, options.GetValueDouble);

        internal void SaveDisplay() => Display.Save(options.SetValueBoolean, options.SetValueDouble);

        /// <summary>Accès au plugin depuis le panneau et la fenêtre.</summary>
        internal static PlanitarioPlugin Current { get; private set; }

        /// <summary>Guidage de NINA (pour l'outil « Champ du guidage »).</summary>
        internal IGuiderMediator Guider { get; }

        /// <summary>Profil NINA actif.</summary>
        internal IProfileService Profiles => profileService;

        [ImportingConstructor]
        public PlanitarioPlugin(IProfileService profileService, IFramingAssistantVM framingAssistant,
                                ITelescopeMediator telescopeMediator, IRotatorMediator rotatorMediator,
                                ISequenceMediator sequenceMediator, IImagingMediator imagingMediator,
                                IPlateSolverFactory plateSolverFactory, IImageDataFactory imageDataFactory,
                                IGuiderMediator guiderMediator, IMessageBroker messageBroker) {
            Sequence = sequenceMediator;
            Guider = guiderMediator;
            // Dernière prise de vue d'un « Pointer et centrer », incrustée dans la carte
            Services.CameraShotService.Initialize(imagingMediator, plateSolverFactory, profileService, imageDataFactory);
            this.profileService = profileService;
            Framing = framingAssistant;
            Telescope = telescopeMediator;
            Rotator = rotatorMediator;
            options = new PluginOptionsAccessor(profileService, Guid.Parse(Identifier));
            // 1.9.0 : messages entre plugins (lien avec Pianeta : pointage des étoiles de collimation)
            Services.PluginMessages.Initialize(messageBroker, Guid.Parse(Identifier));
            emulator = new StellariumEmulator(PlanitarioState.Instance, GetSite) { BeforeImport = OnImportRequested };
            Current = this;

            profileService.BeforeProfileChanging += OnBeforeProfileChanging;
            profileService.ProfileChanged += OnProfileChanged;
        }

        public override Task Initialize() {
            LoadDisplay();
            ApplyMode();
            if (UseIntegratedPlanetarium && OpenOnStartup) {
                Application.Current?.Dispatcher.BeginInvoke(new Action(PlanitarioWindowManager.Show));
            }
            return Task.CompletedTask;
        }

        public override Task Teardown() {
            // On remet le profil dans son état d'origine : si le plugin est désinstallé,
            // NINA retrouve le vrai Stellarium. Le mode intégré est réappliqué au prochain démarrage.
            emulator.Stop();
            Services.CameraShotService.Shutdown();
            Services.PluginMessages.Teardown();
            RestoreStellariumSettings();
            profileService.BeforeProfileChanging -= OnBeforeProfileChanging;
            profileService.ProfileChanged -= OnProfileChanged;
            PlanitarioWindowManager.Close();
            return Task.CompletedTask;
        }

        #region Options (enregistrées dans le profil NINA)

        public bool UseIntegratedPlanetarium {
            get => options.GetValueBoolean(nameof(UseIntegratedPlanetarium), true);
            set {
                if (value == UseIntegratedPlanetarium) return;
                options.SetValueBoolean(nameof(UseIntegratedPlanetarium), value);
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(UseRealStellarium));
                ApplyMode();
            }
        }

        /// <summary>Inverse de UseIntegratedPlanetarium, pour les boutons radio.</summary>
        public bool UseRealStellarium {
            get => !UseIntegratedPlanetarium;
            set => UseIntegratedPlanetarium = !value;
        }

        public int ServerPort {
            get => options.GetValueInt32(nameof(ServerPort), DefaultServerPort);
            set {
                if (value < 1024 || value > 65535 || value == DefaultStellariumPort || value == ServerPort) {
                    RaisePropertyChanged();
                    return;
                }
                // Si le profil pointe sur l'ancien port du plugin, on le met à jour
                bool wasOurs = IsProfilePointingToUs();
                options.SetValueInt32(nameof(ServerPort), value);
                RaisePropertyChanged();
                if (UseIntegratedPlanetarium) {
                    if (wasOurs) {
                        profileService.ActiveProfile.PlanetariumSettings.StellariumPort = value;
                    }
                    ApplyMode();
                }
            }
        }

        public bool OpenOnStartup {
            get => options.GetValueBoolean(nameof(OpenOnStartup), false);
            set {
                options.SetValueBoolean(nameof(OpenOnStartup), value);
                RaisePropertyChanged();
            }
        }

        private string SavedStellariumHost {
            get => options.GetValueString(nameof(SavedStellariumHost), DefaultStellariumHost);
            set => options.SetValueString(nameof(SavedStellariumHost), value);
        }

        private int SavedStellariumPort {
            get => options.GetValueInt32(nameof(SavedStellariumPort), DefaultStellariumPort);
            set => options.SetValueInt32(nameof(SavedStellariumPort), value);
        }

        private string SavedPreferredPlanetarium {
            get => options.GetValueString(nameof(SavedPreferredPlanetarium), string.Empty);
            set => options.SetValueString(nameof(SavedPreferredPlanetarium), value);
        }

        #endregion

        #region État affiché

        public bool IsServerRunning => emulator.IsRunning;

        public string StatusText {
            get {
                if (!UseIntegratedPlanetarium) {
                    return "Mode Stellarium (logiciel) : le bouton Import interroge le vrai Stellarium.";
                }
                if (emulator.IsRunning) {
                    return $"Planétarium intégré actif : le bouton Import interroge Planitario (127.0.0.1:{emulator.Port}).";
                }
                return $"Erreur : impossible d'écouter sur le port {ServerPort} ({emulator.LastError}). Choisis un autre port.";
            }
        }

        #endregion

        #region Bascule Stellarium / intégré

        private void ApplyMode() {
            try {
                if (UseIntegratedPlanetarium) {
                    PointProfileToPlugin();
                    emulator.Start(ServerPort);
                } else {
                    emulator.Stop();
                    RestoreStellariumSettings();
                    PlanitarioWindowManager.Close();
                }
            } catch (Exception ex) {
                Logger.Error($"Planitario : erreur lors du changement de mode : {ex.Message}");
            }
            RaisePropertyChanged(nameof(IsServerRunning));
            RaisePropertyChanged(nameof(StatusText));
        }

        private bool IsProfilePointingToUs() {
            var ps = profileService.ActiveProfile?.PlanetariumSettings;
            return ps != null && ps.StellariumHost == LoopbackHost && ps.StellariumPort == ServerPort;
        }

        private void PointProfileToPlugin() {
            var ps = profileService.ActiveProfile?.PlanetariumSettings;
            if (ps == null) return;

            if (!IsProfilePointingToUs()) {
                // On mémorise les réglages du vrai Stellarium avant de les remplacer
                SavedStellariumHost = string.IsNullOrWhiteSpace(ps.StellariumHost) ? DefaultStellariumHost : ps.StellariumHost;
                SavedStellariumPort = ps.StellariumPort > 0 ? ps.StellariumPort : DefaultStellariumPort;
                SavedPreferredPlanetarium = ps.PreferredPlanetarium.ToString();

                ps.StellariumHost = LoopbackHost;
                ps.StellariumPort = ServerPort;
                Logger.Info($"Planitario : profil redirigé vers 127.0.0.1:{ServerPort} " +
                            $"(Stellarium d'origine : {SavedStellariumHost}:{SavedStellariumPort})");
            }

            // Le bouton Import doit utiliser le client "Stellarium" de NINA
            if (ps.PreferredPlanetarium != PlanetariumEnum.STELLARIUM) {
                ps.PreferredPlanetarium = PlanetariumEnum.STELLARIUM;
            }
        }

        private void RestoreStellariumSettings() {
            var ps = profileService.ActiveProfile?.PlanetariumSettings;
            if (ps == null || !IsProfilePointingToUs()) return;

            ps.StellariumHost = SavedStellariumHost;
            ps.StellariumPort = SavedStellariumPort;
            if (Enum.TryParse(SavedPreferredPlanetarium, out PlanetariumEnum previous)) {
                ps.PreferredPlanetarium = previous;
            }
            Logger.Info($"Planitario : réglages Stellarium restaurés ({ps.StellariumHost}:{ps.StellariumPort})");
        }

        private void OnBeforeProfileChanging(object sender, EventArgs e) {
            // L'ancien profil retrouve ses réglages d'origine
            emulator.Stop();
            RestoreStellariumSettings();
        }

        private void OnProfileChanged(object sender, EventArgs e) {
            // Chaque profil garde son propre choix (les options du plugin sont stockées par profil)
            RaisePropertyChanged(nameof(UseIntegratedPlanetarium));
            RaisePropertyChanged(nameof(UseRealStellarium));
            RaisePropertyChanged(nameof(ServerPort));
            RaisePropertyChanged(nameof(OpenOnStartup));
            LoadDisplay();
            Display.RaiseChanged();
            ApplyMode();
        }

        /// <summary>
        /// Champ du capteur (degrés) d'après le profil NINA : dimensions de la caméra de l'assistant de cadrage,
        /// taille des pixels et focale du télescope. Null si une valeur manque.
        /// </summary>
        internal (double widthDeg, double heightDeg, string description)? CameraFrame {
            get {
                var p = profileService.ActiveProfile;
                if (p == null) return null;
                int w = p.FramingAssistantSettings.CameraWidth, h = p.FramingAssistantSettings.CameraHeight;
                double pixel = p.CameraSettings.PixelSize, focal = p.TelescopeSettings.FocalLength;
                if (w <= 0 || h <= 0 || pixel <= 0 || double.IsNaN(focal) || focal <= 0) return null;
                double wDeg = 2 * Math.Atan(w * pixel / 1000.0 / (2 * focal)) * 180 / Math.PI;
                double hDeg = 2 * Math.Atan(h * pixel / 1000.0 / (2 * focal)) * 180 / Math.PI;
                return (wDeg, hDeg, $"{w} × {h} px de {pixel:0.##} µm, focale {focal:0} mm");
            }
        }

        /// <summary>
        /// Lit la cible actuelle de l'assistant de cadrage de NINA (J2000, degrés) et la rotation telle que NINA l'affiche.
        /// À appeler sur le fil de l'interface.
        /// </summary>
        internal bool TryReadNinaFraming(out double raDeg, out double decDeg, out double rotationDeg, out string name) {
            raDeg = decDeg = rotationDeg = 0;
            name = null;
            try {
                var fa = Framing;
                var coords = fa?.Rectangle?.Coordinates ?? fa?.DSO?.Coordinates;
                if (coords == null || (Math.Abs(coords.RADegrees) < 1e-9 && Math.Abs(coords.Dec) < 1e-9)) return false;
                var j2000 = coords.Transform(Epoch.J2000);
                raDeg = j2000.RADegrees;
                decDeg = j2000.Dec;
                // Rotation affichée par NINA = 360 - TotalRotation du rectangle
                if (fa.Rectangle != null) rotationDeg = ((360 - fa.Rectangle.TotalRotation) % 360 + 360) % 360;
                name = fa.DSO?.Name;
                return true;
            } catch (Exception ex) {
                Logger.Error($"Planitario : lecture du cadrage NINA impossible : {ex.Message}");
                return false;
            }
        }

        /// <summary>Mosaïque actuelle de l'assistant de cadrage de NINA (recouvrement en % uniquement).</summary>
        internal (int horizontal, int vertical, double overlap)? ReadNinaMosaic() {
            try {
                var fa = Framing;
                if (fa == null) return null;
                double ov = fa.SelectedOverlapUnit == "%" ? fa.OverlapPercentage : Mosaic.overlap;
                return (Math.Max(1, fa.HorizontalPanels), Math.Max(1, fa.VerticalPanels), ov);
            } catch {
                return null;
            }
        }

        /// <summary>
        /// Import demandé alors que la fenêtre est fermée : on ouvre Planitario sur la cible actuelle du cadrage,
        /// et on répond à NINA avec ses propres valeurs pour ne rien changer de son côté.
        /// L'utilisateur cadre ensuite dans Planitario puis refait Import (ou « Envoyer au cadrage NINA »).
        /// </summary>
        private void OnImportRequested() {
            // La notification « Coordonnées acquises à partir de Stellarium » n'a pas de sens ici
            Services.NotificationSuppressor.SuppressPlanetariumSuccess();
            if (PlanitarioWindowManager.IsOpen) return;
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.Invoke(() => {
                if (PlanitarioWindowManager.IsOpen) return;
                var state = PlanitarioState.Instance;
                if (TryReadNinaFraming(out double ra, out double dec, out double rot, out string name)) {
                    state.SetViewCenter(ra, dec);
                    state.SetFrame(ra, dec, rot, true);
                    if (!string.IsNullOrWhiteSpace(name)) state.SetSelection(name, string.Empty, ra, dec); else state.ClearSelection();
                }
                Logger.Debug("Planitario : Import demandé fenêtre fermée, ouverture du planétarium");
                PlanitarioWindowManager.Show();
            });
        }

        /// <summary>Lieu d'observation du profil actif (degrés, longitude positive vers l'est).</summary>
        internal (double latitude, double longitude, double elevation) Site => GetSite();

        private (double latitude, double longitude, double elevation) GetSite() {
            var a = profileService.ActiveProfile.AstrometrySettings;
            return (a.Latitude, a.Longitude, a.Elevation);
        }

        #endregion

        public event PropertyChangedEventHandler PropertyChanged;

        /// <summary>Prévient le panneau, qui peut être créé avant ou après le plugin.</summary>
        internal static event EventHandler StatusChanged;

        private void RaisePropertyChanged([CallerMemberName] string name = null) {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
