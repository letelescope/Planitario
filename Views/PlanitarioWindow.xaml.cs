using Planitario.Core;
using Planitario.Services;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Planitario.Views {

    public partial class PlanitarioWindow : Window {

        private readonly DispatcherTimer refresh;
        private readonly DispatcherTimer mountTimer;
        private bool actionRunning;
        private int actionId;
        private bool updatingRotationBox;

        public PlanitarioWindow() {
            InitializeComponent();


            // Taille par défaut 1540 × 980, réduite si l'écran est plus petit (mini-PC, bureau à distance)
            var area = SystemParameters.WorkArea;
            Width = Math.Min(Width, area.Width * 0.95);
            Height = Math.Min(Height, area.Height * 0.95);

            Map.SiteProvider = () => PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            Map.FlipProvider = () => PlanitarioPlugin.Current?.MeridianFlip ?? FlipSettings.Default;
            if (PlanitarioPlugin.Current != null) {
                Map.Display = PlanitarioPlugin.Current.Display;
                Map.Display.Changed += OnDisplayChanged;
                PlanitarioPlugin.Current.Profile.HorizonChanged += OnHorizonChanged;
            }
            LoadHorizon();
            BuildDisplayMenu();
            Map.SelectionChanged += (s, e) => { UpdateSelectionPanel(); PushState(); };
            Map.ViewChanged += (s, e) => { UpdateViewStatus(); PushState(); Dispatcher.BeginInvoke(new Action(UpdateZoomBox)); };
            InitZoomBox();
            Map.FrameRotationChanged += (s, e) => { SetRotationBox(Map.FrameRotationDeg); PushState(); RaiseFrameSettingsChanged(); };
            Map.CursorInfoChanged += (s, text) => CursorStatus.Text = text;

            Map.ContextRequested += (s, p) => ShowContextMenu(p);

            PlanitarioState.Instance.Changed += OnStateChanged;
            PluginMessages.PianetaStarPointed += OnPianetaStarPointed;

            // Position du télescope : rafraîchie chaque seconde
            mountTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            mountTimer.Tick += (s, e) => UpdateMount();

            refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            refresh.Tick += (s, e) => { UpdateSelectionPanel(); UpdateTimeStatus(); UpdateFrameFromProfile(); };

            Loaded += (s, e) => {
                FrameVisibleBox.IsChecked = Map.Display.CameraFrame;
                var mz = PlanitarioPlugin.Current?.Mosaic ?? (1, 1, 0.2);
                SetMosaicBoxes(mz.Item1, mz.Item2, mz.Item3);
                // On reprend la rotation de la dernière ouverture de la fenêtre
                SetRotationBox(PlanitarioState.Instance.FrameRotationDeg);
                Map.FrameRotationDeg = PlanitarioState.Instance.FrameRotationDeg;
                UpdateFrameFromProfile();
                // Si l'assistant de cadrage de NINA a déjà une cible, on part de celle-ci
                FetchFromNina(quiet: true);
                SendButton.IsEnabled = PlanitarioPlugin.Current?.UseIntegratedPlanetarium == true;
                refresh.Start();
                mountTimer.Start();
                UpdateMount();
                UpdateViewStatus();
                UpdateTimeStatus();
                PushState();
            };
            Closed += (s, e) => {
                refresh.Stop();
                mountTimer.Stop();
                Map.Display.Changed -= OnDisplayChanged;
                if (PlanitarioPlugin.Current != null) PlanitarioPlugin.Current.Profile.HorizonChanged -= OnHorizonChanged;
                PlanitarioState.Instance.Changed -= OnStateChanged;
                PluginMessages.PianetaStarPointed -= OnPianetaStarPointed;
            };
        }

        /// <summary>
        /// Transmet au faux serveur Stellarium : le centre de la vue (= centre du cadre), la rotation,
        /// l'affichage du cadre et la sélection (pour le nom).
        /// </summary>
        private void PushState() {
            var state = PlanitarioState.Instance;
            var (vRa, vDec) = Map.ViewCenterJ2000();
            double raDeg = vRa / SkyMath.Deg, decDeg = vDec / SkyMath.Deg;
            state.SetViewCenter(raDeg, decDeg);

            var sel = Map.Selection;
            if (sel != null) {
                var sj = Map.SelectionJ2000();   // position actuelle (la Lune et les planètes se déplacent)
                double sRa = sj.Lon / SkyMath.Deg, sDec = sj.Lat / SkyMath.Deg;
                if (!state.HasSelection || state.SelectedName != sel.Name || Math.Abs(state.SelectedRaDeg - sRa) > 1e-6 || Math.Abs(state.SelectedDecDeg - sDec) > 1e-6) {
                    state.SetSelection(sel.Name, sel.TypeCode, sRa, sDec);
                }
            } else if (state.HasSelection) {
                state.ClearSelection();
            }
            state.SetFrame(raDeg, decDeg, Map.FrameRotationDeg, Map.ShowFrame);
        }

        private void UpdateFrameFromProfile() {
            var frame = PlanitarioPlugin.Current?.CameraFrame;
            if (frame.HasValue) {
                var (w, h, desc) = frame.Value;
                if (Math.Abs(Map.FrameWidthDeg - w) > 1e-6 || Math.Abs(Map.FrameHeightDeg - h) > 1e-6) {
                    Map.FrameWidthDeg = w;
                    Map.FrameHeightDeg = h;
                    Map.InvalidateVisual();
                }
                FrameInfo.Text = $"{FormatAngle(w)} × {FormatAngle(h)}\n{desc}\n(réglages de l'assistant de cadrage de NINA)";
            } else {
                FrameInfo.Text = "Renseigne la caméra (largeur, hauteur, taille des pixels) et la focale dans l'assistant de cadrage de NINA.";
            }
        }

        private static string FormatAngle(double deg) => deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}'";

        private void UpdateSelectionPanel() {
            var sel = Map.Selection;
            CenterButton.IsEnabled = ClearButton.IsEnabled = sel != null;
            if (sel == null) {
                SelName.Text = "Aucune";
                SelDetails.Text = "Clique sur une étoile ou un objet pour le sélectionner. Double-clic : sélectionner et centrer.";
                return;
            }

            var sb = new StringBuilder();
            if (sel.Kind == SkySelectionKind.Star) {
                var cat = StarCatalog.Instance;
                int i = sel.StarIndex;
                SelName.Text = sel.Name;
                if (!string.IsNullOrEmpty(cat.ProperName[i]) && !string.IsNullOrEmpty(cat.Designation[i])) sb.Append(cat.Designation[i]).Append(" · ");
                sb.AppendLine($"HIP {cat.Hip[i]}");
                sb.AppendLine("Étoile");
                sb.AppendLine($"Magnitude {cat.Mag[i]:0.00}   B-V {cat.ColorIndex[i]:0.00}");
            } else if (sel.Kind == SkySelectionKind.SolarSystem) {
                var b = Map.Body(sel.BodyKey);
                SelName.Text = sel.Name;
                if (b != null) {
                    sb.AppendLine(b.TypeLabel);
                    if (b.IsMoon) {
                        sb.AppendLine($"{SolarSystem.MoonPhaseName(b.Illuminated, Map.MoonWaxing())}, éclairée à {b.Illuminated * 100:0} %");
                        sb.AppendLine($"Distance {b.Distance * 6378.14:N0} km");
                    } else if (!b.IsSun) {
                        sb.AppendLine($"Magnitude {b.Magnitude:0.0}");
                        if (b.Key == "mercury" || b.Key == "venus" || b.Key == "mars") sb.AppendLine($"Éclairée à {b.Illuminated * 100:0} %");
                        sb.AppendLine($"Distance {b.Distance:0.00} ua");
                    }
                    sb.AppendLine($"Diamètre apparent {FormatArcsec(b.DiameterArcsec)}");
                    if (b.IsSun) sb.AppendLine("Ne jamais pointer le Soleil sans filtre adapté !");
                }
            } else if (sel.Kind == SkySelectionKind.Point) {
                SelName.Text = sel.Name;
                var shot = CameraShotService.Current;
                if (shot != null && shot.FileName == sel.Name) {
                    sb.AppendLine("Image résolue par astrométrie");
                    sb.AppendLine($"Champ {FormatAngle(shot.WidthDeg)} × {FormatAngle(shot.HeightDeg)}, orientation {shot.PositionAngleDeg:0.0}°" + (shot.Flipped ? " (retournée)" : ""));
                } else {
                    sb.AppendLine($"Centre de cadre (rotation {Map.FrameRotationDeg:0.#}°)");
                }
            } else {
                var d = sel.Dso;
                SelName.Text = string.IsNullOrEmpty(d.CommonName) ? d.Label : $"{d.Label} – {d.CommonName}";
                var others = d.Aliases.Where(a => a != d.Label && a != d.CommonName).Take(5).ToArray();
                if (others.Length > 0) sb.AppendLine(string.Join(" · ", others));
                sb.AppendLine(DsoCatalog.TypeLabel(d.Type));
                if (!double.IsNaN(d.Magnitude)) sb.AppendLine($"Magnitude {d.Magnitude:0.0}");
                if (!double.IsNaN(d.SizeMaxArcsec)) {
                    string size = double.IsNaN(d.SizeMinArcsec) || Math.Abs(d.SizeMinArcsec - d.SizeMaxArcsec) < 1
                        ? FormatArcsec(d.SizeMaxArcsec)
                        : $"{FormatArcsec(d.SizeMaxArcsec)} × {FormatArcsec(d.SizeMinArcsec)}";
                    sb.AppendLine($"Taille {size}");
                }
            }

            var pos = Map.SelectionJ2000();
            var (az, alt) = Map.HorizontalOf(pos);
            AppendNightInfo(sb, sel);
            // Distance à la Lune : utile pour choisir sa cible (sauf pour la Lune elle-même)
            if (sel.BodyKey != "moon") {
                var md = Map.MoonDistance(pos);
                var moon = Map.Body("moon");
                if (md.HasValue && moon != null) {
                    var (mAz, mAlt) = Map.HorizontalOf(moon.J2000);
                    string where = mAlt > 0 ? "levée" : "couchée";
                    sb.AppendLine($"Lune à {md.Value.separationDeg:0}° ({where}, éclairée à {md.Value.illuminated * 100:0} %)");
                }
            }
            sb.AppendLine();
            sb.AppendLine($"AD (J2000)   {SkyMath.FormatRa(pos.Lon)}");
            sb.AppendLine($"Déc (J2000)  {SkyMath.FormatDms(pos.Lat)}");
            sb.AppendLine();
            sb.AppendLine($"Azimut       {SkyMath.FormatDms(az, false)}");
            sb.Append($"Altitude     {SkyMath.FormatDms(alt)}");
            SelDetails.Text = sb.ToString();
        }

        /// <summary>Lever, passage au méridien et coucher (24 h à venir), et nuit astronomique.</summary>
        private void AppendNightInfo(StringBuilder sb, SkySelection sel) {
            try {
                (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
                var hrz = Map.ActiveHorizon;
                // Avec la réfraction, un objet apparaît environ 0,57° plus tôt à l'horizon
                double refr = Map.Display.Refraction ? 0.57 * SkyMath.Deg : 0;
                Func<double, double> horizonAlt = a => (hrz != null ? Math.Max(0, hrz.AltitudeAt(a)) : 0) - refr;
                ObjectEvents ev;
                if (sel.BodyKey != null) {
                    string key = sel.BodyKey;
                    // Lune et planètes : position recalculée à chaque instant (la Lune avance de 13° par jour)
                    ev = NightPlanner.Events((t, m) => SolarSystem.HorizonDirection(SolarSystem.ComputeOne(key, t), m),
                                             Map.CurrentTimeUtc, site.latitude, site.longitude, horizonAlt);
                } else {
                    ev = NightPlanner.Events(sel.J2000, Map.CurrentTimeUtc, site.latitude, site.longitude, horizonAlt);
                }
                string T(DateTime? t) => t.HasValue ? t.Value.ToLocalTime().ToString("HH'h'mm") : "–";
                sb.AppendLine();
                if (ev.NeverUp) sb.AppendLine("Ne se lève pas dans les 24 h");
                else if (ev.AlwaysUp) sb.AppendLine("Toujours au-dessus de l'horizon");
                else sb.AppendLine($"Lever {T(ev.RiseUtc)}   Coucher {T(ev.SetUtc)}");
                sb.AppendLine($"Méridien {T(ev.TransitUtc)} (hauteur {ev.TransitAltDeg:0}°)");
                if (ev.TransitAltDeg > 0) {
                    var flip = PlanitarioPlugin.Current?.MeridianFlip ?? FlipSettings.Default;
                    sb.AppendLine($"Retournement {T(flip.StartUtc(ev.TransitUtc))} – {T(flip.EndUtc(ev.TransitUtc))}");
                }
                var n = Map.CurrentNight;
                sb.AppendLine(n.AstroStartUtc.HasValue
                    ? $"Nuit astronomique {T(n.AstroStartUtc)} – {T(n.AstroEndUtc)}"
                    : $"Pas de nuit astronomique (Soleil {T(n.SunsetUtc)} – {T(n.SunriseUtc)})");
            } catch (Exception ex) {
                sb.AppendLine($"(heures indisponibles : {ex.Message})");
            }
        }

        private static string FormatArcsec(double arcsec) =>
            arcsec >= 120 ? $"{arcsec / 60:0.#}'" : $"{arcsec:0}\"";

        private void UpdateViewStatus() {
            ViewStatus.Text = $"Champ {Map.FovDegrees:0.0}°   Mag. limite {Map.MagnitudeLimit:0.0}" + (Map.IsTracking ? "   Suivi actif" : "");
        }

        private void UpdateTimeStatus() {
            (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            TimeStatus.Text = $"Lat {site.latitude:0.00}°  Lon {site.longitude:0.00}°";
            var moon = Map.Body("moon");
            if (moon != null) {
                var (_, mAlt) = Map.HorizontalOf(moon.J2000);
                MoonStatus.Text = $"Lune {moon.Illuminated * 100:0} % ({(mAlt > 0 ? "levée" : "couchée")})";
                MoonStatus.ToolTip = SolarSystem.MoonPhaseName(moon.Illuminated, Map.MoonWaxing());
            }
            if (!TimeBox.IsKeyboardFocusWithin) {
                TimeBox.Text = Map.CurrentTimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
            }
            bool sim = Map.IsSimulatedTime;
            SimulatedLabel.Visibility = sim ? Visibility.Visible : Visibility.Collapsed;
            TimeBox.Foreground = sim ? System.Windows.Media.Brushes.Orange : (TryFindResource("PrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White);
        }

        private void SetRotationBox(double value) {
            updatingRotationBox = true;
            RotationBox.Text = value.ToString("0.#", CultureInfo.InvariantCulture);
            RotationSlider.Value = Math.Max(0, Math.Min(359, value));
            updatingRotationBox = false;
        }

        /// <summary>Curseur de rotation : même effet que la saisie ou Ctrl + molette.</summary>
        private void RotationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (updatingRotationBox || !IsLoaded) return;
            Map.FrameRotationDeg = e.NewValue;
            updatingRotationBox = true;
            RotationBox.Text = e.NewValue.ToString("0.#", CultureInfo.InvariantCulture);
            updatingRotationBox = false;
            PushState();
            RaiseFrameSettingsChanged();
        }

        /// <summary>Boutons « — » et « + » des compteurs de mosaïque (Tag = "NomDuChamp:pas").</summary>
        private void Stepper_Click(object sender, RoutedEventArgs e) {
            if (!(sender is FrameworkElement fe) || !(fe.Tag is string tag)) return;
            var parts = tag.Split(':');
            if (parts.Length != 2 || !(FindName(parts[0]) is TextBox box) || !int.TryParse(parts[1], out int step)) return;
            double.TryParse(box.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v);
            bool overlap = box == MosaicOverlapBox;
            double next = Math.Round(v) + step;
            next = overlap ? Math.Max(0, Math.Min(90, next)) : Math.Max(1, Math.Min(20, next));
            box.Text = next.ToString(CultureInfo.InvariantCulture);   // déclenche Mosaic_TextChanged
        }

        private void Rotation_TextChanged(object sender, TextChangedEventArgs e) {
            if (updatingRotationBox || !IsLoaded) return;
            var t = RotationBox.Text.Replace(',', '.');
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double r)) {
                Map.FrameRotationDeg = r;
                updatingRotationBox = true;
                RotationSlider.Value = Math.Max(0, Math.Min(359, ((r % 360) + 360) % 360));
                updatingRotationBox = false;
                PushState();
                RaiseFrameSettingsChanged();
            }
        }

        private void FrameSettings_Changed(object sender, RoutedEventArgs e) {
            if (!IsLoaded) return;
            if (Map.Display.CameraFrame != (FrameVisibleBox.IsChecked == true)) {
                Map.Display.CameraFrame = FrameVisibleBox.IsChecked == true;
                SaveDisplay();
            }
            Map.InvalidateVisual();
            PushState();
        }

        private void Center_Click(object sender, RoutedEventArgs e) => Map.CenterOnSelection();

        #region Monture et menu du clic droit

        private (double ra, double dec)? lastMount;

        private void UpdateMount() {
            var pos = NinaActions.TelescopePosition();
            if (pos == null) {
                if (Map.TelescopeJ2000.HasValue) Map.TelescopeJ2000 = null;
                MountStatus.Text = "Non connectée.";
                lastMount = null;
                return;
            }
            var (ra, dec) = pos.Value;
            // On ne redessine que si la monture a bougé (plus de 1")
            if (lastMount == null || Math.Abs(lastMount.Value.ra - ra) > 1.0 / 3600 || Math.Abs(lastMount.Value.dec - dec) > 1.0 / 3600) {
                Map.TelescopeJ2000 = Vec3.FromSpherical(ra * SkyMath.Deg, dec * SkyMath.Deg);
                lastMount = (ra, dec);
            }
            MountStatus.Text = $"Connectée\nAD {SkyMath.FormatRa(ra * SkyMath.Deg)}   Déc {SkyMath.FormatDms(dec * SkyMath.Deg)} (J2000)";
        }

        /// <summary>Cible d'une action du menu : coordonnées J2000 en degrés, rotation, nom, description.</summary>
        private sealed class ActionTarget {
            public double RaDeg, DecDeg, Rotation;
            public string Name, Description;
            public bool IsFrame;
        }

        private ActionTarget TargetAt(Point p) {
            double rot = Map.FrameRotationDeg;
            if (Map.IsInsideFrame(p)) {
                var (ra, dec) = Map.ViewCenterJ2000();
                string name = Map.Selection?.Name ?? string.Empty;
                return new ActionTarget {
                    RaDeg = ra / SkyMath.Deg, DecDeg = dec / SkyMath.Deg, Rotation = rot, Name = name, IsFrame = true,
                    Description = $"Cadre{(name.Length > 0 ? " – " + name : "")} ({rot:0.#}°)"
                };
            }
            var hit = Map.HitTest(p);
            if (hit != null) {
                return new ActionTarget {
                    RaDeg = hit.RaRad / SkyMath.Deg, DecDeg = hit.DecRad / SkyMath.Deg, Rotation = rot, Name = hit.Name,
                    Description = hit.Name
                };
            }
            var (pra, pdec) = Map.PointToJ2000(p);
            return new ActionTarget {
                RaDeg = pra / SkyMath.Deg, DecDeg = pdec / SkyMath.Deg, Rotation = rot, Name = string.Empty,
                Description = $"AD {SkyMath.FormatRa(pra)}  Déc {SkyMath.FormatDms(pdec)}"
            };
        }

        private void ShowContextMenu(Point p) {
            var target = TargetAt(p);
            bool mount = NinaActions.TelescopeConnected;
            bool rotator = NinaActions.RotatorConnected;

            var menu = new ContextMenu { PlacementTarget = Map };
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = target.Description }, IsEnabled = false, FontWeight = FontWeights.Bold });
            menu.Items.Add(new Separator());
            if (actionRunning) {
                // Une action est en cours (par exemple NINA qui attend avant de refaire une astrométrie) :
                // on peut l'annuler, ou en lancer une autre, qui remplace la précédente
                menu.Items.Add(MakeItem("Annuler l'action en cours", true, CancelAction));
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(MakeItem("Pointer", mount, () => RunAction("Pointage", NinaActions.SlewTo(target.RaDeg, target.DecDeg, target.Rotation, target.Name, SlewMode.Slew), () => RecenterOn(target))));
            menu.Items.Add(MakeItem("Pointer et centrer", mount, () => RunCenterAction("Pointage et centrage", target, SlewMode.Center)));
            if (rotator) {
                menu.Items.Add(MakeItem($"Pointer, centrer et tourner à {target.Rotation:0.#}°", mount, () => RunCenterAction("Pointage, centrage et rotation", target, SlewMode.CenterAndRotate)));
            }
            menu.Items.Add(new Separator());
            // Ajouter à la séquence : mêmes choix que le bouton de l'assistant de cadrage de NINA
            menu.Items.Add(BuildSequenceMenu(target));
            menu.Items.Add(new Separator());
            var hit = target.IsFrame ? null : Map.HitTest(p);
            if (hit != null) {
                menu.Items.Add(MakeItem("Sélectionner et centrer la vue", true, () => Map.SelectAndCenter(hit)));
                menu.Items.Add(MakeItem("Sélectionner et afficher sa trajectoire de la nuit", true, () => {
                    Map.SetSelection(hit);
                    if (!Map.Display.Trajectory) { Map.Display.Trajectory = true; SaveDisplay(); BuildDisplayMenu(); }
                    Map.InvalidateVisual();
                }));
                // La courbe suit la sélection : on sélectionne l'objet puis on ouvre (ou ramène) la fenêtre
                menu.Items.Add(MakeItem("Sélectionner et ouvrir le cadrage", true, () => {
                    Map.SelectAndCenter(hit);   // l'aperçu montre le cadre : on le place sur l'objet
                    OpenAltitudeChart();
                }));
            } else {
                if (!target.IsFrame) {
                    menu.Items.Add(MakeItem("Centrer la vue ici", true, () => Map.CenterOnJ2000(target.RaDeg * SkyMath.Deg, target.DecDeg * SkyMath.Deg)));
                }
                if (Map.Selection != null) {
                    menu.Items.Add(MakeItem($"Cadrage de {Map.Selection.Name}", true, OpenAltitudeChart));
                }
            }
            if (!mount) {
                menu.Items.Add(new MenuItem { Header = "Monture non connectée", IsEnabled = false });
            }
            menu.IsOpen = true;
        }

        private MenuItem BuildSequenceMenu(ActionTarget target) {
            double ra = target.RaDeg, dec = target.DecDeg, rot = target.Rotation;
            string name = target.Name;
            string label = NinaActions.Label("LblAddTargetToSequence", "Ajouter la cible à la séquence");
            var root = new MenuItem { Header = label };

            var templates = NinaActions.SequenceTemplates();
            if (templates.Count == 0) {
                root.Items.Add(new MenuItem { Header = "Ouvre d'abord l'onglet Séquenceur de NINA", IsEnabled = false });
                return root;
            }

            // Séquenceur simple
            root.Items.Add(MakeItem(NinaActions.Label("Lbl_OldSequencer_Title", "Séquenceur simple"), true,
                () => ConfirmRainThen(() => RunAction("Ajout au séquenceur simple", NinaActions.AddToSimpleSequence(ra, dec, rot, name)))));

            // Séquenceur avancé : un choix par modèle
            var advanced = new MenuItem { Header = NinaActions.Label("Lbl_Sequencer_Title", "Séquenceur") };
            foreach (var t in templates) {
                var template = t;
                advanced.Items.Add(MakeItem(TemplateName(template), true,
                    () => ConfirmRainThen(() => RunAction("Ajout au séquenceur", NinaActions.AddToAdvancedSequence(ra, dec, rot, name, template)))));
            }
            root.Items.Add(advanced);

            // Liste de cibles
            var targetList = new MenuItem { Header = NinaActions.Label("LblAddTargetToTargetList", "Ajouter la cible à la liste de cibles") };
            foreach (var t in templates) {
                var template = t;
                targetList.Items.Add(MakeItem(TemplateName(template), true,
                    () => ConfirmRainThen(() => RunAction("Ajout à la liste de cibles", NinaActions.AddToTargetList(ra, dec, rot, name, template)))));
            }
            root.Items.Add(targetList);

            // Mise à jour d'une cible existante
            var existing = NinaActions.ExistingTargets();
            if (existing.Count > 0) {
                var update = new MenuItem { Header = NinaActions.Label("LblUpdateExistingTargetInSequencer", "Mettre à jour la cible existante dans le séquenceur") };
                foreach (var c in existing) {
                    var container = c;
                    update.Items.Add(MakeItem(TemplateName(container), true,
                        () => ConfirmRainThen(() => RunAction("Mise à jour de la cible", NinaActions.UpdateExistingTarget(ra, dec, rot, name, container)))));
                }
                root.Items.Add(update);
            }
            return root;
        }

        /// <summary>
        /// Avant d'ajouter une cible à la séquence : si de la pluie est prévue pendant la nuit à venir,
        /// on demande confirmation. Sans prévision disponible, l'action est faite directement.
        /// </summary>
        private async void ConfirmRainThen(Action action) {
            try {
                var site = PlanitarioPlugin.Current?.Site;
                if (site.HasValue) {
                    var now = DateTime.UtcNow;
                    var night = NightPlanner.NightAround(now, site.Value.latitude, site.Value.longitude);
                    var from = now > night.SunsetUtc ? now : night.SunsetUtc;
                    SetActionStatus("Vérification de la météo de la nuit…");
                    var rain = await WeatherService.RainBetweenAsync(site.Value.latitude, site.Value.longitude, from, night.SunriseUtc);
                    SetActionStatus(string.Empty);
                    if (rain.HasValue && rain.Value.rain &&
                        !ConfirmDialog.Ask(this, "Des averses sont prévues cette nuit, voulez-vous continuer ?", rain.Value.details)) {
                        SetActionStatus("Ajout à la séquence annulé (averses prévues).");
                        return;
                    }
                }
            } catch (Exception ex) {
                NINA.Core.Utility.Logger.Debug($"Planitario : vérification de la pluie impossible ({ex.Message})");
            }
            action();
        }

        private static string TemplateName(NINA.Sequencer.Container.IDeepSkyObjectContainer c) =>
            string.IsNullOrWhiteSpace(c?.Name) ? "Cible" : c.Name;

        /// <summary>Après un pointage réussi : le cadre revient sur la cible et la vue la suit.</summary>
        /// <summary>
        /// Pointage avec centrage par astrométrie, puis incrustation de la dernière image de la caméra dans la carte
        /// (avec l'orientation réelle du capteur et l'écart avec la rotation choisie).
        /// </summary>
        private void RunCenterAction(string label, ActionTarget target, SlewMode mode) {
            CameraShotService.Arm();
            async Task<bool> Run() {
                try {
                    bool ok = await NinaActions.SlewTo(target.RaDeg, target.DecDeg, target.Rotation, target.Name, mode);
                    if (!ok) CameraShotService.Disarm();
                    return ok;
                } catch {
                    CameraShotService.Disarm();
                    throw;
                }
            }
            RunAction(label, Run(), async () => {
                RecenterOn(target);
                var err = await CameraShotService.ProcessLastAsync(Vec3.FromSpherical(target.RaDeg * SkyMath.Deg, target.DecDeg * SkyMath.Deg), target.Rotation);
                SetActionStatus(err == null ? $"{label} : terminé. {ShotSummary()}" : $"{label} : terminé ; prise de vue non incrustée ({err}).");
            });
        }

        /// <summary>
        /// Bouton « Fichier… » : astrométrie d'une image puis cadre placé au centre de l'image, à son orientation.
        /// L'image est incrustée dans la carte comme une prise de vue.
        /// </summary>
        private async void File_Click(object sender, RoutedEventArgs e) {
            var dlg = new Microsoft.Win32.OpenFileDialog {
                Title = "Ouvrir une image ou un cadre sauvegardé",
                Filter = "Images et cadres (*.fits;*.fit;*.fts;*.xisf;*.tif;*.tiff;*.cdp)|*.fits;*.fit;*.fts;*.xisf;*.tif;*.tiff;*.cdp" +
                         "|Cadres Planitario (*.cdp)|*.cdp|Images FITS (*.fits;*.fit;*.fts)|*.fits;*.fit;*.fts|Images XISF (*.xisf)|*.xisf" +
                         "|Images TIFF (*.tif;*.tiff)|*.tif;*.tiff|Tous les fichiers (*.*)|*.*"
            };
            try {
                var dir = PlanitarioPlugin.Current?.Profile?.ActiveProfile?.ImageFileSettings?.FilePath;
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir)) dlg.InitialDirectory = dir;
            } catch { }
            if (dlg.ShowDialog(this) != true) return;
            if (string.Equals(System.IO.Path.GetExtension(dlg.FileName), ".cdp", StringComparison.OrdinalIgnoreCase)) {
                LoadFrameFile(dlg.FileName);
                return;
            }

            string name = System.IO.Path.GetFileName(dlg.FileName);
            FileButton.IsEnabled = false;
            SearchResult.Text = $"{name} : astrométrie en cours… (jusqu'à quelques minutes sans coordonnées dans l'en-tête)";
            try {
                string err = await CameraShotService.LoadFileAsync(dlg.FileName);
                var shot = CameraShotService.Current;
                if (err != null || shot == null || shot.FileName != name) {
                    SearchResult.Text = $"{name} : {err ?? "échec"}.";
                    return;
                }
                // L'image devient la sélection (courbe de hauteur, aperçu, Import) ; cadre placé et orienté comme elle
                SetFrameRotation(shot.PositionAngleDeg);
                Map.SelectAndCenter(SkySelection.FromPoint(name, shot.CenterJ2000));
                PushState();
                if (Map.FovDegrees > 30) Map.ZoomToFrame();
                SearchResult.Text = $"{name} : centre AD {SkyMath.FormatRa(shot.CenterJ2000.Lon)} Déc {SkyMath.FormatDms(shot.CenterJ2000.Lat)}, " +
                                    $"orientation {shot.PositionAngleDeg:0.0}°, champ {FormatAngle(shot.WidthDeg)} × {FormatAngle(shot.HeightDeg)}" +
                                    (shot.Flipped ? ", image retournée" : "") + ". Le cadre est placé dessus.";
            } finally {
                FileButton.IsEnabled = true;
            }
        }

        #region Cadres sauvegardés (.cdp)

        private string lastFrameFolder;

        /// <summary>
        /// Bouton « Sauvegarde… » : enregistre le cadre actuel (centre J2000, rotation, mosaïque) dans un fichier .cdp
        /// (texte JSON lisible).
        /// </summary>
        private void SaveFrame_Click(object sender, RoutedEventArgs e) {
            var (ra, dec) = Map.ViewCenterJ2000();
            string target = Map.Selection?.Name ?? "Cadre";
            var dlg = new Microsoft.Win32.SaveFileDialog {
                Title = "Sauvegarder le cadre",
                Filter = "Cadres Planitario (*.cdp)|*.cdp",
                DefaultExt = ".cdp",
                AddExtension = true,
                FileName = SafeFileName(target)
            };
            if (lastFrameFolder != null && System.IO.Directory.Exists(lastFrameFolder)) dlg.InitialDirectory = lastFrameFolder;
            if (dlg.ShowDialog(this) != true) return;

            var frame = new FrameFile {
                Name = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName),
                Target = Map.Selection?.Name,
                RaDeg = Math.Round(ra / SkyMath.Deg, 7),
                DecDeg = Math.Round(dec / SkyMath.Deg, 7),
                Rotation = Math.Round(Map.FrameRotationDeg, 2),
                PanelsHorizontal = Map.MosaicHorizontal,
                PanelsVertical = Map.MosaicVertical,
                OverlapPercent = Math.Round(Map.MosaicOverlap * 100, 1),
                Saved = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            };
            try {
                var json = System.Text.Json.JsonSerializer.Serialize(frame, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(dlg.FileName, json);
                lastFrameFolder = System.IO.Path.GetDirectoryName(dlg.FileName);
                SearchResult.Text = $"Cadre sauvegardé : {System.IO.Path.GetFileName(dlg.FileName)} (AD {SkyMath.FormatRa(ra)} Déc {SkyMath.FormatDms(dec)}, rotation {frame.Rotation:0.#}°).";
            } catch (Exception ex) {
                SearchResult.Text = $"Sauvegarde impossible : {ex.Message}";
            }
        }

        /// <summary>Ouvre un cadre .cdp : cadre repositionné et tourné, mosaïque reprise, centre du cadre sélectionné.</summary>
        private void LoadFrameFile(string path) {
            string file = System.IO.Path.GetFileName(path);
            try {
                var frame = System.Text.Json.JsonSerializer.Deserialize<FrameFile>(System.IO.File.ReadAllText(path));
                if (frame == null || double.IsNaN(frame.RaDeg) || frame.DecDeg < -90 || frame.DecDeg > 90) throw new FormatException("contenu invalide");
                lastFrameFolder = System.IO.Path.GetDirectoryName(path);
                var center = Vec3.FromSpherical(frame.RaDeg * SkyMath.Deg, frame.DecDeg * SkyMath.Deg);
                if (frame.PanelsHorizontal >= 1 && frame.PanelsVertical >= 1) SetMosaic(frame.PanelsHorizontal, frame.PanelsVertical, frame.OverlapPercent);
                SetFrameRotation(frame.Rotation);
                string name = string.IsNullOrWhiteSpace(frame.Name) ? System.IO.Path.GetFileNameWithoutExtension(path) : frame.Name;
                Map.SelectAndCenter(SkySelection.FromPoint(name, center));
                if (Map.FovDegrees > 30) Map.ZoomToFrame();
                PushState();
                SearchResult.Text = $"Cadre {file} : AD {SkyMath.FormatRa(center.Lon)} Déc {SkyMath.FormatDms(center.Lat)}, rotation {frame.Rotation:0.#}°" +
                                    (frame.PanelsHorizontal * frame.PanelsVertical > 1 ? $", mosaïque {frame.PanelsHorizontal}×{frame.PanelsVertical}" : "") +
                                    (string.IsNullOrEmpty(frame.Target) ? "." : $" (cible d'origine : {frame.Target}).");
            } catch (Exception ex) {
                SearchResult.Text = $"{file} : fichier de cadre illisible ({ex.Message}).";
            }
        }

        private static string SafeFileName(string s) {
            foreach (char ch in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return s.Trim();
        }

        /// <summary>Contenu d'un fichier .cdp (JSON).</summary>
        internal sealed class FrameFile {
            public string Format { get; set; } = "Planitario cadre 1";
            public string Name { get; set; }
            public string Target { get; set; }
            public double RaDeg { get; set; }
            public double DecDeg { get; set; }
            public double Rotation { get; set; }
            public int PanelsHorizontal { get; set; } = 1;
            public int PanelsVertical { get; set; } = 1;
            public double OverlapPercent { get; set; } = 20;
            public string Saved { get; set; }
        }

        #endregion

        /// <summary>« Caméra 37,2° (rotation choisie 35,0°, écart +2,2°) »</summary>
        internal static string ShotSummary() {
            var shot = CameraShotService.Current;
            if (shot == null) return string.Empty;
            return $"Caméra {shot.PositionAngleDeg:0.0}° (rotation choisie {shot.TargetRotationDeg:0.0}°, écart {shot.DifferenceDeg:+0.0;-0.0;0.0}°)" +
                   (shot.Flipped ? ", image retournée" : "");
        }

        private void RecenterOn(ActionTarget target) {
            Map.FrameRotationDeg = target.Rotation;
            SetRotationBox(target.Rotation);
            Map.CenterOnJ2000(target.RaDeg * SkyMath.Deg, target.DecDeg * SkyMath.Deg);
            PushState();
        }

        private MenuItem MakeItem(string header, bool enabled, Action action) {
            // En-tête en TextBlock : un « _ » (noms de fichiers) n'est pas pris pour une touche d'accès
            var item = new MenuItem { Header = new TextBlock { Text = header }, IsEnabled = enabled };
            item.Click += (s, e) => action();
            return item;
        }

        private async void RunAction(string label, Task<bool> task, Action onSuccess = null) {
            int id = ++actionId;          // une nouvelle action remplace la précédente
            actionRunning = true;
            SetActionStatus($"{label} en cours… (clic droit : Annuler)");
            try {
                bool ok = await task;
                if (id != actionId) return; // une autre action a pris le relais entre-temps
                if (ok) onSuccess?.Invoke();
                SetActionStatus(ok ? $"{label} : terminé ({DateTime.Now:HH:mm:ss})." : $"{label} : échec ou annulé, voir les notifications de NINA.");
            } catch (Exception ex) {
                if (id == actionId) SetActionStatus($"{label} : erreur ({ex.Message}).");
            } finally {
                if (id == actionId) actionRunning = false;
            }
        }

        private void CancelAction() {
            NinaActions.CancelSlew();
            SetActionStatus("Annulation demandée…");
        }

        #endregion

        #region Date et heure

        private void SetSimulatedTime(DateTime? utc) {
            Map.SimulatedUtc = utc;
            UpdateTimeStatus();
            UpdateSelectionPanel();
            UpdateViewStatus();
        }

        private void TimeStep_Click(object sender, RoutedEventArgs e) {
            if (sender is FrameworkElement fe && int.TryParse(fe.Tag?.ToString(), out int minutes)) {
                SetSimulatedTime(Map.CurrentTimeUtc.AddMinutes(minutes));
            }
        }

        /// <summary>Milieu de la nuit astronomique à venir (ou de la nuit tout court s'il n'y en a pas).</summary>
        private void Tonight_Click(object sender, RoutedEventArgs e) {
            (double latitude, double longitude, double elevation) site = PlanitarioPlugin.Current?.Site ?? (45.0, 0.0, 0.0);
            var n = NightPlanner.NightAround(DateTime.UtcNow, site.latitude, site.longitude);
            DateTime a = n.AstroStartUtc ?? n.SunsetUtc, b = n.AstroEndUtc ?? n.SunriseUtc;
            SetSimulatedTime(a + TimeSpan.FromTicks((b - a).Ticks / 2));
        }

        private void Now_Click(object sender, RoutedEventArgs e) => SetSimulatedTime(null);

        private DateTime calendarMonth;

        private void CalendarButton_Click(object sender, RoutedEventArgs e) {
            var shown = Map.CurrentTimeUtc.ToLocalTime().Date;
            calendarMonth = new DateTime(shown.Year, shown.Month, 1);
            BuildCalendar();
            CalendarPopup.IsOpen = true;
        }

        /// <summary>
        /// Calendrier maison aux couleurs du thème NINA (le calendrier WPF standard devient illisible avec le thème sombre).
        /// </summary>
        private void BuildCalendar() {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            var shown = Map.CurrentTimeUtc.ToLocalTime().Date;
            var today = DateTime.Today;
            var fg = TryFindResource("PrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;

            var root = new StackPanel();

            // En-tête : mois précédent, nom du mois, mois suivant
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
            var prev = new Button { Content = "‹", Width = 28, Height = 24, FontSize = 16, Padding = new Thickness(0), ToolTip = "Mois précédent" };
            prev.Click += (s, e) => { calendarMonth = calendarMonth.AddMonths(-1); BuildCalendar(); };
            var next = new Button { Content = "›", Width = 28, Height = 24, FontSize = 16, Padding = new Thickness(0), ToolTip = "Mois suivant" };
            next.Click += (s, e) => { calendarMonth = calendarMonth.AddMonths(1); BuildCalendar(); };
            DockPanel.SetDock(prev, Dock.Left);
            DockPanel.SetDock(next, Dock.Right);
            header.Children.Add(prev);
            header.Children.Add(next);
            var title = calendarMonth.ToString("MMMM yyyy", fr);
            header.Children.Add(new TextBlock {
                Text = char.ToUpper(title[0]) + title.Substring(1), Foreground = fg, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            root.Children.Add(header);

            // Jours de la semaine (lundi en premier)
            var names = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };
            foreach (var n in new[] { "lu", "ma", "me", "je", "ve", "sa", "di" }) {
                names.Children.Add(new TextBlock { Text = n, Foreground = fg, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) });
            }
            root.Children.Add(names);

            // 6 semaines de jours
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7, Rows = 6 };
            int offset = ((int)calendarMonth.DayOfWeek + 6) % 7; // lundi = 0
            var first = calendarMonth.AddDays(-offset);
            for (int i = 0; i < 42; i++) {
                var day = first.AddDays(i);
                bool inMonth = day.Month == calendarMonth.Month;
                // Le style des boutons de NINA ignore les bordures : on marque le jour affiché en orange gras,
                // et aujourd'hui souligné
                var label = new TextBlock { Text = day.Day.ToString() };
                if (day == shown) { label.Foreground = System.Windows.Media.Brushes.Orange; label.FontWeight = FontWeights.Bold; }
                if (day == today) label.TextDecorations = TextDecorations.Underline;
                var b = new Button {
                    Content = label, Width = 32, Height = 26, Margin = new Thickness(1), Padding = new Thickness(0),
                    Opacity = inMonth ? 1.0 : 0.4, ToolTip = day.ToString("dddd d MMMM yyyy", fr)
                };
                var chosen = day;
                b.Click += (s, e) => {
                    var cur = Map.CurrentTimeUtc.ToLocalTime();
                    var local = new DateTime(chosen.Year, chosen.Month, chosen.Day, cur.Hour, cur.Minute, 0, DateTimeKind.Local);
                    CalendarPopup.IsOpen = false;
                    SetSimulatedTime(local.ToUniversalTime());
                };
                grid.Children.Add(b);
            }
            root.Children.Add(grid);

            CalendarHost.Child = root;
        }

        private void TimeBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) { ApplyTimeBox(); Map.Focus(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Map.Focus(); UpdateTimeStatus(); e.Handled = true; }
        }

        private void TimeBox_LostFocus(object sender, RoutedEventArgs e) => UpdateTimeStatus();

        private void ApplyTimeBox() {
            string[] formats = { "dd/MM/yyyy HH:mm", "d/M/yyyy H:mm", "dd/MM/yyyy H:mm", "dd/MM/yyyy HH'h'mm", "dd/MM/yyyy", "HH:mm", "H:mm" };
            var text = TimeBox.Text.Trim();
            if (DateTime.TryParseExact(text, formats, CultureInfo.GetCultureInfo("fr-FR"), DateTimeStyles.AssumeLocal, out var local)) {
                // Heure seule : on garde la date affichée
                if (!text.Contains("/")) {
                    var shown = Map.CurrentTimeUtc.ToLocalTime();
                    local = new DateTime(shown.Year, shown.Month, shown.Day, local.Hour, local.Minute, 0, DateTimeKind.Local);
                }
                SetSimulatedTime(local.ToUniversalTime());
            } else {
                TimeBox.Text = Map.CurrentTimeUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm");
            }
        }

        #endregion

        #region Menu Affichage

        private void LoadHorizon() {
            var horizon = PlanitarioPlugin.Current?.Profile?.ActiveProfile?.AstrometrySettings?.Horizon;
            Map.Horizon = horizon != null ? new LocalHorizon(horizon) : null;
            Map.InvalidateVisual();
            Map.NotifyDisplayChanged();
        }

        private void OnHorizonChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() => { LoadHorizon(); BuildDisplayMenu(); }));

        private void OnDisplayChanged(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(() => {
            FrameVisibleBox.IsChecked = Map.Display.CameraFrame;
            BuildDisplayMenu();
            Map.InvalidateVisual();
            UpdateViewStatus();
        }));

        private void SaveDisplay() {
            PlanitarioPlugin.Current?.SaveDisplay();
            Map.NotifyDisplayChanged();
        }

        /// <summary>
        /// En-tête de menu avec une marque nette : ✔ vert pour une option active (case vide sinon),
        /// ● pour le choix retenu dans une liste exclusive.
        /// </summary>
        private object MarkedHeader(string text, bool on, bool radio) {
            var fg = TryFindResource("PrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = new Border {
                Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(1.2), BorderBrush = fg, CornerRadius = new CornerRadius(radio ? 8 : 2),
                Background = System.Windows.Media.Brushes.Transparent
            };
            if (on) {
                var green = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(90, 210, 120));
                mark.BorderBrush = green;
                mark.Child = new TextBlock {
                    Text = radio ? "●" : "✔", Foreground = green, FontWeight = FontWeights.Bold, FontSize = radio ? 10 : 12,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
            }
            panel.Children.Add(mark);
            panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Opacity = on ? 1.0 : 0.75 });
            return panel;
        }

        /// <summary>Construit le menu Affichage (cases à cocher), reconstruit à chaque changement pour rester à jour.</summary>
        private void BuildDisplayMenu() {
            var d = Map.Display;
            var root = new MenuItem { Header = "Affichage" };
            root.SetResourceReference(Control.ForegroundProperty, "ButtonForegroundDisabledBrush");

            // Case à cocher bien visible : la coche du thème NINA est trop discrète dans les menus
            MenuItem Check(string header, Func<bool> get, Action<bool> set) {
                var item = new MenuItem { StaysOpenOnClick = true };
                item.Header = MarkedHeader(header, get(), false);
                item.Click += (s, e) => {
                    bool v = !get();
                    set(v);
                    item.Header = MarkedHeader(header, v, false);
                    SaveDisplay();
                    Map.InvalidateVisual();
                    FrameVisibleBox.IsChecked = d.CameraFrame;
                };
                return item;
            }
            string Offset(double v) => v == 0 ? "automatique" : $"{v:+0.0;-0.0} mag";
            // Bouton de réglage : met à jour la ligne d'information "label" sans refermer le menu
            MenuItem Cmd(string header, System.Action act, MenuItem label, Func<string> labelText) {
                var item = new MenuItem { Header = header, StaysOpenOnClick = true };
                item.Click += (s, e) => { act(); SaveDisplay(); Map.InvalidateVisual(); UpdateViewStatus(); label.Header = labelText(); };
                return item;
            }

            // Étoiles
            var stars = new MenuItem { Header = "Étoiles" };
            stars.Items.Add(Check("Afficher les étoiles", () => d.Stars, v => d.Stars = v));
            stars.Items.Add(Check("Noms des étoiles", () => d.StarNames, v => d.StarNames = v));
            stars.Items.Add(new Separator());
            Func<string> starText = () => $"Magnitude limite : {Offset(d.StarMagnitudeOffset)}";
            var starLabel = new MenuItem { Header = starText(), IsEnabled = false };
            stars.Items.Add(starLabel);
            stars.Items.Add(Cmd("Plus d'étoiles (+0,5 mag)", () => d.StarMagnitudeOffset = Math.Min(4, d.StarMagnitudeOffset + 0.5), starLabel, starText));
            stars.Items.Add(Cmd("Moins d'étoiles (−0,5 mag)", () => d.StarMagnitudeOffset = Math.Max(-4, d.StarMagnitudeOffset - 0.5), starLabel, starText));
            stars.Items.Add(Cmd("Magnitude automatique", () => d.StarMagnitudeOffset = 0, starLabel, starText));
            root.Items.Add(stars);

            root.Items.Add(Check("Soleil, Lune et planètes", () => d.SolarSystem, v => d.SolarSystem = v));

            // Couleur du ciel selon l'heure
            root.Items.Add(Check("Ciel selon l'heure (jour, crépuscules, nuit)", () => d.Atmosphere, v => { d.Atmosphere = v; UpdateViewStatus(); }));

            // Fond du ciel : Voie lactée OU couverture nuageuse (image satellite), au choix
            var milky = new MenuItem { Header = "Voie lactée / nuages" };
            var backItems = new System.Collections.Generic.List<(MenuItem item, string name, int mode)>();
            int BackMode() => d.CloudCover ? 2 : d.MilkyWay ? 1 : 0;
            foreach (var (name, mode) in new (string, int)[] { ("Voie lactée", 1), ("Couverture nuageuse (image satellite, essai)", 2), ("Ni l'une ni l'autre", 0) }) {
                var item = new MenuItem { Header = MarkedHeader(name, BackMode() == mode, true), StaysOpenOnClick = true };
                item.Click += (s, e) => {
                    d.MilkyWay = mode == 1;
                    d.CloudCover = mode == 2;
                    foreach (var other in backItems) other.item.Header = MarkedHeader(other.name, other.mode == mode, true);
                    SaveDisplay();
                    Map.InvalidateVisual();
                };
                backItems.Add((item, name, mode));
                milky.Items.Add(item);
            }
            milky.Items.Add(new Separator());
            milky.Items.Add(new MenuItem { Header = new TextBlock { Text = "Intensité de la Voie lactée" }, IsEnabled = false });
            var levels = new (string name, double value)[] { ("Discrète", 0.5), ("Normale", 1.0), ("Marquée", 1.6) };
            var levelItems = new System.Collections.Generic.List<(MenuItem item, string name, double value)>();
            foreach (var (name, value) in levels) {
                var item = new MenuItem { Header = MarkedHeader(name, Math.Abs(d.MilkyWayIntensity - value) < 0.01, true), StaysOpenOnClick = true };
                item.Click += (s, e) => {
                    d.MilkyWayIntensity = value;
                    foreach (var other in levelItems) other.item.Header = MarkedHeader(other.name, Math.Abs(other.value - value) < 0.01, true);
                    SaveDisplay();
                    Map.InvalidateVisual();
                };
                levelItems.Add((item, name, value));
                milky.Items.Add(item);
            }
            root.Items.Add(milky);

            // Ciel profond
            var dso = new MenuItem { Header = "Ciel profond" };
            dso.Items.Add(Check("Galaxies", () => d.Galaxies, v => d.Galaxies = v));
            dso.Items.Add(Check("Nébuleuses", () => d.Nebulae, v => d.Nebulae = v));
            dso.Items.Add(Check("Nébuleuses planétaires", () => d.PlanetaryNebulae, v => d.PlanetaryNebulae = v));
            dso.Items.Add(Check("Amas", () => d.Clusters, v => d.Clusters = v));
            dso.Items.Add(Check("Nébuleuses obscures", () => d.DarkNebulae, v => d.DarkNebulae = v));
            dso.Items.Add(Check("Noms des objets", () => d.DeepSkyNames, v => d.DeepSkyNames = v));
            dso.Items.Add(new Separator());
            Func<string> dsoText = () => $"Magnitude limite : {Offset(d.DeepSkyMagnitudeOffset)}";
            var dsoLabel = new MenuItem { Header = dsoText(), IsEnabled = false };
            dso.Items.Add(dsoLabel);
            dso.Items.Add(Cmd("Plus d'objets (+0,5 mag)", () => d.DeepSkyMagnitudeOffset = Math.Min(6, d.DeepSkyMagnitudeOffset + 0.5), dsoLabel, dsoText));
            dso.Items.Add(Cmd("Moins d'objets (−0,5 mag)", () => d.DeepSkyMagnitudeOffset = Math.Max(-6, d.DeepSkyMagnitudeOffset - 0.5), dsoLabel, dsoText));
            dso.Items.Add(Cmd("Magnitude automatique", () => d.DeepSkyMagnitudeOffset = 0, dsoLabel, dsoText));
            root.Items.Add(dso);

            // Lignes
            var lines = new MenuItem { Header = "Lignes" };
            lines.Items.Add(Check("Méridien", () => d.Meridian, v => d.Meridian = v));
            lines.Items.Add(Check("Équateur céleste", () => d.Equator, v => d.Equator = v));
            lines.Items.Add(Check("Écliptique", () => d.Ecliptic, v => d.Ecliptic = v));
            lines.Items.Add(Check("Grille équatoriale (AD/Déc)", () => d.EquatorialGrid, v => d.EquatorialGrid = v));
            lines.Items.Add(Check("Grille azimutale (Az/Alt)", () => d.AltAzGrid, v => d.AltAzGrid = v));
            lines.Items.Add(new Separator());
            lines.Items.Add(Check("Constellations", () => d.Constellations, v => d.Constellations = v));
            lines.Items.Add(Check("Noms des constellations", () => d.ConstellationNames, v => d.ConstellationNames = v));
            root.Items.Add(lines);

            var traj = new MenuItem { Header = "Trajectoire de la nuit" };
            traj.Items.Add(Check("Trajectoire de l'objet sélectionné", () => d.Trajectory, v => d.Trajectory = v));
            traj.Items.Add(Check("Créneau du retournement au méridien (réglages NINA)", () => d.MeridianFlip, v => d.MeridianFlip = v));
            root.Items.Add(traj);

            // Sol et horizon
            bool hasHrz = Map.Horizon != null && Map.Horizon.HasData;
            var ground = new MenuItem { Header = "Sol et horizon" };
            ground.Items.Add(Check("Sol", () => d.Ground, v => d.Ground = v));
            var hrz = Check(hasHrz ? "Horizon local (fichier .hrz du profil)" : "Horizon local (aucun fichier .hrz dans le profil)", () => d.CustomHorizon, v => d.CustomHorizon = v);
            hrz.IsEnabled = hasHrz;
            ground.Items.Add(hrz);
            ground.Items.Add(Check("Masquer ce qui est sous l'horizon", () => d.HideBelowHorizon, v => d.HideBelowHorizon = v));
            ground.Items.Add(Check("Points cardinaux", () => d.CardinalPoints, v => d.CardinalPoints = v));
            ground.Items.Add(Check("Réfraction atmosphérique", () => d.Refraction, v => d.Refraction = v));
            root.Items.Add(ground);

            // Instruments
            var instruments = new MenuItem { Header = "Instruments" };
            instruments.Items.Add(Check("Cadre caméra", () => d.CameraFrame, v => d.CameraFrame = v));
            instruments.Items.Add(Check("Réticule du télescope", () => d.TelescopeReticle, v => d.TelescopeReticle = v));
            instruments.Items.Add(Check("Image du cache Sky Survey dans le cadre (zoom sur le cadre)", () => d.FramePreview, v => d.FramePreview = v));
            instruments.Items.Add(Check("Dernière prise de vue (après « Pointer et centrer »)", () => d.CameraShot, v => d.CameraShot = v));
            instruments.Items.Add(Check("Champ du guidage (cadre bleu)", () => d.GuideField, v => d.GuideField = v));
            var clearShot = new MenuItem { Header = "Effacer la prise de vue incrustée" };
            clearShot.Click += (s, e) => CameraShotService.Clear();
            instruments.Items.Add(clearShot);
            root.Items.Add(instruments);

            MainMenu.Items.Clear();
            MainMenu.Items.Add(root);

            // Menu Outils
            var tools = new MenuItem { Header = "Outils" };
            tools.SetResourceReference(Control.ForegroundProperty, "ButtonForegroundDisabledBrush");
            var selection = new MenuItem { Header = "Sélection d'objets…" };
            selection.Click += (s, e) => OpenObjectSelection();
            tools.Items.Add(selection);
            var collimation = new MenuItem { Header = "Étoiles de collimation…" };
            collimation.Click += (s, e) => OpenCollimationStars();
            tools.Items.Add(collimation);
            var chart = new MenuItem { Header = "Cadrage…" };
            chart.Click += (s, e) => OpenAltitudeChart();
            tools.Items.Add(chart);
            var camAdjust = new MenuItem { Header = "Ajuster la caméra…" };
            camAdjust.Click += (s, e) => OpenCameraRotation();
            tools.Items.Add(camAdjust);
            // Champ du guidage : seulement avec PHD2 (ou Internal Guider) connecté dans NINA
            var guideItem = new MenuItem { Header = "Champ du guidage…" };
            ToolTipService.SetShowOnDisabled(guideItem, true);
            guideItem.Click += (s, e) => OpenGuideField();
            tools.Items.Add(guideItem);
            tools.SubmenuOpened += (s, e) => {
                guideItem.IsEnabled = GuideFieldWindow.GuiderSupported(out string why);
                guideItem.ToolTip = guideItem.IsEnabled ? why : why + " L'outil demande PHD2 (ou Internal Guider) connecté dans NINA.";
            };
            var weather = new MenuItem { Header = "Météo de la nuit…" };
            weather.Click += (s, e) => OpenWeather();
            tools.Items.Add(weather);
            tools.Items.Add(new Separator());
            // Bascule : un clic ouvre la fenêtre, un autre clic la ferme
            scopeMenuItem = new MenuItem { Header = MarkedHeader("Contrôle télescope", telescopeControl != null, false) };
            scopeMenuItem.Click += (s, e) => ToggleTelescopeControl();
            tools.Items.Add(scopeMenuItem);
            MainMenu.Items.Add(tools);
        }

        #endregion

        #region Outils

        private ObjectSelectionWindow objectSelection;

        /// <summary>Outils > Sélection d'objets (une seule fenêtre à la fois).</summary>
        private void OpenObjectSelection() {
            if (objectSelection != null) {
                if (objectSelection.WindowState == WindowState.Minimized) objectSelection.WindowState = WindowState.Normal;
                objectSelection.Activate();
                return;
            }
            // Clic dans la liste : l'objet est sélectionné, sans centrer ni zoomer la vue
            Action<SkySelection> select = sel => {
                Map.SetSelection(sel);
                var (_, alt) = Map.HorizontalOf(sel.J2000);
                SearchResult.Text = alt < 0 ? $"{sel.Name} : actuellement sous l'horizon." : $"{sel.Name} sélectionné.";
            };
            // Clic droit : on sélectionne l'objet (la courbe suit la sélection), puis on ouvre la courbe
            Action<SkySelection> chart = sel => {
                select(sel);
                OpenAltitudeChart();
            };
            objectSelection = new ObjectSelectionWindow(Map, select, chart) { Owner = this };
            objectSelection.Closed += (s, e) => objectSelection = null;
            objectSelection.Show();
        }

        private CollimationStarsWindow collimationStars;

        /// <summary>
        /// Outils > Étoiles de collimation (1.9.0) : étoiles brillantes et isolées pour collimater un Schmidt-Cassegrain
        /// (une seule fenêtre à la fois). Les pointages sont annoncés à Pianeta, qui note l'étoile dans son journal.
        /// </summary>
        private void OpenCollimationStars() {
            if (collimationStars != null) {
                if (collimationStars.WindowState == WindowState.Minimized) collimationStars.WindowState = WindowState.Normal;
                collimationStars.Activate();
                return;
            }
            Action<SkySelection> select = sel => {
                Map.SetSelection(sel);
                SearchResult.Text = $"{sel.Name} sélectionnée.";
            };
            collimationStars = new CollimationStarsWindow(Map, select, PointCollimationStar) { Owner = this };
            EventHandler<string> status = (s, text) => collimationStars?.ShowStatus(text);
            ActionStatusChanged += status;
            collimationStars.Closed += (s, e) => { ActionStatusChanged -= status; collimationStars = null; };
            collimationStars.Show();
        }

        /// <summary>Pointer (ou pointer et centrer) une étoile de collimation : sélectionnée sur la carte, puis même action que le menu.</summary>
        private void PointCollimationStar(CollimationCandidate c, SlewMode mode) {
            if (c == null) return;
            if (!NinaActions.TelescopeConnected) { SetActionStatus("Pointage : monture non connectée."); return; }
            if (c.CatalogIndex >= 0) Map.SetSelection(SkySelection.FromStar(StarCatalog.Instance, c.CatalogIndex));
            double rot = Map.FrameRotationDeg;
            var target = new ActionTarget {
                RaDeg = c.Star.RaDeg, DecDeg = c.Star.DecDeg, Rotation = rot, Name = c.ShortName, Description = c.Name
            };
            if (mode == SlewMode.Slew) {
                RunAction("Pointage", NinaActions.SlewTo(target.RaDeg, target.DecDeg, target.Rotation, target.Name, SlewMode.Slew), () => RecenterOn(target));
            } else {
                RunCenterAction("Pointage et centrage", target, SlewMode.Center);
            }
        }

        /// <summary>Pianeta a pointé une étoile de collimation : elle est sélectionnée et la vue la suit.</summary>
        private void OnPianetaStarPointed(PianetaStar star) {
            int i = CollimationStarsWindow.CatalogIndexOfHip(star.Hip);
            if (i >= 0) Map.SelectAndCenter(SkySelection.FromStar(StarCatalog.Instance, i));
            else if (!double.IsNaN(star.RaDeg) && !double.IsNaN(star.DecDeg))
                Map.SelectAndCenter(SkySelection.FromPoint(star.Label, Vec3.FromSpherical(star.RaDeg * SkyMath.Deg, star.DecDeg * SkyMath.Deg)));
            SetActionStatus($"Pianeta : {star.Label} {(star.Centered ? "pointée et centrée" : "pointée")} ({DateTime.Now:HH:mm:ss}).");
        }

        private TelescopeControlWindow telescopeControl;
        private MenuItem scopeMenuItem;

        /// <summary>Outils > Contrôle télescope : ouvre la raquette, ou la ferme si elle est déjà ouverte.</summary>
        private void ToggleTelescopeControl() {
            if (telescopeControl != null) {
                telescopeControl.Close();
                return;
            }
            telescopeControl = new TelescopeControlWindow(Map) { Owner = this };
            telescopeControl.Closed += (s, e) => {
                telescopeControl = null;
                if (scopeMenuItem != null) scopeMenuItem.Header = MarkedHeader("Contrôle télescope", false, false);
                ScopeOpenMark.Visibility = Visibility.Collapsed;
            };
            telescopeControl.Show();
            if (scopeMenuItem != null) scopeMenuItem.Header = MarkedHeader("Contrôle télescope", true, false);
            ScopeOpenMark.Visibility = Visibility.Visible;
        }

        // Raccourcis de la barre du bas
        private void ToolSelection_Click(object sender, RoutedEventArgs e) => OpenObjectSelection();
        private void ToolCollimation_Click(object sender, RoutedEventArgs e) => OpenCollimationStars();
        private void ToolFraming_Click(object sender, RoutedEventArgs e) => OpenAltitudeChart();
        private void ToolScope_Click(object sender, RoutedEventArgs e) => ToggleTelescopeControl();
        private void ToolWeather_Click(object sender, RoutedEventArgs e) => OpenWeather();

        #region Zoom sans souris (barre de titre)

        private static readonly (double fov, string label)[] ZoomLevels = {
            (270, "Ciel entier"), (180, "180°"), (120, "120°"), (90, "90°"), (60, "60°"), (40, "40°"), (20, "20°"),
            (10, "10°"), (5, "5°"), (2, "2°"), (1, "1°"), (0.5, "0,5°")
        };

        private const double ZoomStep = 1.5;   // un clic sur + ou − : champ divisé ou multiplié par 1,5
        private bool updatingZoomBox;

        private void InitZoomBox() {
            foreach (var z in ZoomLevels) ZoomBox.Items.Add(new ComboBoxItem { Content = z.label, Tag = z.fov });
            UpdateZoomBox();
        }

        /// <summary>Affiche le champ actuel (molette, zoom sur le cadre…) sans relancer de zoom.</summary>
        private void UpdateZoomBox() {
            if (ZoomBox == null) return;
            updatingZoomBox = true;
            double fov = Map.FovDegrees;
            ZoomBox.SelectedIndex = -1;
            ZoomBox.Text = fov >= Map.MaxFovDegrees - 0.5 ? "Ciel entier"
                         : fov >= 10 ? $"{fov:0}°" : fov >= 1 ? $"{fov:0.#}°" : $"{fov:0.##}°";
            updatingZoomBox = false;
        }

        private void ZoomBox_SelectionChanged(object sender, SelectionChangedEventArgs e) {
            if (updatingZoomBox || !(ZoomBox.SelectedItem is ComboBoxItem item) || !(item.Tag is double fov)) return;
            Map.ZoomTo(fov);   // met aussi à jour le texte via ViewChanged
            Map.Focus();
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(1 / ZoomStep);

        private void ZoomOut_Click(object sender, RoutedEventArgs e) => Map.ZoomBy(ZoomStep);

        #endregion
        private void ToolCameraAdjust_Click(object sender, RoutedEventArgs e) => OpenCameraRotation();

        private WeatherWindow weatherWindow;
        private CameraRotationWindow cameraRotationWindow;
        private GuideFieldWindow guideFieldWindow;

        /// <summary>Outils > Champ du guidage (une seule fenêtre à la fois).</summary>
        private void OpenGuideField() {
            if (guideFieldWindow != null) {
                if (guideFieldWindow.WindowState == WindowState.Minimized) guideFieldWindow.WindowState = WindowState.Normal;
                guideFieldWindow.Activate();
                return;
            }
            guideFieldWindow = new GuideFieldWindow(this) { Owner = this };
            guideFieldWindow.Closed += (s, e) => guideFieldWindow = null;
            guideFieldWindow.Show();
        }

        /// <summary>Outils > Ajuster la caméra (une seule fenêtre à la fois).</summary>
        private void OpenCameraRotation() {
            if (cameraRotationWindow != null) {
                if (cameraRotationWindow.WindowState == WindowState.Minimized) cameraRotationWindow.WindowState = WindowState.Normal;
                cameraRotationWindow.Activate();
                return;
            }
            cameraRotationWindow = new CameraRotationWindow(this) { Owner = this };
            cameraRotationWindow.Closed += (s, e) => cameraRotationWindow = null;
            cameraRotationWindow.Show();
        }

        /// <summary>Outils > Météo de la nuit (une seule fenêtre à la fois).</summary>
        private void OpenWeather() {
            if (weatherWindow != null) {
                if (weatherWindow.WindowState == WindowState.Minimized) weatherWindow.WindowState = WindowState.Normal;
                weatherWindow.Activate();
                return;
            }
            weatherWindow = new WeatherWindow(Map) { Owner = this };
            weatherWindow.Closed += (s, e) => weatherWindow = null;
            weatherWindow.Show();
        }

        /// <summary>Raccourci : pointer et centrer sur l'objet sélectionné, avec la rotation du cadre.</summary>
        private void ToolSlewCenter_Click(object sender, RoutedEventArgs e) {
            var sel = Map.Selection;
            if (sel == null) { SetActionStatus("Pointer et centrer : aucun objet sélectionné."); return; }
            if (!NinaActions.TelescopeConnected) { SetActionStatus("Pointer et centrer : monture non connectée."); return; }
            var pos = Map.SelectionJ2000();
            double rot = Map.FrameRotationDeg;
            var target = new ActionTarget {
                RaDeg = pos.Lon / SkyMath.Deg, DecDeg = pos.Lat / SkyMath.Deg, Rotation = rot, Name = sel.Name,
                Description = $"{sel.Name} ({rot:0.#}°)"
            };
            RunCenterAction("Pointage et centrage", target, SlewMode.Center);
        }

        private AltitudeChartWindow altitudeChart;

        /// <summary>Outils > Cadrage : courbe de hauteur, aperçu et réglages du cadre de l'objet sélectionné (une seule fenêtre).</summary>
        private void OpenAltitudeChart() {
            // Le cadrage porte sur l'objet sélectionné : si le cadre est ailleurs (plus d'un demi-champ), on l'y amène.
            // Un léger décalage voulu du cadre autour de l'objet est conservé.
            if (Map.Selection != null) {
                var (ra, dec) = Map.ViewCenterJ2000();
                var center = Vec3.FromSpherical(ra, dec);
                var (fw, fh) = Map.TotalFrameSize();
                double dist = Math.Acos(Math.Max(-1, Math.Min(1, center.Dot(Map.SelectionJ2000())))) / SkyMath.Deg;
                if (dist > 0.5 * Math.Max(0.2, Math.Max(fw, fh))) {
                    Map.CenterOnSelection();
                    PushState();
                }
            }
            if (altitudeChart != null) {
                if (altitudeChart.WindowState == WindowState.Minimized) altitudeChart.WindowState = WindowState.Normal;
                altitudeChart.Activate();
                altitudeChart.FollowSelection();
                return;
            }
            altitudeChart = new AltitudeChartWindow(Map, this) { Owner = this };
            altitudeChart.Closed += (s, e) => altitudeChart = null;
            altitudeChart.Show();
        }

        #endregion

        #region Barre de titre

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void Maximize_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnStateChanged(EventArgs e) {
            base.OnStateChanged(e);
            // Fenêtre sans cadre Windows : une fois agrandie, elle déborde de l'écran de la largeur de la bordure
            RootPanel.Margin = WindowState == WindowState.Maximized
                ? SystemParameters.WindowResizeBorderThickness
                : new Thickness(0);
        }

        #endregion

        #region Recherche

        private void SearchBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Enter) {
                // Entrée : la suggestion en surbrillance si la liste est ouverte, sinon la recherche classique
                if (SuggestVisible && suggestIndex >= 0 && suggestIndex < suggestHits.Count) ApplyHit(suggestHits[suggestIndex]);
                else RunSearch();
                HideSuggestions();
                e.Handled = true;
            }
        }

        private bool fillingSearchBox;
        private List<SearchHit> suggestHits = new List<SearchHit>();
        private int suggestIndex = -1;
        private readonly List<Border> suggestRows = new List<Border>();
        private static readonly System.Windows.Media.Brush HighlightBrush =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 70, 130, 210));

        private bool SuggestVisible => SuggestBorder.Visibility == Visibility.Visible;

        private void HideSuggestions() => SuggestBorder.Visibility = Visibility.Collapsed;

        /// <summary>Suggestions à partir de 2 caractères (comme la recherche de l'assistant de cadrage de NINA).</summary>
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) {
            if (fillingSearchBox) return;
            var text = SearchBox.Text;
            if (string.IsNullOrWhiteSpace(text) || SkySearch.Normalize(text).Length < 2) {
                HideSuggestions();
                return;
            }
            try { suggestHits = SkySearch.Suggest(text, 15); } catch { suggestHits = new List<SearchHit>(); }
            BuildSuggestionRows();
            if (!DsoCatalog.Instance.IsLoaded) SearchResult.Text = "Catalogue du ciel profond en cours de chargement…";
        }

        /// <summary>
        /// Lignes de la liste, dessinées à la main (le style de liste de NINA ne défile pas bien ici) :
        /// survol et flèches pour la surbrillance, clic pour choisir.
        /// </summary>
        private void BuildSuggestionRows() {
            SuggestPanel.Children.Clear();
            suggestRows.Clear();
            var fg = TryFindResource("PrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.White;
            for (int i = 0; i < suggestHits.Count; i++) {
                var hit = suggestHits[i];
                int index = i;
                var content = new StackPanel { Margin = new Thickness(6, 3, 6, 3) };
                content.Children.Add(new TextBlock { Text = hit.Label, Foreground = fg, FontWeight = FontWeights.Bold });
                if (!string.IsNullOrEmpty(hit.Detail)) {
                    content.Children.Add(new TextBlock { Text = hit.Detail, Foreground = fg, Opacity = 0.7, FontSize = 11, TextWrapping = TextWrapping.Wrap });
                }
                var row = new Border { Child = content, Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand };
                row.MouseEnter += (s, e) => Highlight(index, false);
                row.MouseLeftButtonUp += (s, e) => { ApplyHit(hit); HideSuggestions(); e.Handled = true; };
                suggestRows.Add(row);
                SuggestPanel.Children.Add(row);
            }
            SuggestScroll.ScrollToTop();
            SuggestBorder.Visibility = suggestHits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            Highlight(suggestHits.Count > 0 ? 0 : -1, false);
        }

        private void Highlight(int index, bool scroll) {
            suggestIndex = index;
            for (int i = 0; i < suggestRows.Count; i++) {
                suggestRows[i].Background = i == index ? HighlightBrush : System.Windows.Media.Brushes.Transparent;
            }
            if (scroll && index >= 0 && index < suggestRows.Count) suggestRows[index].BringIntoView();
        }

        /// <summary>On ferme la liste quand on passe à autre chose (clic sur la carte, autre champ…).</summary>
        private void SearchBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) {
            // Un clic sur une ligne ou sur la barre de défilement ne prend pas le focus : la liste reste ouverte
            if (e.NewFocus is DependencyObject d && SuggestBorder.IsAncestorOf(d)) return;
            HideSuggestions();
        }

        /// <summary>Flèches haut/bas et Échap dans la zone de saisie.</summary>
        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (!SuggestVisible || suggestRows.Count == 0) return;
            if (e.Key == Key.Down) {
                Highlight(Math.Min(suggestRows.Count - 1, suggestIndex + 1), true);
                e.Handled = true;
            } else if (e.Key == Key.Up) {
                Highlight(Math.Max(0, suggestIndex - 1), true);
                e.Handled = true;
            } else if (e.Key == Key.Escape) {
                HideSuggestions();
                e.Handled = true;
            }
        }

        /// <summary>Sélectionne et centre l'objet choisi dans la liste.</summary>
        private void ApplyHit(SearchHit hit) {
            fillingSearchBox = true;
            SearchBox.Text = hit.Label;
            SearchBox.CaretIndex = SearchBox.Text.Length;
            fillingSearchBox = false;

            SkySelection sel = null;
            if (hit.BodyKey != null) {
                if (Map.SelectBody(hit.BodyKey)) sel = Map.Selection;
            } else if (hit.Make != null) {
                sel = hit.Make();
                Map.SelectAndCenter(sel);
            }
            if (sel == null) { SearchResult.Text = $"« {hit.Label} » introuvable."; return; }
            if (Map.FovDegrees > 30) Map.ZoomToFrame();
            var (_, alt) = Map.HorizontalOf(Map.SelectionJ2000());
            SearchResult.Text = alt < 0 ? $"{sel.Name} : actuellement sous l'horizon." : $"{sel.Name} trouvé.";
        }

        private void Search_Click(object sender, RoutedEventArgs e) {
            HideSuggestions();
            RunSearch();
        }

        private void RunSearch() {
            var text = SearchBox.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!DsoCatalog.Instance.IsLoaded) {
                SearchResult.Text = "Catalogue du ciel profond en cours de chargement, réessaie dans un instant.";
                return;
            }
            // Meilleure correspondance : la première suggestion (exacte d'abord, puis début de nom…)
            var hit = SkySearch.Suggest(text, 1).Count > 0 ? SkySearch.Suggest(text, 1)[0] : null;
            if (hit == null) {
                SearchResult.Text = $"« {text.Trim()} » introuvable.";
                return;
            }
            ApplyHit(hit);
        }

        #endregion

        #region Échange avec l'assistant de cadrage de NINA

        /// <summary>Déclenche l'Import du cadrage de NINA, exactement comme son bouton.</summary>
        private void SendToNina_Click(object sender, RoutedEventArgs e) {
            var fa = PlanitarioPlugin.Current?.Framing;
            if (fa == null) { NinaSyncText.Text = "Assistant de cadrage de NINA indisponible."; return; }
            if (PlanitarioPlugin.Current?.UseIntegratedPlanetarium != true) {
                NinaSyncText.Text = "Choisis « Planétarium intégré » dans les options du plugin.";
                return;
            }
            PushState();
            var cmd = fa.CoordsFromPlanetariumCommand;
            if (cmd != null && cmd.CanExecute(null)) {
                cmd.Execute(null);
                NinaSyncText.Text = $"Envoyé au cadrage à {DateTime.Now:HH:mm:ss}.";
            }
        }

        private void FetchFromNina_Click(object sender, RoutedEventArgs e) => FetchFromNina(quiet: false);

        /// <summary>Centre Planitario sur la cible et la rotation de l'assistant de cadrage de NINA.</summary>
        private void FetchFromNina(bool quiet) {
            var plugin = PlanitarioPlugin.Current;
            if (plugin == null || !plugin.TryReadNinaFraming(out double raDeg, out double decDeg, out double rot, out string name)) {
                if (!quiet) NinaSyncText.Text = "Aucune cible dans l'assistant de cadrage de NINA.";
                return;
            }
            double ra = raDeg * SkyMath.Deg, dec = decDeg * SkyMath.Deg;
            var ninaMosaic = plugin.ReadNinaMosaic();
            if (ninaMosaic.HasValue) SetMosaicBoxes(ninaMosaic.Value.horizontal, ninaMosaic.Value.vertical, ninaMosaic.Value.overlap);
            Map.FrameRotationDeg = rot;
            SetRotationBox(rot);
            Map.CenterOnJ2000(ra, dec);
            if (Map.FovDegrees > 30) Map.ZoomToFrame();

            // On sélectionne l'objet du même nom s'il est tout près du centre
            var found = string.IsNullOrWhiteSpace(name) ? null : SkySearch.Find(name);
            if (found != null) {
                double sep = Math.Acos(Math.Max(-1, Math.Min(1, found.J2000.Dot(Vec3.FromSpherical(ra, dec))))) / SkyMath.Deg;
                if (sep < 2) Map.SetSelection(found);
            }
            PushState();
            NinaSyncText.Text = $"Cible du cadrage reprise{(string.IsNullOrWhiteSpace(name) ? "" : " : " + name)}.";
        }

        #endregion

        private void ZoomFrame_Click(object sender, RoutedEventArgs e) => Map.ZoomToFrame();

        private bool updatingMosaic;

        /// <summary>Panneaux et recouvrement saisis : carte, puis assistant de cadrage de NINA.</summary>
        private void Mosaic_TextChanged(object sender, TextChangedEventArgs e) {
            if (updatingMosaic || !IsLoaded) return;
            if (!int.TryParse(MosaicHBox.Text, out int hp) || !int.TryParse(MosaicVBox.Text, out int vp)) return;
            if (!double.TryParse(MosaicOverlapBox.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double ov)) return;
            hp = Math.Max(1, Math.Min(20, hp));
            vp = Math.Max(1, Math.Min(20, vp));
            ov = Math.Max(0, Math.Min(90, ov)) / 100.0;
            ApplyMosaic(hp, vp, ov);
        }

        private void ApplyMosaic(int hp, int vp, double ov) {
            Map.MosaicHorizontal = hp;
            Map.MosaicVertical = vp;
            Map.MosaicOverlap = ov;
            Map.InvalidateVisual();
            if (PlanitarioPlugin.Current != null) {
                PlanitarioPlugin.Current.Mosaic = (hp, vp, ov);
                PlanitarioPlugin.Current.ApplyMosaicToNina();
            }
            PushState();
            RaiseFrameSettingsChanged();
        }

        #region Réglages du cadre partagés avec la fenêtre Courbe de hauteur

        /// <summary>Texte d'état des actions (pointage…), relayé aux autres fenêtres.</summary>
        internal event EventHandler<string> ActionStatusChanged;

        private void SetActionStatus(string text) {
            ActionStatus.Text = text;
            ActionStatusChanged?.Invoke(this, text);
        }

        /// <summary>
        /// Pointe et centre (astrométrie) sur le centre du cadre actuel, avec sa rotation : même action que
        /// le clic droit dans le cadre. Renvoie un message d'erreur, ou null si l'action est lancée.
        /// </summary>
        internal string SlewAndCenterFrame() {
            if (!NinaActions.TelescopeConnected) return "Monture non connectée.";
            var (ra, dec) = Map.ViewCenterJ2000();
            double rot = Map.FrameRotationDeg;
            string name = Map.Selection?.Name ?? string.Empty;
            var target = new ActionTarget {
                RaDeg = ra / SkyMath.Deg, DecDeg = dec / SkyMath.Deg, Rotation = rot, Name = name, IsFrame = true,
                Description = $"Cadre{(name.Length > 0 ? " – " + name : "")} ({rot:0.#}°)"
            };
            RunCenterAction("Pointage et centrage", target, SlewMode.Center);
            return null;
        }

        /// <summary>Déplace le cadre (centre de la vue) sur une direction J2000 : la vue suit ce point.</summary>
        internal void MoveFrameTo(Vec3 j2000) {
            Map.CenterOnJ2000(j2000.Lon, j2000.Lat);
            PushState();
        }

        /// <summary>Rotation ou mosaïque modifiée (ici, à la souris sur la carte, ou depuis une autre fenêtre).</summary>
        internal event EventHandler FrameSettingsChanged;

        private void RaiseFrameSettingsChanged() => FrameSettingsChanged?.Invoke(this, EventArgs.Empty);

        /// <summary>Rotation (°), panneaux horizontaux et verticaux, recouvrement (%).</summary>
        internal (double rotation, int horizontal, int vertical, double overlapPercent) FrameSettings =>
            (Map.FrameRotationDeg, Map.MosaicHorizontal, Map.MosaicVertical, Map.MosaicOverlap * 100);

        internal void SetFrameRotation(double rotation) {
            Map.FrameRotationDeg = rotation;
            SetRotationBox(Map.FrameRotationDeg);
            PushState();
            RaiseFrameSettingsChanged();
        }

        internal void SetMosaic(int horizontal, int vertical, double overlapPercent) {
            int hp = Math.Max(1, Math.Min(20, horizontal)), vp = Math.Max(1, Math.Min(20, vertical));
            double ov = Math.Max(0, Math.Min(90, overlapPercent)) / 100.0;
            updatingMosaic = true;
            MosaicHBox.Text = hp.ToString();
            MosaicVBox.Text = vp.ToString();
            MosaicOverlapBox.Text = (ov * 100).ToString("0.#", CultureInfo.InvariantCulture);
            updatingMosaic = false;
            ApplyMosaic(hp, vp, ov);
        }

        #endregion

        private void SetMosaicBoxes(int hp, int vp, double ov) {
            updatingMosaic = true;
            MosaicHBox.Text = hp.ToString();
            MosaicVBox.Text = vp.ToString();
            MosaicOverlapBox.Text = (ov * 100).ToString("0.#", CultureInfo.InvariantCulture);
            updatingMosaic = false;
            Map.MosaicHorizontal = hp;
            Map.MosaicVertical = vp;
            Map.MosaicOverlap = ov;
            if (PlanitarioPlugin.Current != null) PlanitarioPlugin.Current.Mosaic = (hp, vp, ov);
            Map.InvalidateVisual();
            RaiseFrameSettingsChanged();
        }

        private void Clear_Click(object sender, RoutedEventArgs e) => Map.ClearSelection();

        private void OnStateChanged(object sender, EventArgs e) {
            Dispatcher.BeginInvoke(new Action(() => {
                var t = PlanitarioState.Instance.LastImportRequest;
                LastImportText.Text = t.HasValue ? $"Dernier Import reçu de NINA : {t.Value:HH:mm:ss}" : string.Empty;
            }));
        }
    }
}
