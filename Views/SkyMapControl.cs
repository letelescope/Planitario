using Planitario.Core;
using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Planitario.Views {

    /// <summary>
    /// Carte du ciel. Les étoiles sont dessinées pixel par pixel dans une image (rapide, aucun objet WPF
    /// par étoile) ; les objets du ciel profond, le sol, le cadre caméra et les noms sont dessinés par-dessus.
    /// Souris : bouton gauche maintenu = déplacer, molette = zoom autour du centre, Maj + molette = zoom vers le curseur,
    /// Ctrl + molette = tourner le cadre,
    /// clic = sélectionner, double-clic = sélectionner et centrer.
    /// Le cadre caméra est toujours au centre de la vue, comme l'oculaire CCD de Stellarium.
    /// </summary>
    public class SkyMapControl : FrameworkElement {

        // --- Couleurs et stylos ----------------------------------------------------------
        private static readonly Brush SkyBrush = Freeze(new SolidColorBrush(Color.FromRgb(4, 7, 18)));
        private static readonly Brush GroundBrush = Freeze(new SolidColorBrush(Color.FromArgb(235, 18, 22, 14)));
        private static readonly Brush GroundBrushLight = Freeze(new SolidColorBrush(Color.FromArgb(110, 18, 22, 14)));
        private static readonly Pen LocalHorizonPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(150, 135, 85))), 1.3));
        private static readonly Pen EqGridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(150, 70, 110, 175))), 0.8));
        private static readonly Pen AltAzGridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(140, 160, 125, 70))), 0.8));
        private static readonly Pen EquatorPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(220, 90, 145, 230))), 1.2));
        private static readonly Pen EclipticPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(220, 225, 185, 80))), 1.2));
        private static readonly Pen MeridianPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(220, 210, 95, 95))), 1.2));
        private static readonly Pen HorizonPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(120, 110, 70))), 1.2));
        private static readonly Brush CardinalBrush = Freeze(new SolidColorBrush(Color.FromRgb(230, 120, 90)));
        private static readonly Brush StarLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(150, 175, 210)));
        private static readonly Pen SelectionPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 210, 80))), 1.5));
        private static readonly Pen FramePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 80, 80))), 1.6));
        private static readonly Brush FrameBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 80, 80)));
        private static readonly Typeface UiFont = new Typeface("Segoe UI");

        // Familles d'objets : galaxie, nébuleuse, planétaire, amas, nébuleuse obscure
        private static readonly Brush[] DsoBrushes = {
            Freeze(new SolidColorBrush(Color.FromRgb(240, 120, 100))),
            Freeze(new SolidColorBrush(Color.FromRgb(110, 205, 140))),
            Freeze(new SolidColorBrush(Color.FromRgb(90, 210, 230))),
            Freeze(new SolidColorBrush(Color.FromRgb(230, 210, 100))),
            Freeze(new SolidColorBrush(Color.FromRgb(140, 140, 150))),
        };
        private static readonly Pen[] DsoPens = {
            Freeze(new Pen(DsoBrushes[0], 1.1)),
            Freeze(new Pen(DsoBrushes[1], 1.1)),
            Freeze(new Pen(DsoBrushes[2], 1.1)),
            Freeze(new Pen(DsoBrushes[3], 1.1) { DashStyle = Freeze(new DashStyle(new double[] { 3, 2 }, 0)) }),
            Freeze(new Pen(DsoBrushes[4], 1.1) { DashStyle = Freeze(new DashStyle(new double[] { 2, 2 }, 0)) }),
        };

        private readonly SkyView view = new SkyView();
        private readonly StarCatalog catalog = StarCatalog.Instance;
        private readonly DsoCatalog dsoCatalog = DsoCatalog.Instance;
        private readonly DispatcherTimer clock;

        private Mat3 j2000ToHorizon;
        private Vec3 sunHorizon = new Vec3(0, 0, -1);

        /// <summary>Hauteur du Soleil (degrés) à l'instant affiché.</summary>
        public double SunAltitudeDeg => sunHorizon.Lat / SkyMath.Deg;
        private bool timeReady;
        private WriteableBitmap starBitmap;
        private int[] pixels = Array.Empty<int>();
        private int pixelWidth, pixelHeight;

        // Étoiles dessinées à la dernière image (pour le clic et les noms)
        private int[] drawnIndex = new int[4096];
        private float[] drawnX = new float[4096];
        private float[] drawnY = new float[4096];
        private int drawnCount;

        // Objets du ciel profond dessinés à la dernière image
        private readonly List<(DsoEntry dso, double x, double y, double r)> drawnDsos = new List<(DsoEntry, double, double, double)>();
        private readonly List<Rect> placedLabels = new List<Rect>();

        // Suivi : après « Centrer », la vue reste accrochée à ce point du ciel malgré la rotation de la Terre
        private Vec3? trackedJ2000;

        private Point mouseDown, lastMouse;
        private bool dragging;

        public SkyMapControl() {
            Focusable = true;
            ClipToBounds = true;
            // Agrandissement lissé de l'image basse résolution de la Voie lactée
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
            clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            clock.Tick += (s, e) => InvalidateVisual();
            // Nouvelle image satellite (ou message) pour la couverture nuageuse
            Planitario.Services.CloudCoverService.Changed += (s, e) => Dispatcher.BeginInvoke(new Action(InvalidateVisual));
            Planitario.Services.GuideFieldService.Changed += (s, e) => Dispatcher.BeginInvoke(new Action(InvalidateVisual));
            Loaded += (s, e) => {
                UpdateTime();
                clock.Start();
                dsoCatalog.Loaded += OnDsoLoaded;
                _ = dsoCatalog.EnsureLoadedAsync();
            };
            Unloaded += (s, e) => {
                clock.Stop();
                dsoCatalog.Loaded -= OnDsoLoaded;
            };
        }

        private void OnDsoLoaded(object sender, EventArgs e) => Dispatcher.BeginInvoke(new Action(InvalidateVisual));

        #region Propriétés publiques

        /// <summary>Lieu d'observation (latitude, longitude en degrés, est positif).</summary>
        public Func<(double latitude, double longitude, double elevation)> SiteProvider { get; set; }

        /// <summary>Choix du menu Affichage (partagés avec le plugin, enregistrés dans le profil).</summary>
        public DisplaySettings Display { get; set; } = new DisplaySettings();

        /// <summary>Horizon local du profil NINA (fichier .hrz), ou null.</summary>
        public LocalHorizon Horizon { get; set; }

        /// <summary>
        /// Horizon local tel qu'il est affiché (sol et horizon local cochés, fichier .hrz présent), sinon null :
        /// c'est lui qui compte pour les durées de visibilité.
        /// </summary>
        public LocalHorizon ActiveHorizon => Display.Ground && Display.CustomHorizon && Horizon != null && Horizon.HasData ? Horizon : null;

        /// <summary>Une option d'affichage a changé (menu Affichage, horizon rechargé…).</summary>
        public event EventHandler DisplayChanged;
        public void NotifyDisplayChanged() => DisplayChanged?.Invoke(this, EventArgs.Empty);

        public bool UseRefraction => Display.Refraction;

        /// <summary>Vrai quand la vue suit un point du ciel (après « Centrer »).</summary>
        public bool IsTracking => trackedJ2000.HasValue || trackedBody != null;

        public SkySelection Selection { get; private set; }

        // Cadre caméra (au centre de la vue)
        public bool ShowFrame => Display.CameraFrame;
        public double FrameWidthDeg { get; set; } = 1.0;
        public double FrameHeightDeg { get; set; } = 0.7;

        private double frameRotationDeg;
        /// <summary>Rotation du cadre, convention NINA (angle de position du haut de l'image, du nord vers l'est).</summary>
        public double FrameRotationDeg {
            get => frameRotationDeg;
            set { frameRotationDeg = ((value % 360) + 360) % 360; InvalidateVisual(); }
        }

        public DateTime RenderTimeUtc { get; private set; } = DateTime.UtcNow;

        private DateTime? simulatedUtc;
        /// <summary>Heure simulée (UTC), ou null pour l'heure réelle. Le ciel est alors figé à cet instant.</summary>
        public DateTime? SimulatedUtc {
            get => simulatedUtc;
            set {
                simulatedUtc = value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null;
                UpdateTime();
                InvalidateVisual();
                TimeChanged?.Invoke(this, EventArgs.Empty);
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Instant affiché : l'heure simulée si elle est réglée, sinon l'heure réelle.</summary>
        public DateTime CurrentTimeUtc => simulatedUtc ?? DateTime.UtcNow;

        public bool IsSimulatedTime => simulatedUtc.HasValue;

        public event EventHandler TimeChanged;

        public double FovDegrees => view.Fov / SkyMath.Deg;

        /// <summary>La magnitude limite des étoiles suit le zoom : environ 6 à 90°, 8,5 à 5°.</summary>
        public double MagnitudeLimit {
            get {
                double lim = 5.5 + 2.2 * Math.Log10(100.0 / FovDegrees) + Display.StarMagnitudeOffset;
                lim = Math.Max(3.0, Math.Min(12.0, lim));
                // Ciel clair : seules les étoiles brillantes percent, comme à l'œil
                if (Display.Atmosphere) lim = Math.Min(lim, DaylightStarLimit(SunAltitudeDeg));
                return lim;
            }
        }

        /// <summary>Magnitude limite des objets du ciel profond (plus tolérante : ce sont des cibles photo).</summary>
        public double DeepSkyMagnitudeLimit {
            get {
                double lim = 7.5 + 2.6 * Math.Log10(100.0 / FovDegrees) + Display.DeepSkyMagnitudeOffset;
                return Math.Max(4.0, Math.Min(16.0, lim));
            }
        }

        public event EventHandler SelectionChanged;
        public event EventHandler ViewChanged;
        public event EventHandler FrameRotationChanged;
        public event EventHandler<string> CursorInfoChanged;

        /// <summary>Clic droit : la fenêtre construit le menu contextuel.</summary>
        public event EventHandler<Point> ContextRequested;

        /// <summary>Position actuelle du télescope (J2000), null s'il n'est pas connecté.</summary>
        public Vec3? TelescopeJ2000 {
            get => telescopeJ2000;
            set { telescopeJ2000 = value; InvalidateVisual(); }
        }
        private Vec3? telescopeJ2000;

        public string TelescopeLabel { get; set; } = "Télescope";

        public void ClearSelection() {
            Selection = null;
            bubble = null;
            InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Sélectionne un objet sans déplacer la vue.</summary>
        public void SetSelection(SkySelection selection) {
            Selection = selection;
            bubble = null;
            InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Sélectionne un objet trouvé par la recherche et centre la vue dessus.</summary>
        public void SelectAndCenter(SkySelection selection) {
            Selection = selection;
            bubble = null;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            CenterOnSelection();
        }

        /// <summary>Centre la vue sur des coordonnées J2000 (radians).</summary>
        public void CenterOnJ2000(double raRad, double decRad) {
            if (!timeReady) UpdateTime();
            trackedBody = null;
            trackedJ2000 = Vec3.FromSpherical(raRad, decRad);
            view.CenterOn(ToApparentHorizon(trackedJ2000.Value));
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ZoomTo(double fovDeg) {
            view.Fov = fovDeg * SkyMath.Deg;
            // Ciel entier : la vue part vers le zénith, le suivi d'un objet la ramènerait sinon
            if (view.Fov > 170 * SkyMath.Deg) { trackedJ2000 = null; trackedBody = null; }
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Zoom autour du centre (facteur &lt; 1 : on se rapproche), comme la molette.</summary>
        public void ZoomBy(double factor) => ZoomTo(view.Fov * factor / SkyMath.Deg);

        public double MinFovDegrees => SkyView.MinFov / SkyMath.Deg;
        public double MaxFovDegrees => SkyView.MaxFov / SkyMath.Deg;

        public void CenterOnSelection() {
            if (Selection == null) return;
            trackedBody = Selection.BodyKey;
            trackedJ2000 = SelectionJ2000();
            view.CenterOn(ToApparentHorizon(trackedJ2000.Value));
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Zoom pour que le cadre occupe environ un tiers de la largeur.</summary>
        public void ZoomToFrame() {
            var (tw, th) = TotalFrameSize();
            double size = Math.Max(tw, th);
            view.Fov = Math.Max(SkyView.MinFov, size * 3 * SkyMath.Deg);
            InvalidateVisual();
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Centre de la vue en coordonnées J2000 (radians).</summary>
        public (double ra, double dec) ViewCenterJ2000() {
            var eq = ViewCenterVectorJ2000();
            return (eq.Lon, eq.Lat);
        }

        private Vec3 ViewCenterVectorJ2000() {
            if (!timeReady) UpdateTime();
            var h = UseRefraction ? SkyMath.RemoveRefraction(view.Center) : view.Center;
            return j2000ToHorizon.Transpose().Apply(h);
        }

        /// <summary>Altitude et azimut actuels (radians, apparents) d'une direction J2000.</summary>
        public (double az, double alt) HorizontalOf(Vec3 j2000) {
            if (!timeReady) UpdateTime();
            var h = ToApparentHorizon(j2000);
            double a = Math.Atan2(h.Y, h.X);
            if (a < 0) a += 2 * Math.PI;
            return (a, h.Lat);
        }

        #endregion

        /// <summary>Direction (apparente) cachée par le sol, ou par le relief si l'horizon local est actif.</summary>
        private bool IsHidden(in Vec3 hz) {
            if (Display.CustomHorizon && Horizon != null && Horizon.HasData) return Horizon.IsBelow(hz);
            return hz.Z < 0;
        }

        private Vec3 ToApparentHorizon(Vec3 j2000) {
            var h = j2000ToHorizon.Apply(j2000);
            return UseRefraction && h.Z > -0.04 ? SkyMath.ApplyRefraction(h) : h;
        }

        private bool ProjectJ2000(Vec3 j2000, out double x, out double y) =>
            view.Project(ToApparentHorizon(j2000), out x, out y);

        private void UpdateTime() {
            RenderTimeUtc = CurrentTimeUtc;
            (double latitude, double longitude, double elevation) site = SiteProvider?.Invoke() ?? (45.0, 0.0, 0.0);
            j2000ToHorizon = SkyMath.J2000ToHorizon(RenderTimeUtc, site.latitude, site.longitude);
            var dateToHorizon = NightPlanner.DateToHorizon(RenderTimeUtc, site.latitude, site.longitude);
            sunHorizon = dateToHorizon.Apply(NightPlanner.SunOfDate(SkyMath.JulianDate(RenderTimeUtc)));
            timeReady = true;
            UpdateBodies(dateToHorizon);
        }

        /// <summary>Base locale (est, nord) en J2000 autour d'une direction.</summary>
        private static void LocalBasis(Vec3 c, out Vec3 east, out Vec3 north) {
            // est = pôle × c, nord = c × est
            var e = new Vec3(-c.Y, c.X, 0);
            if (e.Length < 1e-9) e = new Vec3(0, 1, 0);
            east = e.Normalized();
            north = new Vec3(c.Y * east.Z - c.Z * east.Y, c.Z * east.X - c.X * east.Z, c.X * east.Y - c.Y * east.X);
        }

        #region Rendu

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 2 || h < 2) return;

            UpdateTime();
            view.SetSize(w, h);
            if (trackedBody != null && bodyHz.TryGetValue(trackedBody, out var tb)) view.CenterOn(ApplyRefractionIf(tb));
            else if (trackedJ2000.HasValue) view.CenterOn(ToApparentHorizon(trackedJ2000.Value));
            placedLabels.Clear();

            dc.DrawRectangle(SkyBrush, null, new Rect(0, 0, w, h));

            if ((Display.MilkyWay && !Display.CloudCover) || Display.Atmosphere) DrawSkyLayer(dc, w, h);
            if (Display.Constellations) DrawConstellations(dc, w, h);   // sous les étoiles
            DrawStars(dc, w, h);
            DrawLines(dc, w, h);
            if (Display.AnyDeepSky) DrawDeepSky(dc, w, h); else drawnDsos.Clear();
            if (Display.SolarSystem) DrawSolarSystem(dc, w, h); else drawnBodies.Clear();
            if (Display.CloudCover) DrawCloudLayer(dc, w, h);   // par-dessus les étoiles : les nuages les voilent
            if (Display.Ground) DrawGround(dc, w, h);
            if (Display.Ground && Display.CustomHorizon) DrawLocalHorizon(dc, w, h);
            if (Display.FramePreview && ShowFrame) DrawFramePreview(dc, w, h);   // cache Sky Survey, zoom sur le cadre
            if (Display.CameraShot) DrawCameraShot(dc, w, h);   // sous le cadre rouge
            if (ShowFrame) DrawFrame(dc);
            if (ShowFrame && Display.GuideField) DrawGuideField(dc);
            if (Display.Trajectory) DrawTrajectory(dc, w, h); else trajectoryScreen.Clear();
            if (Display.CardinalPoints) DrawCardinalPoints(dc, w, h);
            if (Display.TelescopeReticle) DrawTelescope(dc, w, h);
            DrawSelection(dc);
            DrawBubble(dc, w, h);
            if (Display.AnyDeepSky && Display.DeepSkyNames) DrawDeepSkyLabels(dc);
            if (Display.Stars && Display.StarNames) DrawStarLabels(dc);
        }

        private void DrawStars(DrawingContext dc, double w, double h) {
            var dpi = VisualTreeHelper.GetDpi(this);
            int pw = Math.Max(1, (int)Math.Round(w * dpi.DpiScaleX));
            int ph = Math.Max(1, (int)Math.Round(h * dpi.DpiScaleY));
            if (starBitmap == null || pw != pixelWidth || ph != pixelHeight) {
                pixelWidth = pw;
                pixelHeight = ph;
                starBitmap = new WriteableBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32, null);
                pixels = new int[pw * ph];
            } else {
                Array.Clear(pixels, 0, pixels.Length);
            }

            double sx = pw / w, sy = ph / h;
            double limit = MagnitudeLimit;
            int n = Display.Stars ? catalog.CountBrighterThan(limit) : 0;
            drawnCount = 0;
            bool hide = Display.Ground && Display.HideBelowHorizon;

            for (int i = 0; i < n; i++) {
                var hz = j2000ToHorizon.Apply(catalog.J2000[i]);
                if (hide && hz.Z < -0.04) continue;               // nettement sous l'horizon
                if (UseRefraction && hz.Z > -0.04) hz = SkyMath.ApplyRefraction(hz);
                if (hide && IsHidden(hz)) continue;               // caché par le sol ou le relief
                if (!view.Project(hz, out double x, out double y)) continue;
                if (x < -10 || y < -10 || x > w + 10 || y > h + 10) continue;

                double rel = limit - catalog.Mag[i];              // 0 = juste visible
                double radius = (0.7 + 0.45 * Math.Pow(Math.Max(0, rel), 0.95)) * dpi.DpiScaleX;
                radius = Math.Min(radius, 7.0 * dpi.DpiScaleX);
                double intensity = Math.Min(1.0, 0.35 + 0.22 * rel);

                StarColor(catalog.ColorIndex[i], out byte r, out byte g, out byte b);
                PlotDisc(x * sx, y * sy, radius, intensity, r, g, b);
                RememberDrawn(i, x, y);
            }

            starBitmap.WritePixels(new Int32Rect(0, 0, pw, ph), pixels, pw * 4, 0);
            dc.DrawImage(starBitmap, new Rect(0, 0, w, h));
        }

        /// <summary>Disque anti-aliasé, mélangé de façon additive (les étoiles proches s'additionnent).</summary>
        private void PlotDisc(double cx, double cy, double radius, double intensity, byte r, byte g, byte b) {
            int x0 = (int)Math.Floor(cx - radius - 1), x1 = (int)Math.Ceiling(cx + radius + 1);
            int y0 = (int)Math.Floor(cy - radius - 1), y1 = (int)Math.Ceiling(cy + radius + 1);
            if (x0 < 0) x0 = 0;
            if (y0 < 0) y0 = 0;
            if (x1 >= pixelWidth) x1 = pixelWidth - 1;
            if (y1 >= pixelHeight) y1 = pixelHeight - 1;

            for (int py = y0; py <= y1; py++) {
                double dy = py + 0.5 - cy;
                int row = py * pixelWidth;
                for (int px = x0; px <= x1; px++) {
                    double dx = px + 0.5 - cx;
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    double cover = radius + 0.5 - d;
                    if (cover <= 0) continue;
                    if (cover > 1) cover = 1;
                    double a = intensity * cover * (1.0 - 0.35 * d / (radius + 0.5));
                    if (a <= 0.004) continue;

                    int old = pixels[row + px];
                    int oa = (old >> 24) & 0xFF, or = (old >> 16) & 0xFF, og = (old >> 8) & 0xFF, ob = old & 0xFF;
                    int na = Math.Min(255, oa + (int)(a * 255));
                    int nr = Math.Min(na, or + (int)(a * r));
                    int ng = Math.Min(na, og + (int)(a * g));
                    int nb = Math.Min(na, ob + (int)(a * b));
                    pixels[row + px] = (na << 24) | (nr << 16) | (ng << 8) | nb;
                }
            }
        }

        private void RememberDrawn(int index, double x, double y) {
            if (drawnCount == drawnIndex.Length) {
                Array.Resize(ref drawnIndex, drawnCount * 2);
                Array.Resize(ref drawnX, drawnCount * 2);
                Array.Resize(ref drawnY, drawnCount * 2);
            }
            drawnIndex[drawnCount] = index;
            drawnX[drawnCount] = (float)x;
            drawnY[drawnCount] = (float)y;
            drawnCount++;
        }

        /// <summary>Couleur d'après l'indice B-V (bleu → blanc → jaune → orange → rouge).</summary>
        private static void StarColor(double bv, out byte r, out byte g, out byte b) {
            double[] k = { -0.4, 0.0, 0.4, 0.8, 1.2, 1.6, 2.0 };
            double[,] c = {
                { 155, 176, 255 }, { 202, 216, 255 }, { 248, 247, 255 }, { 255, 238, 215 },
                { 255, 214, 165 }, { 255, 190, 120 }, { 255, 160, 90 } };
            if (bv <= k[0]) { r = (byte)c[0, 0]; g = (byte)c[0, 1]; b = (byte)c[0, 2]; return; }
            for (int i = 1; i < k.Length; i++) {
                if (bv <= k[i]) {
                    double t = (bv - k[i - 1]) / (k[i] - k[i - 1]);
                    r = (byte)(c[i - 1, 0] + t * (c[i, 0] - c[i - 1, 0]));
                    g = (byte)(c[i - 1, 1] + t * (c[i, 1] - c[i - 1, 1]));
                    b = (byte)(c[i - 1, 2] + t * (c[i, 2] - c[i - 1, 2]));
                    return;
                }
            }
            r = (byte)c[6, 0]; g = (byte)c[6, 1]; b = (byte)c[6, 2];
        }

        /// <summary>Objets du ciel profond : ellipse à la taille et à l'orientation réelles.</summary>
        private void DrawDeepSky(DrawingContext dc, double w, double h) {
            drawnDsos.Clear();
            if (!dsoCatalog.IsLoaded) return;

            double limit = DeepSkyMagnitudeLimit;
            double fov = FovDegrees;
            int maxDrawn = fov > 60 ? 400 : 2500;

            bool hide = Display.Ground && Display.HideBelowHorizon;
            foreach (var d in dsoCatalog.Entries) {
                if (drawnDsos.Count >= maxDrawn) break;
                int family = DsoCatalog.Family(d.Type);
                if (!Display.ShowFamily(family)) continue;

                var hz = j2000ToHorizon.Apply(d.J2000);
                if (hide && hz.Z < -0.04) continue;
                if (UseRefraction && hz.Z > -0.04) hz = SkyMath.ApplyRefraction(hz);
                if (hide && IsHidden(hz)) continue;
                if (!view.Project(hz, out double x, out double y)) continue;

                // Échelle locale de la projection stéréographique (pixels par radian)
                double c = hz.Dot(view.Center);
                double pxPerRad = view.Scale * 2.0 / (1.0 + c);
                double rMaj = double.IsNaN(d.SizeMaxArcsec) ? 0 : d.SizeMaxArcsec / 2.0 * SkyMath.ArcSec * pxPerRad;
                double rMin = double.IsNaN(d.SizeMinArcsec) ? rMaj : d.SizeMinArcsec / 2.0 * SkyMath.ArcSec * pxPerRad;

                if (x < -rMaj - 20 || y < -rMaj - 20 || x > w + rMaj + 20 || y > h + rMaj + 20) continue;

                bool bright = !double.IsNaN(d.Magnitude) && d.Magnitude <= limit;
                // Sans magnitude (nébuleuses obscures, Sharpless, planétaires faibles…) : seulement en champ moyen ou petit
                bool bigAndClose = double.IsNaN(d.Magnitude) && rMaj >= 10 && fov <= (family == 4 ? 20 : 30);
                bool visible = bright || (d.IsMessier && fov <= 150) || bigAndClose;
                if (!visible) continue;
                var pen = DsoPens[family];

                if (rMaj < 3.5) {
                    // trop petit : symbole fixe
                    rMaj = rMin = 3.5;
                }
                rMin = Math.Max(rMin, 1.5);

                double angle = 0;
                if (!double.IsNaN(d.PositionAngleDeg) && rMaj - rMin > 0.5) {
                    angle = ScreenAngleOfPositionAngle(d.J2000, d.PositionAngleDeg, x, y);
                }

                dc.PushTransform(new RotateTransform(angle, x, y));
                dc.DrawEllipse(null, pen, new Point(x, y), rMaj, rMin);
                dc.Pop();

                drawnDsos.Add((d, x, y, rMaj));
            }
        }

        /// <summary>
        /// Angle à l'écran (degrés, sens horaire depuis l'axe x) d'une direction donnée par un angle de position
        /// (du nord vers l'est) autour d'un point du ciel.
        /// </summary>
        private double ScreenAngleOfPositionAngle(Vec3 j2000, double paDeg, double x, double y) {
            LocalBasis(j2000, out var east, out var north);
            double pa = paDeg * SkyMath.Deg;
            const double eps = 1e-3;
            var dir = (Math.Cos(pa) * north + Math.Sin(pa) * east);
            var p = (j2000 + eps * dir).Normalized();
            if (!ProjectJ2000(p, out double px, out double py)) return 0;
            return Math.Atan2(py - y, px - x) / SkyMath.Deg;
        }

        private void DrawDeepSkyLabels(DrawingContext dc) {
            double limit = DeepSkyMagnitudeLimit;
            int max = 80, count = 0;
            foreach (var (d, x, y, r) in drawnDsos) {
                if (count >= max) break;
                if (Selection?.Dso == d) continue;
                bool worth = d.IsMessier || (!double.IsNaN(d.Magnitude) && d.Magnitude <= limit - 1.5) || (FovDegrees <= 30 && r > 15);
                if (!worth) continue;
                var text = MakeText(d.Label, 11, DsoBrushes[DsoCatalog.Family(d.Type)]);
                var rect = new Rect(x + Math.Min(r, 40) * 0.7 + 3, y - text.Height / 2, text.Width, text.Height);
                if (TryPlace(rect)) {
                    dc.DrawText(text, rect.TopLeft);
                    count++;
                }
            }
        }

        private bool TryPlace(Rect rect) {
            foreach (var r in placedLabels) {
                if (r.IntersectsWith(rect)) return false;
            }
            placedLabels.Add(rect);
            return true;
        }

        /// <summary>
        /// Le sol. En projection stéréographique, l'horizon (grand cercle) devient un cercle :
        /// on le calcule à partir de trois points, puis on remplit l'intérieur ou l'extérieur.
        /// </summary>
        private void DrawGround(DrawingContext dc, double w, double h) {
            double az = view.Az;
            if (!view.Project(Vec3.FromSpherical(az, 0), out double ax, out double ay)) return;
            view.Project(Vec3.FromSpherical(az + Math.PI / 2, 0), out double bx, out double by);
            view.Project(Vec3.FromSpherical(az - Math.PI / 2, 0), out double cx, out double cy);

            var screen = new RectangleGeometry(new Rect(-2, -2, w + 4, h + 4));
            Geometry ground;
            Geometry horizonLine;

            double d = 2 * (ax * (by - cy) + bx * (cy - ay) + cx * (ay - by));
            if (Math.Abs(d) < 1e-6) {
                // Horizon presque rectiligne : demi-plan sous la ligne
                var fig = new PathFigure { StartPoint = new Point(bx - 1e5 * (cx - bx), by - 1e5 * (cy - by)), IsClosed = true };
                fig.Segments.Add(new LineSegment(new Point(cx + 1e5 * (cx - bx), cy + 1e5 * (cy - by)), true));
                fig.Segments.Add(new LineSegment(new Point(cx + 1e5 * (cx - bx), 1e6), true));
                fig.Segments.Add(new LineSegment(new Point(bx - 1e5 * (cx - bx), 1e6), true));
                ground = new PathGeometry(new[] { fig });
                horizonLine = new LineGeometry(new Point(bx - 1e5 * (cx - bx), by - 1e5 * (cy - by)), new Point(cx + 1e5 * (cx - bx), cy + 1e5 * (cy - by)));
            } else {
                double a2 = ax * ax + ay * ay, b2 = bx * bx + by * by, c2 = cx * cx + cy * cy;
                double ox = (a2 * (by - cy) + b2 * (cy - ay) + c2 * (ay - by)) / d;
                double oy = (a2 * (cx - bx) + b2 * (ax - cx) + c2 * (bx - ax)) / d;
                double rad = Math.Sqrt((ax - ox) * (ax - ox) + (ay - oy) * (ay - oy));
                var circle = new EllipseGeometry(new Point(ox, oy), rad, rad);
                horizonLine = circle;

                bool nadirInside;
                if (view.Project(new Vec3(0, 0, -1), out double nx, out double ny)) {
                    nadirInside = (nx - ox) * (nx - ox) + (ny - oy) * (ny - oy) < rad * rad;
                } else {
                    nadirInside = false; // nadir à l'infini : le sol est à l'extérieur
                }
                ground = nadirInside ? (Geometry)circle : new CombinedGeometry(GeometryCombineMode.Exclude, screen, circle);
            }

            dc.PushClip(screen);
            dc.DrawGeometry(Display.HideBelowHorizon ? GroundBrush : GroundBrushLight, null, ground);
            dc.DrawGeometry(null, HorizonPen, horizonLine);
            dc.Pop();
        }

        /// <summary>
        /// Cadre caméra au centre de la vue. Calculé sur la sphère (projection gnomonique du capteur),
        /// puis projeté : il reste juste même en grand champ.
        /// </summary>
        private void DrawFrame(DrawingContext dc) {
            if (FrameWidthDeg <= 0 || FrameHeightDeg <= 0) return;
            var c = ViewCenterVectorJ2000();
            LocalBasis(c, out var east, out var north);
            double r = FrameRotationDeg * SkyMath.Deg;
            // haut de l'image = nord tourné vers l'est de la rotation ; droite de l'image = ouest à rotation nulle
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            double tw = Math.Tan(FrameWidthDeg * SkyMath.Deg / 2), th = Math.Tan(FrameHeightDeg * SkyMath.Deg / 2);
            var (totalU, totalV) = MosaicHalfExtent(tw, th);

            // Point du plan tangent (coordonnées gnomoniques absolues) → direction J2000
            Vec3 At(double u, double v) => (c + u * right + v * up).Normalized();

            bool mosaic = MosaicHorizontal > 1 || MosaicVertical > 1;
            var panelPen = mosaic ? MosaicPanelPen : FramePen;
            int id = 1;
            foreach (var (pu, pv) in PanelCenters(tw, th)) {
                DrawRect(dc, At, pu - tw, pv - th, pu + tw, pv + th, panelPen);
                if (mosaic && ProjectJ2000(At(pu, pv), out double nx, out double ny)) {
                    var num = MakeText(id.ToString(), 11, FrameBrush);
                    dc.DrawText(num, new Point(nx - num.Width / 2, ny - num.Height / 2));
                }
                id++;
            }
            if (mosaic) DrawRect(dc, At, -totalU, -totalV, totalU, totalV, FramePen);

            // Repère du haut de l'image : petit triangle au milieu du bord supérieur (de l'ensemble)
            double tri = 0.08 * totalU;
            if (ProjectJ2000(At(-tri, totalV), out double ax, out double ay) &&
                ProjectJ2000(At(tri, totalV), out double bx, out double by) &&
                ProjectJ2000(At(0, totalV + 0.12 * totalV), out double tx, out double ty)) {
                var tg = new StreamGeometry();
                using (var g = tg.Open()) {
                    g.BeginFigure(new Point(ax, ay), true, true);
                    g.LineTo(new Point(tx, ty), true, false);
                    g.LineTo(new Point(bx, by), true, false);
                }
                tg.Freeze();
                dc.DrawGeometry(FrameBrush, null, tg);
            }

            // Libellé : dimensions et rotation, sous le coin inférieur gauche
            if (ProjectJ2000(At(-totalU, -totalV), out double lx, out double ly)) {
                string label = mosaic
                    ? $"Mosaïque {MosaicHorizontal} × {MosaicVertical} ({MosaicOverlap * 100:0} %)   {FormatSize(2 * Math.Atan(totalU) / SkyMath.Deg)} × {FormatSize(2 * Math.Atan(totalV) / SkyMath.Deg)}   {FrameRotationDeg:0.#}°"
                    : $"{FormatSize(FrameWidthDeg)} × {FormatSize(FrameHeightDeg)}   {FrameRotationDeg:0.#}°";
                dc.DrawText(MakeText(label, 11, FrameBrush), new Point(lx, ly + 4));
            }
        }

        private static readonly Brush GuideBrush = Freeze(new SolidColorBrush(Color.FromRgb(90, 160, 255)));
        private static readonly Pen GuidePen = Freeze(new Pen(GuideBrush, 1.6));

        /// <summary>
        /// Champ de la caméra de guidage (cadre bleu), placé par rapport au cadre rouge : même décalage et même écart
        /// d'orientation que lors de la mesure, il suit donc le cadre quand on le déplace ou le tourne.
        /// </summary>
        private void DrawGuideField(DrawingContext dc) {
            var g = Planitario.Services.GuideFieldService.Current;
            if (g == null || g.WidthDeg <= 0 || g.HeightDeg <= 0) return;
            var c = ViewCenterVectorJ2000();
            Planitario.Services.GuideFieldService.Basis(c, FrameRotationDeg, out var right, out var up);
            var gc = (c + g.OffsetU * right + g.OffsetV * up).Normalized();
            double rot = FrameRotationDeg + g.RotationDiffDeg;
            Planitario.Services.GuideFieldService.Basis(gc, rot, out var gr, out var gu);
            double tw = Math.Tan(g.WidthDeg * SkyMath.Deg / 2), th = Math.Tan(g.HeightDeg * SkyMath.Deg / 2);
            Vec3 At(double u, double v) => (gc + u * gr + v * gu).Normalized();
            DrawRect(dc, At, -tw, -th, tw, th, GuidePen);

            // Repère du haut de l'image de guidage
            double tri = 0.08 * tw;
            if (ProjectJ2000(At(-tri, th), out double ax, out double ay) &&
                ProjectJ2000(At(tri, th), out double bx, out double by) &&
                ProjectJ2000(At(0, th * 1.12), out double tx, out double ty)) {
                var tg = new StreamGeometry();
                using (var gg = tg.Open()) {
                    gg.BeginFigure(new Point(ax, ay), true, true);
                    gg.LineTo(new Point(tx, ty), true, false);
                    gg.LineTo(new Point(bx, by), true, false);
                }
                tg.Freeze();
                dc.DrawGeometry(GuideBrush, null, tg);
            }
            if (ProjectJ2000(At(-tw, th), out double lx, out double ly)) {
                var label = MakeText($"Guidage {FormatSize(g.WidthDeg)} × {FormatSize(g.HeightDeg)}   {g.RotationDiffDeg:+0.0;-0.0;0.0}°", 11, GuideBrush);
                dc.DrawText(label, new Point(lx, ly - label.Height - 3));
            }
        }

        private static readonly Pen MosaicPanelPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 255, 110, 110))), 1.0) { DashStyle = Freeze(new DashStyle(new double[] { 4, 2 }, 0)) });

        /// <summary>Rectangle du plan tangent, tracé point par point pour suivre la projection.</summary>
        private void DrawRect(DrawingContext dc, Func<double, double, Vec3> at, double u0, double v0, double u1, double v1, Pen pen) {
            const int steps = 12;
            var fig = new PathFigure { IsClosed = true };
            bool first = true, ok = true;
            void Add(double u, double v) {
                if (!ProjectJ2000(at(u, v), out double x, out double y)) { ok = false; return; }
                if (first) { fig.StartPoint = new Point(x, y); first = false; } else fig.Segments.Add(new LineSegment(new Point(x, y), true));
            }
            for (int i = 0; i < steps; i++) Add(u0 + (u1 - u0) * i / steps, v1);
            for (int i = 0; i < steps; i++) Add(u1, v1 - (v1 - v0) * i / steps);
            for (int i = 0; i < steps; i++) Add(u1 - (u1 - u0) * i / steps, v0);
            for (int i = 0; i < steps; i++) Add(u0, v0 + (v1 - v0) * i / steps);
            if (ok) dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
        }

        // --- Mosaïque (mêmes règles que l'assistant de cadrage de NINA) -------------------------

        public int MosaicHorizontal { get; set; } = 1;
        public int MosaicVertical { get; set; } = 1;
        /// <summary>Recouvrement entre panneaux, fraction 0..0,9 (0,2 = 20 %).</summary>
        public double MosaicOverlap { get; set; } = 0.2;

        /// <summary>
        /// Centres des panneaux dans le plan tangent : de gauche à droite puis de haut en bas,
        /// numérotés comme dans NINA. tw, th = demi-largeur et demi-hauteur d'un panneau (tangentes).
        /// </summary>
        private IEnumerable<(double u, double v)> PanelCenters(double tw, double th) {
            double stepU = 2 * tw * (1 - MosaicOverlap), stepV = 2 * th * (1 - MosaicOverlap);
            for (int j = 0; j < MosaicVertical; j++)
                for (int i = 0; i < MosaicHorizontal; i++)
                    yield return ((i - (MosaicHorizontal - 1) / 2.0) * stepU, -(j - (MosaicVertical - 1) / 2.0) * stepV);
        }

        private (double u, double v) MosaicHalfExtent(double tw, double th) =>
            (tw + (MosaicHorizontal - 1) * tw * (1 - MosaicOverlap), th + (MosaicVertical - 1) * th * (1 - MosaicOverlap));

        /// <summary>Taille totale du cadre (ou de la mosaïque), en degrés.</summary>
        public (double widthDeg, double heightDeg) TotalFrameSize() {
            double tw = Math.Tan(FrameWidthDeg * SkyMath.Deg / 2), th = Math.Tan(FrameHeightDeg * SkyMath.Deg / 2);
            var (u, v) = MosaicHalfExtent(tw, th);
            return (2 * Math.Atan(u) / SkyMath.Deg, 2 * Math.Atan(v) / SkyMath.Deg);
        }




        #region Trajectoire de la nuit

        private static readonly Pen TrajNightPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(230, 120, 200, 255))), 1.8));
        private static readonly Pen TrajTwilightPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(110, 120, 200, 255))), 1.4) { DashStyle = Freeze(new DashStyle(new double[] { 3, 3 }, 0)) });
        private static readonly Brush TrajBrush = Freeze(new SolidColorBrush(Color.FromRgb(150, 210, 255)));
        private static readonly Brush BubbleBrush = Freeze(new SolidColorBrush(Color.FromArgb(230, 20, 28, 45)));
        private static readonly Pen BubblePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(120, 200, 255))), 1));

        private NightWindow night;
        private (double lat, double lon) nightSite;
        private List<TrajectoryPoint> trajectory;
        private SkySelection trajectoryFor;
        private DateTime trajectoryNight;
        private bool trajectoryRefraction;
        private readonly List<(double x, double y, int index)> trajectoryScreen = new List<(double, double, int)>();
        private (Point at, string text)? bubble;

        private DateTime nightBase;

        /// <summary>
        /// Nuit en cours ou à venir par rapport à l'instant affiché (réel ou simulé).
        /// Recalculée au lever du Soleil, si l'heure simulée change de plus de 10 min, ou si le lieu change.
        /// </summary>
        public NightWindow CurrentNight {
            get {
                (double latitude, double longitude, double elevation) site = SiteProvider?.Invoke() ?? (45.0, 0.0, 0.0);
                var now = CurrentTimeUtc;
                if (night == null || now > night.SunriseUtc || Math.Abs((now - nightBase).TotalMinutes) > 10
                    || nightSite != (site.latitude, site.longitude)) {
                    night = NightPlanner.NightAround(now, site.latitude, site.longitude);
                    nightSite = (site.latitude, site.longitude);
                    nightBase = now;
                }
                return night;
            }
        }

        private void EnsureTrajectory() {
            var n = CurrentNight;
            if (trajectory != null && ReferenceEquals(trajectoryFor, Selection) && trajectoryNight == n.SunsetUtc && trajectoryRefraction == UseRefraction) return;
            (double latitude, double longitude, double elevation) site = SiteProvider?.Invoke() ?? (45.0, 0.0, 0.0);
            if (Selection.BodyKey != null) {
                string key = Selection.BodyKey;
                trajectory = NightPlanner.Trajectory((t, m) => SolarSystem.HorizonDirection(SolarSystem.ComputeOne(key, t), m),
                                                     n.SunsetUtc, n.SunriseUtc, site.latitude, site.longitude, UseRefraction, 4);
            } else {
                trajectory = NightPlanner.Trajectory(Selection.J2000, n.SunsetUtc, n.SunriseUtc, site.latitude, site.longitude, UseRefraction);
            }
            trajectoryFor = Selection;
            trajectoryNight = n.SunsetUtc;
            trajectoryRefraction = UseRefraction;
        }

        /// <summary>
        /// Courbe de l'objet sélectionné du coucher au lever du Soleil : trait plein pendant la nuit astronomique,
        /// pointillé pendant les crépuscules, coupée derrière le sol. Repères horaires et passage au méridien.
        /// </summary>
        private void DrawTrajectory(DrawingContext dc, double w, double h) {
            trajectoryScreen.Clear();
            if (Selection == null) return;
            EnsureTrajectory();
            if (trajectory == null || trajectory.Count < 2) return;

            var nightGeo = new StreamGeometry();
            var twilightGeo = new StreamGeometry();
            double limit = 4 * Math.Max(w, h);
            using (var gn = nightGeo.Open())
            using (var gt = twilightGeo.Open()) {
                bool havePrev = false; double px = 0, py = 0;
                for (int i = 0; i < trajectory.Count; i++) {
                    var tp = trajectory[i];
                    bool visible = !IsHidden(tp.Horizon) && view.Project(tp.Horizon, out double x, out double y)
                                   && x > -limit && x < w + limit && y > -limit && y < h + limit;
                    if (!visible) { havePrev = false; continue; }
                    view.Project(tp.Horizon, out x, out y);
                    trajectoryScreen.Add((x, y, i));
                    if (havePrev && Math.Abs(x - px) + Math.Abs(y - py) < Math.Max(w, h)) {
                        var g = tp.SunAltDeg <= NightPlanner.AstroAltDeg ? gn : gt;
                        g.BeginFigure(new Point(px, py), false, false);
                        g.LineTo(new Point(x, y), true, false);
                    }
                    px = x; py = y; havePrev = true;
                }
            }
            nightGeo.Freeze();
            twilightGeo.Freeze();
            dc.DrawGeometry(null, TrajTwilightPen, twilightGeo);
            dc.DrawGeometry(null, TrajNightPen, nightGeo);

            // Repères horaires (heure locale)
            int lastHour = -1;
            foreach (var (x, y, i) in trajectoryScreen) {
                var local = trajectory[i].Utc.ToLocalTime();
                if (lastHour >= 0 && local.Hour != lastHour && x >= 0 && y >= 0 && x <= w && y <= h) {
                    dc.DrawEllipse(TrajBrush, null, new Point(x, y), 2.5, 2.5);
                    var text = MakeText($"{local.Hour}h", 10, TrajBrush);
                    var rect = new Rect(x + 4, y - text.Height - 1, text.Width, text.Height);
                    if (TryPlace(rect)) dc.DrawText(text, rect.TopLeft);
                }
                lastHour = local.Hour;
            }

            // Passage au méridien : altitude maximale de la nuit
            int best = -1; double bestAlt = double.MinValue;
            for (int i = 0; i < trajectory.Count; i++) {
                if (trajectory[i].Horizon.Z > bestAlt) { bestAlt = trajectory[i].Horizon.Z; best = i; }
            }
            if (best > 0 && best < trajectory.Count - 1 && !IsHidden(trajectory[best].Horizon)
                && view.Project(trajectory[best].Horizon, out double mx, out double my) && mx >= 0 && my >= 0 && mx <= w && my <= h) {
                var tri = new StreamGeometry();
                using (var g = tri.Open()) {
                    g.BeginFigure(new Point(mx, my - 5), true, true);
                    g.LineTo(new Point(mx - 5, my + 4), true, false);
                    g.LineTo(new Point(mx + 5, my + 4), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(TrajBrush, null, tri);
                var text = MakeText($"Méridien {trajectory[best].Utc.ToLocalTime():HH'h'mm}", 10, TrajBrush);
                var rect = new Rect(mx + 6, my + 2, text.Width, text.Height);
                if (TryPlace(rect)) dc.DrawText(text, rect.TopLeft);
            }

            if (Display.MeridianFlip && best > 0 && best < trajectory.Count - 1) DrawFlipWindow(dc, w, h, trajectory[best].Utc);
        }

        private static readonly Pen FlipPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(235, 255, 160, 60))), 4.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        private static readonly Brush FlipBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 175, 80)));

        /// <summary>Réglages du retournement au méridien (profil NINA) ; null = valeurs par défaut de NINA.</summary>
        public Func<FlipSettings> FlipProvider { get; set; }

        /// <summary>
        /// Créneau du retournement au méridien sur la trajectoire (trait orange épais) : de la pause avant le méridien
        /// (ou du délai minimal) jusqu'au délai maximal après le méridien, d'après les réglages du profil NINA.
        /// </summary>
        private void DrawFlipWindow(DrawingContext dc, double w, double h, DateTime transitUtc) {
            var flip = FlipProvider?.Invoke() ?? FlipSettings.Default;
            DateTime t0 = flip.StartUtc(transitUtc), t1 = flip.EndUtc(transitUtc);
            var geo = new StreamGeometry();
            Point? first = null, last = null;
            using (var g = geo.Open()) {
                bool havePrev = false; Point prev = default;
                foreach (var (x, y, i) in trajectoryScreen) {
                    var t = trajectory[i].Utc;
                    if (t < t0.AddMinutes(-1) || t > t1.AddMinutes(1)) { havePrev = false; continue; }
                    var p = new Point(x, y);
                    if (havePrev && Math.Abs(p.X - prev.X) + Math.Abs(p.Y - prev.Y) < Math.Max(w, h)) {
                        g.BeginFigure(prev, false, false);
                        g.LineTo(p, true, false);
                    }
                    if (first == null) first = p;
                    last = p; prev = p; havePrev = true;
                }
            }
            geo.Freeze();
            if (first == null) return;
            dc.DrawGeometry(null, FlipPen, geo);
            var at = last.Value;
            if (at.X < 0 || at.Y < 0 || at.X > w || at.Y > h) return;
            var text = MakeText($"Retournement {t0.ToLocalTime():HH'h'mm}–{t1.ToLocalTime():HH'h'mm}", 10, FlipBrush);
            var rect = new Rect(at.X + 6, at.Y + 6, text.Width, text.Height);
            if (TryPlace(rect)) dc.DrawText(text, rect.TopLeft);
        }

        /// <summary>Clic sur la courbe : bulle avec l'heure de passage, l'altitude et l'azimut.</summary>
        private bool TryTrajectoryClick(Point p) {
            if (trajectory == null || trajectoryScreen.Count == 0) return false;
            double bestD = 7; int best = -1;
            for (int k = 0; k < trajectoryScreen.Count; k++) {
                var (x, y, i) = trajectoryScreen[k];
                double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                // entre deux points : distance au segment, pour viser précisément
                if (k > 0 && trajectoryScreen[k - 1].index == i - 1) {
                    var (x0, y0, _) = trajectoryScreen[k - 1];
                    double dx = x - x0, dy = y - y0, len2 = dx * dx + dy * dy;
                    if (len2 > 1e-9) {
                        double u = Math.Max(0, Math.Min(1, ((p.X - x0) * dx + (p.Y - y0) * dy) / len2));
                        double sx = x0 + u * dx, sy = y0 + u * dy;
                        double ds = Math.Sqrt((sx - p.X) * (sx - p.X) + (sy - p.Y) * (sy - p.Y));
                        if (ds < bestD) { bestD = ds; best = u < 0.5 ? i - 1 : i; }
                    }
                }
                if (d < bestD) { bestD = d; best = i; }
            }
            if (best < 0) return false;

            // Instant précis : interpolation entre les deux points encadrants (pas de 2 min)
            var tp = trajectory[best];
            var hz = tp.Horizon;
            double az = Math.Atan2(hz.Y, hz.X); if (az < 0) az += 2 * Math.PI;
            string phase = tp.SunAltDeg <= NightPlanner.AstroAltDeg ? "nuit astronomique"
                         : tp.SunAltDeg <= -12 ? "crépuscule astronomique"
                         : tp.SunAltDeg <= -6 ? "crépuscule nautique" : "crépuscule civil";
            bubble = (p, $"{Selection?.Name}\n{tp.Utc.ToLocalTime():HH'h'mm}  ({phase})\nAlt {hz.Lat / SkyMath.Deg:0.0}°   Az {az / SkyMath.Deg:0.0}°");
            InvalidateVisual();
            return true;
        }

        private void DrawBubble(DrawingContext dc, double w, double h) {
            if (bubble == null) return;
            var (at, text) = bubble.Value;
            var ft = MakeText(text, 12, TrajBrush);
            double bw = ft.Width + 16, bh = ft.Height + 12;
            double x = Math.Min(w - bw - 4, at.X + 12), y = Math.Max(4, at.Y - bh - 8);
            dc.DrawEllipse(null, BubblePen, at, 4, 4);
            dc.DrawRoundedRectangle(BubbleBrush, BubblePen, new Rect(x, y, bw, bh), 4, 4);
            dc.DrawText(ft, new Point(x + 8, y + 6));
        }

        #endregion


        #region Soleil, Lune et planètes

        private List<SolarBody> bodies;
        private readonly Dictionary<string, Vec3> bodyHz = new Dictionary<string, Vec3>();   // direction vue du lieu, avant réfraction
        private readonly List<(string key, double x, double y, double r)> drawnBodies = new List<(string, double, double, double)>();
        private string trackedBody;

        private static readonly Brush SunBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 225, 110)));
        private static readonly Brush MoonLitBrush = Freeze(new SolidColorBrush(Color.FromRgb(238, 236, 222)));
        private static readonly Brush MoonDarkBrush = Freeze(new SolidColorBrush(Color.FromArgb(200, 45, 48, 58)));
        private static readonly Pen MoonRimPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(160, 200, 200, 190))), 0.8));
        private static readonly Brush BodyLabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 215, 140)));

        private static Color PlanetColor(string key) {
            switch (key) {
                case "mercury": return Color.FromRgb(205, 195, 175);
                case "venus": return Color.FromRgb(255, 250, 225);
                case "mars": return Color.FromRgb(255, 140, 90);
                case "jupiter": return Color.FromRgb(240, 220, 180);
                case "saturn": return Color.FromRgb(232, 210, 150);
                case "uranus": return Color.FromRgb(170, 230, 230);
                default: return Color.FromRgb(130, 160, 255);
            }
        }

        /// <summary>Positions à l'instant affiché ; J2000 « vu du lieu » (parallaxe de la Lune comprise).</summary>
        private void UpdateBodies(Mat3 dateToHorizon) {
            try {
                bodies = SolarSystem.Compute(RenderTimeUtc);
                var toJ2000 = j2000ToHorizon.Transpose();
                bodyHz.Clear();
                foreach (var b in bodies) {
                    var hz = SolarSystem.HorizonDirection(b, dateToHorizon);
                    bodyHz[b.Key] = hz;
                    b.J2000 = toJ2000.Apply(hz);
                }
            } catch {
                bodies = null;
            }
        }

        private Vec3 ApplyRefractionIf(Vec3 hz) => UseRefraction && hz.Z > -0.04 ? SkyMath.ApplyRefraction(hz) : hz;

        /// <summary>Position J2000 actuelle de la sélection (elle se déplace pour la Lune et les planètes).</summary>
        public Vec3 SelectionJ2000() {
            if (Selection == null) return default;
            if (Selection.BodyKey != null && bodies != null) {
                var b = bodies.Find(o => o.Key == Selection.BodyKey);
                if (b != null) return b.J2000;
            }
            return Selection.J2000;
        }

        public SolarBody Body(string key) => bodies?.Find(b => b.Key == key);

        /// <summary>Sélectionne un corps du système solaire par sa clé et centre la vue dessus.</summary>
        public bool SelectBody(string key) {
            if (!timeReady) UpdateTime();
            var b = Body(key);
            if (b == null) return false;
            SelectAndCenter(SkySelection.FromBody(b, b.J2000));
            return true;
        }

        /// <summary>Distance angulaire (degrés) entre une direction J2000 et la Lune, et fraction éclairée de la Lune.</summary>
        public (double separationDeg, double illuminated)? MoonDistance(Vec3 j2000) {
            var m = Body("moon");
            if (m == null) return null;
            double sep = Math.Acos(Math.Max(-1, Math.Min(1, m.J2000.Dot(j2000)))) / SkyMath.Deg;
            return (sep, m.Illuminated);
        }

        /// <summary>La Lune est-elle croissante (élongation est) ?</summary>
        public bool MoonWaxing() {
            var m = Body("moon"); var s = Body("sun");
            if (m == null || s == null) return true;
            double d = (m.OfDate.Lon - s.OfDate.Lon) / SkyMath.Deg;
            d = ((d % 360) + 360) % 360;
            return d < 180;
        }

        private void DrawSolarSystem(DrawingContext dc, double w, double h) {
            drawnBodies.Clear();
            if (bodies == null) return;
            bool hide = Display.Ground && Display.HideBelowHorizon;
            foreach (var b in bodies) {
                if (!bodyHz.TryGetValue(b.Key, out var raw)) continue;
                var hz = ApplyRefractionIf(raw);
                if (hide && IsHidden(hz)) continue;
                if (!view.Project(hz, out double x, out double y)) continue;
                double c = hz.Dot(view.Center);
                double pxPerRad = view.Scale * 2.0 / (1.0 + c);
                double rDisk = b.DiameterArcsec / 2 * SkyMath.ArcSec * pxPerRad;
                if (x < -rDisk - 30 || y < -rDisk - 30 || x > w + rDisk + 30 || y > h + rDisk + 30) continue;

                double r;
                if (b.IsSun) {
                    r = Math.Max(7, rDisk);
                    dc.DrawEllipse(SunBrush, null, new Point(x, y), r, r);
                } else if (b.IsMoon) {
                    r = Math.Max(7, rDisk);
                    DrawMoon(dc, x, y, r, raw, b.Illuminated);
                } else {
                    double dot = Math.Max(2.5, Math.Min(6, 2.5 + (1.5 - b.Magnitude) * 0.6));
                    r = Math.Max(dot, rDisk);
                    var brush = new SolidColorBrush(PlanetColor(b.Key)); brush.Freeze();
                    dc.DrawEllipse(brush, null, new Point(x, y), r, r);
                    if (b.Key == "saturn" && rDisk > 3) {
                        // anneaux, simplement esquissés
                        var ringPen = new Pen(brush, Math.Max(1, r * 0.15)); ringPen.Freeze();
                        dc.DrawEllipse(null, ringPen, new Point(x, y), r * 2.2, r * 0.8);
                    }
                }
                drawnBodies.Add((b.Key, x, y, r));

                if (!(Selection?.BodyKey == b.Key)) {
                    var text = MakeText(b.Name, 12, BodyLabelBrush);
                    var rect = new Rect(x + r + 4, y - text.Height / 2, text.Width, text.Height);
                    if (TryPlace(rect)) dc.DrawText(text, rect.TopLeft);
                }
            }
        }

        /// <summary>
        /// Lune avec sa phase : partie éclairée tournée vers le Soleil, terminateur en demi-ellipse.
        /// </summary>
        private void DrawMoon(DrawingContext dc, double x, double y, double r, Vec3 moonHz, double illuminated) {
            // Direction du Soleil à l'écran, vue depuis la Lune
            double angle = 0;
            var tangent = sunHorizon - sunHorizon.Dot(moonHz) * moonHz;
            if (tangent.Length > 1e-9) {
                var p2 = (moonHz + 0.002 * tangent.Normalized()).Normalized();
                if (view.Project(ApplyRefractionIf(p2), out double x2, out double y2)) {
                    view.Project(ApplyRefractionIf(moonHz), out double x1, out double y1);
                    angle = Math.Atan2(y2 - y1, x2 - x1) / SkyMath.Deg;
                }
            }

            var center = new Point(x, y);
            dc.DrawEllipse(MoonDarkBrush, MoonRimPen, center, r, r);

            // Dans un repère où +x pointe vers le Soleil : demi-disque éclairé ± ellipse du terminateur
            var half = new PathGeometry();
            var fig = new PathFigure { StartPoint = new Point(x, y - r), IsClosed = true };
            fig.Segments.Add(new ArcSegment(new Point(x, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true));
            half.Figures.Add(fig);
            double k = Math.Max(0, Math.Min(1, illuminated));
            var term = new EllipseGeometry(center, r * Math.Abs(1 - 2 * k), r);
            Geometry lit = k >= 0.5
                ? new CombinedGeometry(GeometryCombineMode.Union, half, term)
                : new CombinedGeometry(GeometryCombineMode.Exclude, half, term);

            dc.PushTransform(new RotateTransform(angle, x, y));
            dc.DrawGeometry(MoonLitBrush, null, lit);
            dc.Pop();
        }

        #endregion

        #region Voie lactée

        private WriteableBitmap milkyBitmap;
        private int[] milkyPixels = Array.Empty<int>();
        private const int MilkyCell = 5; // une case de calcul tous les 5 pixels, lissée à l'affichage

        /// <summary>Magnitude limite des étoiles selon la hauteur du Soleil.</summary>
        private static double DaylightStarLimit(double sunAlt) {
            if (sunAlt <= -18) return 99;
            if (sunAlt >= 0) return -1.0;                 // plein jour : plus rien (Vénus mise à part)
            // -18° → 6,5 ; -12° → 4,5 ; -6° → 2 ; 0° → -1
            if (sunAlt <= -12) return 4.5 + (-12 - sunAlt) / 6 * 2.0;
            if (sunAlt <= -6) return 2.0 + (-6 - sunAlt) / 6 * 2.5;
            return -1.0 + (-sunAlt) / 6 * 3.0;
        }

        // Couleur du ciel au zénith selon la hauteur du Soleil (interpolée entre ces repères)
        private static readonly (double alt, double r, double g, double b)[] ZenithColors = {
            (-90, 4, 7, 18), (-18, 4, 7, 18), (-12, 8, 14, 34), (-6, 20, 36, 78), (-2, 38, 66, 125),
            (2, 62, 105, 170), (10, 78, 132, 200), (90, 88, 145, 215)
        };

        private static (double r, double g, double b) ZenithColor(double sunAlt) {
            for (int i = 1; i < ZenithColors.Length; i++) {
                if (sunAlt <= ZenithColors[i].alt) {
                    var a = ZenithColors[i - 1]; var c = ZenithColors[i];
                    double t = (sunAlt - a.alt) / (c.alt - a.alt);
                    return (a.r + t * (c.r - a.r), a.g + t * (c.g - a.g), a.b + t * (c.b - a.b));
                }
            }
            var last = ZenithColors[ZenithColors.Length - 1];
            return (last.r, last.g, last.b);
        }

        /// <summary>
        /// Fond du ciel : couleur selon le Soleil (jour, crépuscules, nuit), plus clair vers l'horizon,
        /// lueur chaude du côté du Soleil au crépuscule ; Voie lactée par-dessus quand il fait assez sombre.
        /// Calculé sur une image basse résolution (1 point pour 5 × 5 pixels) agrandie avec lissage.
        /// </summary>
        private void DrawSkyLayer(DrawingContext dc, double w, double h) {
            var mw = MilkyWay.Instance;
            bool milky = Display.MilkyWay && !Display.CloudCover && mw.IsAvailable;
            bool atmo = Display.Atmosphere;
            int bw = Math.Max(2, (int)Math.Ceiling(w / MilkyCell) + 1), bh = Math.Max(2, (int)Math.Ceiling(h / MilkyCell) + 1);
            if (milkyBitmap == null || milkyBitmap.PixelWidth != bw || milkyBitmap.PixelHeight != bh) {
                milkyBitmap = new WriteableBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32, null);
                milkyPixels = new int[bw * bh];
            }
            var toJ2000 = j2000ToHorizon.Transpose();
            double sunAlt = SunAltitudeDeg;

            // Voie lactée : pleinement visible après le crépuscule nautique, effacée avant
            double milkyStrength = 0.42 * Math.Max(0.2, Display.MilkyWayIntensity);
            if (FovDegrees < 10) milkyStrength *= 0.5 + 0.05 * FovDegrees;
            if (atmo) milkyStrength *= Math.Max(0, Math.Min(1, (-sunAlt - 10) / 8));
            milky &= milkyStrength > 0.001;

            var zen = ZenithColor(sunAlt);
            // Lueur du côté du Soleil : forte au coucher et au crépuscule civil, nulle la nuit
            double glow = sunAlt > -12 ? Math.Max(0, 1 - Math.Abs(sunAlt + 1) / 11) : 0;
            var sunDir = sunHorizon;
            bool skyIsNight = !atmo || sunAlt <= -18;

            for (int j = 0; j < bh; j++) {
                for (int i = 0; i < bw; i++) {
                    var hz = view.Unproject(i * MilkyCell, j * MilkyCell);
                    double r = 0, g = 0, b = 0, a = 0;

                    if (atmo && !skyIsNight) {
                        // Plus clair vers l'horizon
                        double alt = Math.Max(0, hz.Z);
                        double horizonBoost = 1 + 0.9 * Math.Pow(1 - alt, 3);
                        r = zen.r * horizonBoost; g = zen.g * horizonBoost; b = zen.b * horizonBoost;
                        if (glow > 0) {
                            double cosAng = hz.X * sunDir.X + hz.Y * sunDir.Y + hz.Z * sunDir.Z;
                            double near = Math.Exp(-(1 - cosAng) * 3.5) * Math.Pow(1 - alt, 2) * glow;
                            r += 190 * near; g += 95 * near; b += 35 * near;
                        }
                        a = 255;
                    }

                    if (milky && hz.Z > -0.05) {
                        var eq = toJ2000.Apply(hz);
                        double v = mw.Sample(eq.Lon, eq.Lat) * milkyStrength;
                        if (v > 0.003) {
                            if (v > 1) v = 1;
                            // mélange additif sur le fond
                            r += v * 190; g += v * 205; b += v * 255;
                            if (a < 255) a = Math.Min(255, a + v * 255);
                        }
                    }

                    int ia = (int)Math.Min(255, a);
                    int ir = (int)Math.Min(ia, r), ig = (int)Math.Min(ia, g), ib = (int)Math.Min(ia, b);
                    milkyPixels[j * bw + i] = (ia << 24) | (ir << 16) | (ig << 8) | ib;
                }
            }
            milkyBitmap.WritePixels(new Int32Rect(0, 0, bw, bh), milkyPixels, bw * 4, 0);
            // L'image couvre (bw - 1) × MilkyCell pixels : chaque point est au coin de sa case
            dc.DrawImage(milkyBitmap, new Rect(-MilkyCell / 2.0, -MilkyCell / 2.0, bw * MilkyCell, bh * MilkyCell));
        }

        private WriteableBitmap cloudBitmap;
        private int[] cloudPixels = Array.Empty<int>();

        /// <summary>
        /// Couverture nuageuse (essai) : opacité par direction, précalculée par CloudCoverService (image infrarouge
        /// Meteosat à l'heure actuelle, ciel simulé d'après la prévision sinon). Même grille basse résolution que la Voie lactée.
        /// </summary>
        private void DrawCloudLayer(DrawingContext dc, double w, double h) {
            (double latitude, double longitude, double elevation) site = SiteProvider?.Invoke() ?? (45.0, 0.0, 0.0);
            // Heure actuelle : image satellite ; autre heure : ciel simulé d'après la prévision de l'heure la plus proche
            var map = Planitario.Services.CloudCoverService.Get(site.latitude, site.longitude, RenderTimeUtc);

            if (map != null) {
                int bw = Math.Max(2, (int)Math.Ceiling(w / MilkyCell) + 1), bh = Math.Max(2, (int)Math.Ceiling(h / MilkyCell) + 1);
                if (cloudBitmap == null || cloudBitmap.PixelWidth != bw || cloudBitmap.PixelHeight != bh) {
                    cloudBitmap = new WriteableBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32, null);
                    cloudPixels = new int[bw * bh];
                }
                for (int j = 0; j < bh; j++) {
                    for (int i = 0; i < bw; i++) {
                        var hz = view.Unproject(i * MilkyCell, j * MilkyCell);
                        int px = 0;
                        if (hz.Z > 0) {
                            double o = map.At(Math.Asin(Math.Min(1, hz.Z)), Math.Atan2(hz.Y, hz.X));
                            if (o > 0.02) {
                                // Nuage gris clair, translucide (prémultiplié)
                                double a = 0.85 * o;
                                int ia = (int)(255 * a);
                                int c = (int)(175 * a), cb = (int)(190 * a);
                                px = (ia << 24) | (c << 16) | (c << 8) | cb;
                            }
                        }
                        cloudPixels[j * bw + i] = px;
                    }
                }
                cloudBitmap.WritePixels(new Int32Rect(0, 0, bw, bh), cloudPixels, bw * 4, 0);
                dc.DrawImage(cloudBitmap, new Rect(-MilkyCell / 2.0, -MilkyCell / 2.0, bw * MilkyCell, bh * MilkyCell));
            }

            // Origine et âge de l'image (ou message d'erreur)
            string text = Planitario.Services.CloudCoverService.Status;
            if (string.IsNullOrEmpty(text) && map != null) text = map.Label;
            if (!string.IsNullOrEmpty(text)) {
                var ft = MakeText(text, 11, CloudTextBrush);
                dc.DrawRectangle(CloudTextBack, null, new Rect(8, h - ft.Height - 14, ft.Width + 10, ft.Height + 6));
                dc.DrawText(ft, new Point(13, h - ft.Height - 11));
            }
        }

        private static readonly Brush CloudTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(210, 215, 225)));
        private static readonly Brush CloudTextBack = Freeze(new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)));

        #endregion

        #region Lignes et horizon local

        /// <summary>
        /// Trace une courbe du ciel échantillonnée. Les segments impossibles à projeter (derrière l'observateur)
        /// ou qui sautent d'un bord à l'autre de l'écran coupent la courbe.
        /// </summary>
        #region Aperçu du cache Sky Survey dans le cadre

        // Dernier aperçu calculé, avec la géométrie pour laquelle il a été calculé : on le dessine toujours
        // à sa propre place, même pendant qu'un nouveau calcul est en cours (déplacement, rotation)
        private BitmapSource framePreview;
        private Vec3 framePreviewCenter;
        private double framePreviewRot, framePreviewW, framePreviewH;
        private string framePreviewKey, framePreviewPending;
        private bool framePreviewBusy;

        /// <summary>Le cadre remplit-il assez la vue (zoom « sur le cadre » ou plus fort) pour montrer l'aperçu ?</summary>
        private bool FramePreviewZoom(out double fw, out double fh) {
            (fw, fh) = TotalFrameSize();
            double size = Math.Max(fw, fh);
            return size > 0 && FovDegrees <= size * 3.5;
        }

        /// <summary>
        /// Image du cache Sky Survey hors ligne de NINA dans le cadre, quand on zoome sur le cadre (même rendu que
        /// l'aperçu de la fenêtre Cadrage). Disparaît quand on dézoome. Calculée en arrière-plan.
        /// </summary>
        private void DrawFramePreview(DrawingContext dc, double w, double h) {
            if (!FramePreviewZoom(out double fw, out double fh)) return;
            var c = ViewCenterVectorJ2000();
            double rot = FrameRotationDeg;
            string key = $"{c.X:0.00000}|{c.Y:0.00000}|{c.Z:0.00000}|{fw:0.0000}|{fh:0.0000}|{rot:0.0}";
            if (key != framePreviewKey && key != framePreviewPending && !framePreviewBusy) StartFramePreview(key, c, fw, fh, rot);

            var img = framePreview;
            if (img == null) return;
            var pc = framePreviewCenter;
            LocalBasis(pc, out var east, out var north);
            double r = framePreviewRot * SkyMath.Deg;
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            double tw = Math.Tan(framePreviewW * SkyMath.Deg / 2), th = Math.Tan(framePreviewH * SkyMath.Deg / 2);
            if (!ProjectJ2000(pc, out double cx, out double cy)) return;
            if (!ProjectJ2000((pc + tw * right).Normalized(), out double rx, out double ry)) return;
            if (!ProjectJ2000((pc + th * up).Normalized(), out double ux, out double uy)) return;
            var m = new Matrix(rx - cx, ry - cy, -(ux - cx), -(uy - cy), cx, cy);
            dc.PushTransform(new MatrixTransform(m));
            dc.DrawImage(img, new Rect(-1, -1, 2, 2));
            dc.Pop();
        }

        private async void StartFramePreview(string key, Vec3 center, double fw, double fh, double rot) {
            framePreviewBusy = true;
            framePreviewPending = key;
            try {
                var res = await System.Threading.Tasks.Task.Run(() => SkyPreview.Render(center, fw, fh, rot, 900, System.Threading.CancellationToken.None));
                framePreview = res?.Image;          // null : pas d'image en cache pour ce champ
                framePreviewCenter = center;
                framePreviewRot = rot;
                framePreviewW = fw;
                framePreviewH = fh;
                framePreviewKey = key;
            } catch (Exception ex) {
                NINA.Core.Utility.Logger.Debug($"Planitario : aperçu du cadre impossible : {ex.Message}");
                framePreviewKey = key;
            } finally {
                framePreviewBusy = false;
                framePreviewPending = null;
                InvalidateVisual();   // si la vue a changé pendant le calcul, un nouveau calcul partira
            }
        }

        #endregion

        #region Prise de vue incrustée

        private static readonly Pen ShotPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 120, 230, 160))), 1.0) { DashStyle = Freeze(new DashStyle(new double[] { 4, 3 }, 0)) });
        private static readonly Brush ShotBrush = Freeze(new SolidColorBrush(Color.FromRgb(130, 235, 170)));
        private static readonly Brush ShotLabelBack = Freeze(new SolidColorBrush(Color.FromArgb(190, 10, 14, 24)));
        private bool shotSubscribed;

        /// <summary>
        /// Dernière image de la caméra (après « Pointer et centrer »), placée et orientée d'après son astrométrie,
        /// sous le cadre rouge, avec l'orientation du capteur et l'écart avec la rotation choisie.
        /// Le champ étant petit, la projection est approchée par une transformation affine autour de son centre.
        /// </summary>
        private void DrawCameraShot(DrawingContext dc, double w, double h) {
            if (!shotSubscribed) {
                shotSubscribed = true;
                CameraShotService.Changed += (s, e) => Dispatcher.BeginInvoke(new Action(InvalidateVisual));
            }
            var shot = CameraShotService.Current;
            if (shot?.Image == null || shot.WidthDeg <= 0 || shot.HeightDeg <= 0) return;

            var c = shot.CenterJ2000;
            LocalBasis(c, out var east, out var north);
            double r = shot.PositionAngleDeg * SkyMath.Deg;
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            if (shot.Flipped) right = -1.0 * right;   // image en miroir : la droite de l'image est vers l'est
            double tw = Math.Tan(shot.WidthDeg * SkyMath.Deg / 2), th = Math.Tan(shot.HeightDeg * SkyMath.Deg / 2);

            if (!ProjectJ2000(c, out double cx, out double cy)) return;
            if (!ProjectJ2000((c + tw * right).Normalized(), out double rx, out double ry)) return;
            if (!ProjectJ2000((c + th * up).Normalized(), out double ux, out double uy)) return;
            double limit = 4 * Math.Max(w, h);
            if (cx < -limit || cy < -limit || cx > w + limit || cy > h + limit) return;
            if (ToApparentHorizon(c).Z < -0.05) return;   // sous l'horizon

            // Rectangle unité (-1..1) de l'image → parallélogramme à l'écran (y de l'image vers le bas = opposé du haut)
            var m = new Matrix(rx - cx, ry - cy, -(ux - cx), -(uy - cy), cx, cy);
            dc.PushTransform(new MatrixTransform(m));
            dc.PushOpacity(0.9);
            dc.DrawImage(shot.Image, new Rect(-1, -1, 2, 2));
            dc.Pop();
            dc.Pop();

            // Contour en pointillé vert et étiquette au coin haut-gauche de la prise de vue
            var corners = new[] { (-1.0, -1.0), (1.0, -1.0), (1.0, 1.0), (-1.0, 1.0) }
                .Select(p => new Point(cx + p.Item1 * (rx - cx) - p.Item2 * (ux - cx), cy + p.Item1 * (ry - cy) - p.Item2 * (uy - cy))).ToArray();
            var outline = new StreamGeometry();
            using (var g = outline.Open()) {
                g.BeginFigure(corners[0], false, true);
                for (int i = 1; i < 4; i++) g.LineTo(corners[i], true, false);
            }
            outline.Freeze();
            dc.DrawGeometry(null, ShotPen, outline);

            string text = shot.FileName != null
                ? $"{shot.FileName} · orientation {shot.PositionAngleDeg:0.0}°" + (Math.Abs(FrameRotationDeg - shot.PositionAngleDeg) > 0.05 ? $" · écart {Diff(shot.PositionAngleDeg, FrameRotationDeg):+0.0;-0.0;0.0}° / cadre" : "")
                : $"Caméra {shot.PositionAngleDeg:0.0}° · écart {shot.DifferenceDeg:+0.0;-0.0;0.0}° / rotation choisie ({shot.TakenLocal:HH'h'mm})";
            var ft = MakeText(text, 11.5, ShotBrush);
            var top = corners.OrderBy(p => p.Y).First();
            var rect = new Rect(Math.Max(2, Math.Min(w - ft.Width - 10, top.X - ft.Width / 2)), Math.Max(2, top.Y - ft.Height - 10), ft.Width + 8, ft.Height + 4);
            dc.DrawRoundedRectangle(ShotLabelBack, null, rect, 3, 3);
            dc.DrawText(ft, new Point(rect.X + 4, rect.Y + 2));
            placedLabels.Add(rect);
        }

        #endregion

        /// <summary>Écart a − b ramené entre -90° et +90°.</summary>
        private static double Diff(double a, double b) {
            double d = ((a - b) % 180 + 180) % 180;
            return d > 90 ? d - 180 : d;
        }

        #region Constellations

        private static readonly Pen ConstellationPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(120, 110, 150, 210))), 1.0));
        private static readonly Brush ConstellationNameBrush = Freeze(new SolidColorBrush(Color.FromArgb(170, 130, 165, 220)));

        // Tracés convertis une fois pour toutes en vecteurs J2000, segments longs subdivisés (tous les 2° au plus)
        private static List<Vec3[]> constellationPaths;
        private static (string name, Vec3 at, int rank)[] constellationLabels;

        private static void EnsureConstellations() {
            if (constellationPaths != null) return;
            var paths = new List<Vec3[]>();
            foreach (var line in ConstellationData.Lines) {
                var pts = new List<Vec3>();
                for (int k = 0; k + 1 < line.Length; k += 2) {
                    var v = Vec3.FromSpherical(line[k] * SkyMath.Deg, line[k + 1] * SkyMath.Deg);
                    if (pts.Count > 0) {
                        var prev = pts[pts.Count - 1];
                        double ang = Math.Acos(Math.Max(-1, Math.Min(1, prev.Dot(v))));
                        int n = (int)Math.Ceiling(ang / (2 * SkyMath.Deg));
                        for (int j = 1; j < n; j++) {
                            double t = (double)j / n;
                            pts.Add(((1 - t) * prev + t * v).Normalized());
                        }
                    }
                    pts.Add(v);
                }
                if (pts.Count >= 2) paths.Add(pts.ToArray());
            }
            constellationLabels = ConstellationData.Names
                .Select(n => (n.Name, Vec3.FromSpherical(n.RaDeg * SkyMath.Deg, n.DecDeg * SkyMath.Deg), n.Rank)).ToArray();
            constellationPaths = paths;
        }

        /// <summary>
        /// Figures des constellations (traits discrets, sous les étoiles) et leurs noms en français.
        /// Ce qui est sous l'horizon est caché par le sol, dessiné ensuite.
        /// </summary>
        private void DrawConstellations(DrawingContext dc, double w, double h) {
            EnsureConstellations();
            double limit = 4 * Math.Max(w, h);
            var geo = new StreamGeometry();
            using (var g = geo.Open()) {
                foreach (var path in constellationPaths) {
                    bool open = false; double px = 0, py = 0;
                    foreach (var v in path) {
                        bool ok = view.Project(ToApparentHorizon(v), out double x, out double y)
                                  && x > -limit && x < w + limit && y > -limit && y < h + limit;
                        if (ok && open && Math.Abs(x - px) + Math.Abs(y - py) > Math.Max(w, h)) ok = false;
                        if (!ok) { open = false; continue; }
                        if (!open) { g.BeginFigure(new Point(x, y), false, false); open = true; }
                        else g.LineTo(new Point(x, y), true, false);
                        px = x; py = y;
                    }
                }
            }
            geo.Freeze();
            dc.DrawGeometry(null, ConstellationPen, geo);

            if (!Display.ConstellationNames) return;
            bool hide = Display.Ground && Display.HideBelowHorizon;
            double size = FovDegrees > 90 ? 11 : 12.5;
            foreach (var (name, at, rank) in constellationLabels) {
                var hz = ToApparentHorizon(at);
                if (hide && IsHidden(hz)) continue;
                if (!view.Project(hz, out double x, out double y) || x < 0 || y < 0 || x > w || y > h) continue;
                var text = MakeText(name.ToUpperInvariant(), size, ConstellationNameBrush);
                var rect = new Rect(x - text.Width / 2, y - text.Height / 2, text.Width, text.Height);
                if (TryPlace(rect)) dc.DrawText(text, rect.TopLeft);
            }
        }

        #endregion

        private void DrawCurve(StreamGeometryContext g, Func<double, Vec3> horizonAt, double t0, double t1, int steps, double w, double h) {
            bool open = false;
            double px = 0, py = 0;
            double limit = 4 * Math.Max(w, h);
            for (int i = 0; i <= steps; i++) {
                double t = t0 + (t1 - t0) * i / steps;
                bool ok = view.Project(horizonAt(t), out double x, out double y)
                          && x > -limit && x < w + limit && y > -limit && y < h + limit;
                if (ok && open && Math.Abs(x - px) + Math.Abs(y - py) > Math.Max(w, h)) ok = false;
                if (!ok) { open = false; continue; }
                if (!open) { g.BeginFigure(new Point(x, y), false, false); open = true; }
                else g.LineTo(new Point(x, y), true, false);
                px = x; py = y;
            }
        }

        private Vec3 J2000ToApparent(double raRad, double decRad) => ToApparentHorizon(Vec3.FromSpherical(raRad, decRad));

        /// <summary>Pas de grille adapté au champ, choisi parmi des valeurs « rondes ».</summary>
        private static double GridStep(double fovDeg, double[] candidates) {
            foreach (var c in candidates) if (fovDeg / c >= 4) return c;
            return candidates[candidates.Length - 1];
        }

        private void DrawLines(DrawingContext dc, double w, double h) {
            double fov = FovDegrees;
            var (ra0, dec0) = ViewCenterJ2000();
            double reach = Math.Min(180, fov * 0.9) * SkyMath.Deg; // rayon utile autour du centre

            if (Display.EquatorialGrid) {
                double raStep = GridStep(fov, new[] { 30, 15, 7.5, 5, 2.5, 1.25, 0.5, 0.25 }) * SkyMath.Deg;
                double decStep = GridStep(fov, new[] { 30, 15, 10, 5, 2, 1, 0.5, 0.25, 0.1 }) * SkyMath.Deg;
                double decMin = Math.Max(-Math.PI / 2, dec0 - reach), decMax = Math.Min(Math.PI / 2, dec0 + reach);
                double raHalf = Math.Max(Math.Abs(decMin), Math.Abs(decMax)) > 85 * SkyMath.Deg
                    ? Math.PI : Math.Min(Math.PI, reach / Math.Cos(Math.Max(Math.Abs(decMin), Math.Abs(decMax))));
                var geo = new StreamGeometry();
                using (var g = geo.Open()) {
                    // méridiens d'ascension droite
                    double raStart = Math.Floor((ra0 - raHalf) / raStep) * raStep;
                    for (double ra = raStart; ra <= ra0 + raHalf + 1e-9; ra += raStep) {
                        double r = ra;
                        DrawCurve(g, t => J2000ToApparent(r, t), Math.Max(decMin, -89.9 * SkyMath.Deg), Math.Min(decMax, 89.9 * SkyMath.Deg), 60, w, h);
                    }
                    // parallèles de déclinaison
                    double decStart = Math.Ceiling(decMin / decStep) * decStep;
                    for (double dec = decStart; dec <= decMax + 1e-9; dec += decStep) {
                        if (Math.Abs(dec) > 89.9 * SkyMath.Deg) continue;
                        double d = dec;
                        DrawCurve(g, t => J2000ToApparent(t, d), ra0 - raHalf, ra0 + raHalf, 90, w, h);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, EqGridPen, geo);

                // graduations le long des lignes qui passent par le centre
                for (double ra = Math.Floor((ra0 - raHalf) / raStep) * raStep; ra <= ra0 + raHalf + 1e-9; ra += raStep) {
                    if (view.Project(J2000ToApparent(ra, dec0), out double x, out double y) && x > 0 && x < w && y > 0 && y < h) {
                        dc.DrawText(MakeText(FormatRaShort(ra, raStep), 10, EqGridPen.Brush), new Point(x + 2, y + 1));
                    }
                }
                for (double dec = Math.Ceiling(decMin / decStep) * decStep; dec <= decMax + 1e-9; dec += decStep) {
                    if (view.Project(J2000ToApparent(ra0, dec), out double x, out double y) && x > 0 && x < w && y > 0 && y < h) {
                        dc.DrawText(MakeText(FormatDecShort(dec, decStep), 10, EqGridPen.Brush), new Point(x + 2, y - 13));
                    }
                }
            }

            if (Display.AltAzGrid) {
                double step = GridStep(fov, new[] { 30, 15, 10, 5, 2, 1, 0.5, 0.25 }) * SkyMath.Deg;
                double az0 = view.Az, alt0 = view.Alt;
                double altMin = Math.Max(-Math.PI / 2, alt0 - reach), altMax = Math.Min(Math.PI / 2, alt0 + reach);
                double azHalf = Math.Max(Math.Abs(altMin), Math.Abs(altMax)) > 85 * SkyMath.Deg
                    ? Math.PI : Math.Min(Math.PI, reach / Math.Cos(Math.Max(Math.Abs(altMin), Math.Abs(altMax))));
                var geo = new StreamGeometry();
                using (var g = geo.Open()) {
                    for (double az = Math.Floor((az0 - azHalf) / step) * step; az <= az0 + azHalf + 1e-9; az += step) {
                        double a = az;
                        DrawCurve(g, t => Vec3.FromSpherical(a, t), Math.Max(altMin, 0), Math.Min(altMax, 89.9 * SkyMath.Deg), 60, w, h);
                    }
                    for (double alt = Math.Ceiling(Math.Max(altMin, 0) / step) * step; alt <= altMax + 1e-9; alt += step) {
                        if (alt > 89.9 * SkyMath.Deg) continue;
                        double a = alt;
                        DrawCurve(g, t => Vec3.FromSpherical(t, a), az0 - azHalf, az0 + azHalf, 90, w, h);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, AltAzGridPen, geo);
            }

            if (Display.Equator) {
                var geo = new StreamGeometry();
                using (var g = geo.Open()) DrawCurve(g, t => J2000ToApparent(t, 0), 0, 2 * Math.PI, 360, w, h);
                geo.Freeze();
                dc.DrawGeometry(null, EquatorPen, geo);
                LabelCurve(dc, t => J2000ToApparent(t, 0), 0, 2 * Math.PI, "Équateur", EquatorPen.Brush, w, h);
            }

            if (Display.Ecliptic) {
                const double eps = 23.4393 * SkyMath.Deg; // obliquité J2000
                Vec3 Ecl(double l) => ToApparentHorizon(new Vec3(Math.Cos(l), Math.Sin(l) * Math.Cos(eps), Math.Sin(l) * Math.Sin(eps)));
                var geo = new StreamGeometry();
                using (var g = geo.Open()) DrawCurve(g, Ecl, 0, 2 * Math.PI, 360, w, h);
                geo.Freeze();
                dc.DrawGeometry(null, EclipticPen, geo);
                LabelCurve(dc, Ecl, 0, 2 * Math.PI, "Écliptique", EclipticPen.Brush, w, h);
            }

            if (Display.Meridian) {
                // grand cercle nord – zénith – sud
                var geo = new StreamGeometry();
                using (var g = geo.Open()) {
                    DrawCurve(g, t => Vec3.FromSpherical(Math.PI, t), 0, Math.PI / 2, 90, w, h);
                    DrawCurve(g, t => Vec3.FromSpherical(0, t), 0, Math.PI / 2, 90, w, h);
                }
                geo.Freeze();
                dc.DrawGeometry(null, MeridianPen, geo);
                LabelCurve(dc, t => Vec3.FromSpherical(Math.PI, t), 0.05, Math.PI / 2, "Méridien", MeridianPen.Brush, w, h);
            }
        }

        /// <summary>Écrit un nom près du premier point visible d'une courbe, à distance des bords.</summary>
        private void LabelCurve(DrawingContext dc, Func<double, Vec3> at, double t0, double t1, string text, Brush brush, double w, double h) {
            const int steps = 120;
            double bestScore = double.MaxValue; Point best = default; bool found = false;
            for (int i = 0; i <= steps; i++) {
                double t = t0 + (t1 - t0) * i / steps;
                if (!view.Project(at(t), out double x, out double y)) continue;
                if (x < 40 || x > w - 100 || y < 20 || y > h - 30) continue;
                // on préfère un point proche du bas-gauche de l'écran, pour ne pas gêner le centre
                double score = Math.Abs(y - h * 0.8) + Math.Abs(x - w * 0.2);
                if (score < bestScore) { bestScore = score; best = new Point(x, y); found = true; }
            }
            if (!found) return;
            var ft = MakeText(text, 11, brush);
            var rect = new Rect(best.X + 4, best.Y - ft.Height - 2, ft.Width, ft.Height);
            if (TryPlace(rect)) dc.DrawText(ft, rect.TopLeft);
        }

        private static string FormatRaShort(double raRad, double stepRad) {
            double hours = ((raRad / SkyMath.Deg / 15.0) % 24 + 24) % 24;
            int hh = (int)Math.Floor(hours + 1e-9);
            int mm = (int)Math.Round((hours - hh) * 60);
            if (mm == 60) { mm = 0; hh = (hh + 1) % 24; }
            return stepRad >= 15 * SkyMath.Deg - 1e-9 ? $"{hh}h" : $"{hh}h{mm:00}";
        }

        private static string FormatDecShort(double decRad, double stepRad) {
            double d = decRad / SkyMath.Deg;
            return stepRad >= SkyMath.Deg - 1e-9 ? $"{d:+0;-0;0}°" : $"{d:+0.##;-0.##;0}°";
        }

        /// <summary>
        /// Relief de l'horizon local : bande entre l'horizon plat et le profil du fichier .hrz, découpée en
        /// petits quadrilatères (un par degré d'azimut), ce qui reste juste quelle que soit l'orientation de la vue.
        /// </summary>
        private void DrawLocalHorizon(DrawingContext dc, double w, double h) {
            if (Horizon == null || !Horizon.HasData) return;
            double limit = 4 * Math.Max(w, h);
            bool InView(double x, double y) => x > -limit && x < w + limit && y > -limit && y < h + limit;

            var band = new StreamGeometry();
            var line = new StreamGeometry();
            using (var g = band.Open()) {
                for (int i = 0; i < 360; i++) {
                    double a0 = i * SkyMath.Deg, a1 = (i + 1) * SkyMath.Deg;
                    double h0 = Math.Max(0, Horizon.AltitudeAt(a0)), h1 = Math.Max(0, Horizon.AltitudeAt(a1));
                    if (h0 <= 0 && h1 <= 0) continue;
                    if (!view.Project(Vec3.FromSpherical(a0, 0), out double x0, out double y0) ||
                        !view.Project(Vec3.FromSpherical(a0, h0), out double x1, out double y1) ||
                        !view.Project(Vec3.FromSpherical(a1, h1), out double x2, out double y2) ||
                        !view.Project(Vec3.FromSpherical(a1, 0), out double x3, out double y3)) continue;
                    if (!InView(x0, y0) || !InView(x1, y1) || !InView(x2, y2) || !InView(x3, y3)) continue;
                    g.BeginFigure(new Point(x0, y0), true, true);
                    g.LineTo(new Point(x1, y1), false, false);
                    g.LineTo(new Point(x2, y2), false, false);
                    g.LineTo(new Point(x3, y3), false, false);
                }
            }
            using (var g = line.Open()) {
                DrawCurve(g, t => Vec3.FromSpherical(t, Math.Max(0, Horizon.AltitudeAt(t))), 0, 2 * Math.PI, 720, w, h);
            }
            band.Freeze();
            line.Freeze();
            dc.DrawGeometry(Display.HideBelowHorizon ? GroundBrush : GroundBrushLight, null, band);
            dc.DrawGeometry(null, LocalHorizonPen, line);
        }

        #endregion

        private static string FormatSize(double deg) => deg >= 1 ? $"{deg:0.00}°" : $"{deg * 60:0.0}'";

        private void DrawCardinalPoints(DrawingContext dc, double w, double h) {
            string[] names = { "N", "NE", "E", "SE", "S", "SO", "O", "NO" };
            for (int i = 0; i < 8; i++) {
                double az = i * 45 * SkyMath.Deg;
                if (!view.Project(Vec3.FromSpherical(az, 0), out double x, out double y)) continue;
                if (x < -20 || x > w + 20 || y < -20 || y > h + 20) continue;
                bool main = i % 2 == 0;
                var text = MakeText(names[i], main ? 18 : 12, CardinalBrush);
                dc.DrawText(text, new Point(x - text.Width / 2, y + 4));
            }
        }

        private void DrawStarLabels(DrawingContext dc) {
            double limit = MagnitudeLimit;
            int max = 120, count = 0;
            for (int k = 0; k < drawnCount && count < max; k++) {
                int i = drawnIndex[k];
                if (catalog.Mag[i] > limit - 2.5) break;
                if (Selection?.Kind == SkySelectionKind.Star && Selection.StarIndex == i) continue;
                string name = !string.IsNullOrEmpty(catalog.ProperName[i]) ? catalog.ProperName[i]
                            : (FovDegrees < 40 ? catalog.Designation[i] : null);
                if (string.IsNullOrEmpty(name)) continue;
                var text = MakeText(name, 11, StarLabelBrush);
                var rect = new Rect(drawnX[k] + 6, drawnY[k] - text.Height / 2, text.Width, text.Height);
                if (TryPlace(rect)) {
                    dc.DrawText(text, rect.TopLeft);
                    count++;
                }
            }
        }

        private static readonly Pen TelescopePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(80, 230, 120))), 1.6));

        /// <summary>Réticule du télescope : cercle et croix ; une flèche au bord si hors de la vue.</summary>
        private void DrawTelescope(DrawingContext dc, double w, double h) {
            if (!telescopeJ2000.HasValue) return;
            var brush = TelescopePen.Brush;
            if (ProjectJ2000(telescopeJ2000.Value, out double x, out double y) && x >= 0 && y >= 0 && x <= w && y <= h) {
                const double r = 14, g = 6;
                dc.DrawEllipse(null, TelescopePen, new Point(x, y), r, r);
                dc.DrawLine(TelescopePen, new Point(x - r - g, y), new Point(x - r + g, y));
                dc.DrawLine(TelescopePen, new Point(x + r - g, y), new Point(x + r + g, y));
                dc.DrawLine(TelescopePen, new Point(x, y - r - g), new Point(x, y - r + g));
                dc.DrawLine(TelescopePen, new Point(x, y + r - g), new Point(x, y + r + g));
                var text = MakeText(TelescopeLabel, 11, brush);
                var rect = new Rect(x + r + 6, y + 4, text.Width, text.Height);
                placedLabels.Add(rect);
                dc.DrawText(text, rect.TopLeft);
            } else {
                // Hors champ : flèche sur le bord, dans la direction du télescope
                var hz = ToApparentHorizon(telescopeJ2000.Value);
                double c = hz.Dot(view.Center);
                Vec3 dir = c > -0.95 ? hz : (-1.0 * hz);
                if (!view.Project(dir, out double px, out double py)) return;
                double dx = px - w / 2, dy = py - h / 2;
                if (c <= -0.95) { dx = -dx; dy = -dy; }
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-6) return;
                dx /= len; dy /= len;
                double t = Math.Min((w / 2 - 20) / Math.Max(1e-6, Math.Abs(dx)), (h / 2 - 20) / Math.Max(1e-6, Math.Abs(dy)));
                double ex = w / 2 + dx * t, ey = h / 2 + dy * t;
                var tri = new StreamGeometry();
                using (var gg = tri.Open()) {
                    gg.BeginFigure(new Point(ex + dx * 12, ey + dy * 12), true, true);
                    gg.LineTo(new Point(ex - dy * 7, ey + dx * 7), true, false);
                    gg.LineTo(new Point(ex + dy * 7, ey - dx * 7), true, false);
                }
                tri.Freeze();
                dc.DrawGeometry(brush, null, tri);
                var text = MakeText(TelescopeLabel, 11, brush);
                dc.DrawText(text, new Point(Math.Max(2, Math.Min(w - text.Width - 2, ex - dx * 20 - text.Width / 2)), Math.Max(2, Math.Min(h - text.Height - 2, ey - dy * 20 - text.Height / 2))));
            }
        }

        private void DrawSelection(DrawingContext dc) {
            if (Selection == null) return;
            if (!ProjectJ2000(SelectionJ2000(), out double x, out double y)) return;
            double radius = 9;
            if (Selection.Dso != null) {
                foreach (var (d, _, _, r) in drawnDsos) {
                    if (d == Selection.Dso) { radius = Math.Max(9, Math.Min(r + 4, 400)); break; }
                }
            }
            dc.DrawEllipse(null, SelectionPen, new Point(x, y), radius, radius);
            var text = MakeText(Selection.Name, 13, SelectionPen.Brush);
            var rect = new Rect(x + radius * 0.7 + 4, y - radius * 0.7 - text.Height, text.Width, text.Height);
            placedLabels.Add(rect);
            dc.DrawText(text, rect.TopLeft);
        }

        private FormattedText MakeText(string s, double size, Brush brush) {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFont, size, brush,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        #endregion

        #region Souris

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonDown(e);
            Focus();
            var p = e.GetPosition(this);
            if (e.ClickCount == 2) {
                // double-clic : sélectionner et centrer
                SelectAt(p);
                CenterOnSelection();
                e.Handled = true;
                return;
            }
            mouseDown = lastMouse = p;
            dragging = false;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            var p = e.GetPosition(this);
            if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) {
                if (!dragging && (p - mouseDown).Length > 4) dragging = true;
                if (dragging) {
                    trackedJ2000 = null; // déplacement manuel : on arrête le suivi
                    trackedBody = null;
                    view.Drag(lastMouse.X, lastMouse.Y, p.X, p.Y);
                    lastMouse = p;
                    InvalidateVisual();
                    ViewChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            ReportCursor(p);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonUp(e);
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (!dragging && e.ClickCount == 1) {
                var p = e.GetPosition(this);
                bubble = null;
                if (!(Display.Trajectory && TryTrajectoryClick(p))) SelectAt(p);
                InvalidateVisual();
            }
            dragging = false;
            e.Handled = true;
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) {
            base.OnMouseRightButtonUp(e);
            ContextRequested?.Invoke(this, e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e) {
            base.OnMouseWheel(e);
            var p = e.GetPosition(this);
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) {
                // Ctrl + molette : rotation du cadre (Maj = pas de 10°)
                double step = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? 10 : 1;
                FrameRotationDeg += Math.Sign(e.Delta) * step;
                FrameRotationChanged?.Invoke(this, EventArgs.Empty);
            } else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) {
                // Maj + molette : zoom vers le curseur
                trackedJ2000 = null;
                trackedBody = null;
                view.ZoomAt(Math.Pow(0.85, e.Delta / 120.0), p.X, p.Y);
                InvalidateVisual();
                ViewChanged?.Invoke(this, EventArgs.Empty);
            } else {
                // Molette : zoom autour du centre, pour que l'objet reste dans le cadre caméra
                view.Fov = view.Fov * Math.Pow(0.85, e.Delta / 120.0);
                // Ciel entier : la vue part vers le zénith, le suivi d'un objet la ramènerait sinon
                if (view.Fov > 170 * SkyMath.Deg) { trackedJ2000 = null; trackedBody = null; }
                InvalidateVisual();
                ViewChanged?.Invoke(this, EventArgs.Empty);
            }
            ReportCursor(p);
            e.Handled = true;
        }

        /// <summary>Étoile ou objet du ciel profond le plus proche d'un point de l'écran, ou null.</summary>
        public SkySelection HitTest(Point p) {
            const double maxDist = 12;
            SkySelection best = null;
            double bestScore = double.MaxValue;

            for (int k = 0; k < drawnCount; k++) {
                double dx = drawnX[k] - p.X, dy = drawnY[k] - p.Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d > maxDist) continue;
                // à distance égale, on préfère l'étoile la plus brillante
                double score = d + 0.3 * catalog.Mag[drawnIndex[k]];
                if (score < bestScore) { bestScore = score; best = SkySelection.FromStar(catalog, drawnIndex[k]); }
            }

            foreach (var (key, x, y, r) in drawnBodies) {
                double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                if (d > Math.Max(maxDist, r + 3)) continue;
                double score = d - 6; // prioritaire : la Lune et les planètes passent devant les étoiles voisines
                if (score < bestScore && bodies != null) {
                    var b = bodies.Find(o => o.Key == key);
                    if (b != null) { bestScore = score; best = SkySelection.FromBody(b, b.J2000); }
                }
            }

            foreach (var (dso, x, y, r) in drawnDsos) {
                double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                double reach = Math.Max(maxDist, r);
                if (d > reach) continue;
                // un objet étendu se sélectionne en cliquant dedans ; le plus petit qui contient le clic gagne
                double score = d < maxDist ? d - 3 : 4 + r * 0.05;
                if (score < bestScore) { bestScore = score; best = SkySelection.FromDso(dso); }
            }
            return best;
        }

        private void SelectAt(Point p) {
            var best = HitTest(p);
            if (best == null) return;
            Selection = best;
            bubble = null;
            InvalidateVisual();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Coordonnées J2000 (radians) du point du ciel sous un point de l'écran.</summary>
        public (double ra, double dec) PointToJ2000(Point p) {
            if (!timeReady) UpdateTime();
            var hz = view.Unproject(p.X, p.Y);
            var trueHz = UseRefraction ? SkyMath.RemoveRefraction(hz) : hz;
            var eq = j2000ToHorizon.Transpose().Apply(trueHz);
            return (eq.Lon, eq.Lat);
        }

        /// <summary>Le point de l'écran est-il à l'intérieur du cadre caméra ?</summary>
        public bool IsInsideFrame(Point p) {
            if (!ShowFrame || FrameWidthDeg <= 0 || FrameHeightDeg <= 0) return false;
            var (ra, dec) = PointToJ2000(p);
            var q = Vec3.FromSpherical(ra, dec);
            var c = ViewCenterVectorJ2000();
            double cosd = q.Dot(c);
            if (cosd <= 0) return false;
            LocalBasis(c, out var east, out var north);
            double r = FrameRotationDeg * SkyMath.Deg;
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            // coordonnées gnomoniques dans le plan du capteur
            double u = q.Dot(right) / cosd, v = q.Dot(up) / cosd;
            var (eu, ev) = MosaicHalfExtent(Math.Tan(FrameWidthDeg * SkyMath.Deg / 2), Math.Tan(FrameHeightDeg * SkyMath.Deg / 2));
            return Math.Abs(u) <= eu && Math.Abs(v) <= ev;
        }

        private void ReportCursor(Point p) {
            if (CursorInfoChanged == null || !timeReady) return;
            var hz = view.Unproject(p.X, p.Y);
            double az = Math.Atan2(hz.Y, hz.X);
            if (az < 0) az += 2 * Math.PI;
            var trueHz = UseRefraction ? SkyMath.RemoveRefraction(hz) : hz;
            var eq = j2000ToHorizon.Transpose().Apply(trueHz);
            CursorInfoChanged.Invoke(this,
                $"AD {SkyMath.FormatRa(eq.Lon)}  Déc {SkyMath.FormatDms(eq.Lat)}   " +
                $"Az {SkyMath.FormatDms(az, false)}  Alt {SkyMath.FormatDms(hz.Lat)}");
        }

        #endregion
    }
}
