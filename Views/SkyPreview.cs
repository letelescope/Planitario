using NINA.Core.Utility;
using Planitario.Core;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Planitario.Views {

    /// <summary>Résultat d'un aperçu : image du champ et part du champ couverte par le cache.</summary>
    public sealed class SkyPreviewResult {
        public BitmapSource Image;
        public double Coverage;          // 0..1
        public int ImagesUsed;
        public string Message;           // explication quand il n'y a rien à montrer
    }

    /// <summary>
    /// Aperçu d'un champ à partir du cache hors ligne de NINA (« Sky Survey cache » de l'assistant de cadrage :
    /// CacheInfo.xml + images JPEG). Lecture seule : le cache n'est jamais modifié.
    /// Chaque pixel de l'aperçu est un point du champ de la caméra (rotation comprise) ; on va le chercher dans
    /// l'image du cache la plus détaillée qui le contient.
    /// </summary>
    public static class SkyPreview {

        private sealed class CacheEntry {
            public string Path;
            public Vec3 Center, East, North;
            public double FovWRad, FovHRad, RotationDeg;
        }

        private sealed class Decoded {
            public int[] Pixels; public int Width, Height;
        }

        private static readonly object cacheLock = new object();
        private static string indexPath;
        private static DateTime indexTime;
        private static List<CacheEntry> index = new List<CacheEntry>();
        private static readonly LinkedList<(string key, Decoded img)> decoded = new LinkedList<(string, Decoded)>();
        private const int MaxDecoded = 3;   // mémoire limitée (mini-PC)

        /// <summary>Dossier du cache, tel que réglé dans NINA (Options > Général > Cache Sky Survey).</summary>
        public static string CacheDirectory {
            get {
                try { return PlanitarioPlugin.Current?.Profile?.ActiveProfile?.ApplicationSettings?.SkySurveyCacheDirectory; } catch { return null; }
            }
        }

        /// <summary>
        /// Calcule l'aperçu (à appeler hors du fil de l'interface).
        /// center : centre du champ (J2000) ; fieldW/H : taille en degrés ; rotationDeg : rotation du cadre (convention NINA).
        /// </summary>
        public static SkyPreviewResult Render(Vec3 center, double fieldWDeg, double fieldHDeg, double rotationDeg, int longSide, CancellationToken token) {
            var result = new SkyPreviewResult();
            string dir = CacheDirectory;
            if (string.IsNullOrEmpty(dir) || !File.Exists(System.IO.Path.Combine(dir, "CacheInfo.xml"))) {
                result.Message = "Pas de cache Sky Survey hors ligne (Options > Général de NINA).";
                return result;
            }
            List<CacheEntry> entries;
            try { entries = LoadIndex(dir); } catch (Exception ex) {
                result.Message = $"Cache Sky Survey illisible : {ex.Message}";
                return result;
            }

            // Taille de l'aperçu : même proportions que le champ
            int pw, ph;
            if (fieldWDeg >= fieldHDeg) { pw = longSide; ph = Math.Max(16, (int)Math.Round(longSide * fieldHDeg / fieldWDeg)); }
            else { ph = longSide; pw = Math.Max(16, (int)Math.Round(longSide * fieldWDeg / fieldHDeg)); }

            // Repère du champ, comme le cadre de la carte : haut = nord tourné vers l'est, droite = ouest à rotation nulle
            var c = center.Normalized();
            Basis(c, out var east, out var north);
            double r = rotationDeg * SkyMath.Deg;
            var up = Math.Cos(r) * north + Math.Sin(r) * east;
            var right = Math.Sin(r) * north - Math.Cos(r) * east;
            double tw = Math.Tan(fieldWDeg * SkyMath.Deg / 2), th = Math.Tan(fieldHDeg * SkyMath.Deg / 2);
            double fieldRadius = Math.Atan(Math.Sqrt(tw * tw + th * th));
            double previewScale = 2 * tw / pw;   // radians par pixel de l'aperçu

            // Images utiles : qui recoupent le champ, de la plus détaillée (plus petit champ) à la plus large
            var candidates = entries
                .Where(e => {
                    double dist = Math.Acos(Math.Max(-1, Math.Min(1, e.Center.Dot(c))));
                    double radius = Math.Sqrt(e.FovWRad * e.FovWRad + e.FovHRad * e.FovHRad) / 2;
                    return dist < radius + fieldRadius;
                })
                .OrderBy(e => e.FovWRad)
                .Take(6)
                .ToList();
            if (candidates.Count == 0) {
                result.Message = "Aucune image du cache Sky Survey ne couvre ce champ.";
                return result;
            }

            // Décodage à une résolution proche de celle de l'aperçu (×1,5), pour limiter la mémoire
            var images = new List<(CacheEntry e, Decoded img)>();
            foreach (var e in candidates) {
                token.ThrowIfCancellationRequested();
                int wanted = (int)Math.Ceiling(e.FovWRad / previewScale * 1.5);
                var img = Decode(e.Path, Math.Max(64, Math.Min(4000, wanted)));
                if (img != null) images.Add((e, img));
            }
            if (images.Count == 0) {
                result.Message = "Images du cache Sky Survey introuvables.";
                return result;
            }

            var pixels = new int[pw * ph];
            int covered = 0;
            var used = new HashSet<CacheEntry>();
            for (int j = 0; j < ph; j++) {
                if ((j & 15) == 0) token.ThrowIfCancellationRequested();
                double v = (1 - 2 * (j + 0.5) / ph) * th;
                for (int i = 0; i < pw; i++) {
                    double u = (2 * (i + 0.5) / pw - 1) * tw;
                    var d = (c + u * right + v * up).Normalized();
                    foreach (var (e, img) in images) {
                        if (Sample(e, img, d, out int argb)) {
                            pixels[j * pw + i] = argb;
                            covered++;
                            used.Add(e);
                            break;
                        }
                    }
                }
            }

            var bmp = BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, pixels, pw * 4);
            bmp.Freeze();
            result.Image = bmp;
            result.Coverage = (double)covered / (pw * ph);
            result.ImagesUsed = used.Count;
            if (covered == 0) result.Message = "Aucune image du cache Sky Survey ne couvre ce champ.";
            return result;
        }

        /// <summary>Couleur du point d (J2000) dans une image du cache, si l'image le contient.</summary>
        private static bool Sample(CacheEntry e, Decoded img, Vec3 d, out int argb) {
            argb = 0;
            double dc = d.Dot(e.Center);
            if (dc <= 0) return false;
            double xi = d.Dot(e.East) / dc, eta = d.Dot(e.North) / dc;     // projection gnomonique
            // Image orientée nord en haut, est à gauche, puis tournée de « Rotation » (sens horaire, comme NINA l'affiche)
            double sx = -xi / (e.FovWRad / img.Width), sy = -eta / (e.FovHRad / img.Height);
            double rho = e.RotationDeg * SkyMath.Deg, cr = Math.Cos(rho), sr = Math.Sin(rho);
            double px = img.Width / 2.0 + cr * sx + sr * sy;
            double py = img.Height / 2.0 - sr * sx + cr * sy;
            int x = (int)px, y = (int)py;
            if (px < 0 || py < 0 || x >= img.Width || y >= img.Height) return false;
            argb = img.Pixels[y * img.Width + x] | unchecked((int)0xFF000000);
            return true;
        }

        private static void Basis(Vec3 c, out Vec3 east, out Vec3 north) {
            double n = Math.Sqrt(c.X * c.X + c.Y * c.Y);
            east = n < 1e-9 ? new Vec3(0, 1, 0) : new Vec3(-c.Y / n, c.X / n, 0);
            north = new Vec3(c.Y * east.Z - c.Z * east.Y, c.Z * east.X - c.X * east.Z, c.X * east.Y - c.Y * east.X);
        }

        /// <summary>Lit CacheInfo.xml (relu seulement s'il a changé).</summary>
        private static List<CacheEntry> LoadIndex(string dir) {
            lock (cacheLock) {
                string path = System.IO.Path.Combine(dir, "CacheInfo.xml");
                var time = File.GetLastWriteTimeUtc(path);
                if (path == indexPath && time == indexTime) return index;

                var list = new List<CacheEntry>();
                var xml = XElement.Load(path);
                foreach (var el in xml.Elements("Image")) {
                    try {
                        double D(string name) => double.Parse(el.Attribute(name)?.Value ?? "0", CultureInfo.InvariantCulture);
                        string file = el.Attribute("FileName")?.Value;
                        if (string.IsNullOrEmpty(file)) continue;
                        string full = System.IO.Path.Combine(dir, file);
                        if (!File.Exists(full)) continue;
                        double raH = D("RA"), dec = D("Dec"), fovW = D("FoVW"), fovH = D("FoVH");   // heures, degrés, minutes d'arc
                        if (fovW <= 0 || fovH <= 0) continue;
                        var center = Vec3.FromSpherical(raH * 15 * SkyMath.Deg, dec * SkyMath.Deg);
                        Basis(center, out var east, out var north);
                        list.Add(new CacheEntry {
                            Path = full, Center = center, East = east, North = north,
                            FovWRad = fovW / 60 * SkyMath.Deg, FovHRad = fovH / 60 * SkyMath.Deg,
                            RotationDeg = D("Rotation")
                        });
                    } catch {
                        // entrée incomplète : ignorée
                    }
                }
                index = list;
                indexPath = path;
                indexTime = time;
                Logger.Debug($"Planitario : cache Sky Survey, {list.Count} image(s) dans {dir}");
                return index;
            }
        }

        /// <summary>Décode une image du cache à la largeur voulue (garde les 3 dernières en mémoire).</summary>
        private static Decoded Decode(string path, int width) {
            // largeur arrondie à la puissance de 2 au-dessus : moins de décodages quand l'aperçu change un peu
            int w = 64; while (w < width) w *= 2;
            string key = path + "|" + w;
            lock (cacheLock) {
                var node = decoded.FirstOrDefault(n => n.key == key);
                if (node.img != null) return node.img;
            }
            try {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri(path, UriKind.Absolute);
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelWidth = w;
                bi.EndInit();
                bi.Freeze();
                var conv = new FormatConvertedBitmap(bi, PixelFormats.Bgra32, null, 0);
                var img = new Decoded { Width = conv.PixelWidth, Height = conv.PixelHeight };
                img.Pixels = new int[img.Width * img.Height];
                conv.CopyPixels(img.Pixels, img.Width * 4, 0);
                lock (cacheLock) {
                    decoded.AddFirst((key, img));
                    while (decoded.Count > MaxDecoded) decoded.RemoveLast();
                }
                return img;
            } catch (Exception ex) {
                Logger.Debug($"Planitario : image du cache illisible {path} : {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>Affiche l'aperçu (ajusté sans déformation) avec un repère nord / est.</summary>
    public sealed class SkyPreviewView : FrameworkElement {

        private static readonly Brush Back = Freeze(new SolidColorBrush(Color.FromRgb(8, 10, 18)));
        private static readonly Pen FramePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 80, 80))), 1.2));
        private static readonly Pen CompassPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(220, 255, 210, 80))), 1.4));
        private static readonly Brush CompassBrush = Freeze(new SolidColorBrush(Color.FromArgb(230, 255, 210, 80)));
        private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(170, 180, 200)));
        private static readonly Typeface UiFont = new Typeface("Segoe UI");

        private BitmapSource image;
        private double aspect = 1.5, rotationDeg;
        private string message = "Sélectionne un objet pour voir son aperçu.";

        public void Set(BitmapSource img, double fieldAspect, double rotation, string msg) {
            image = img; aspect = fieldAspect > 0 ? fieldAspect : 1.5; rotationDeg = rotation; message = msg;
            if (!dragging) offset = new Vector();   // nouvelle image : le décalage du glissé est absorbé
            InvalidateVisual();
        }

        #region Glisser pour déplacer le champ

        /// <summary>
        /// Déplacement du contenu pendant un glissé, en fraction du champ (x vers la droite, y vers le bas) ;
        /// Final = bouton relâché.
        /// </summary>
        public event EventHandler<(double fx, double fy, bool final)> PanChanged;

        private bool dragging;
        private Point dragStart;
        private Vector offset;
        private Rect lastRect;

        public SkyPreviewView() {
            Cursor = Cursors.SizeAll;
            ToolTip = "Glisser avec le bouton gauche pour déplacer le champ";
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonDown(e);
            if (lastRect.Width < 4) return;
            dragging = true;
            dragStart = e.GetPosition(this);
            offset = new Vector();
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (!dragging) return;
            offset = e.GetPosition(this) - dragStart;
            InvalidateVisual();
            PanChanged?.Invoke(this, (offset.X / lastRect.Width, offset.Y / lastRect.Height, false));
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) {
            base.OnMouseLeftButtonUp(e);
            EndDrag(true);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) {
            base.OnLostMouseCapture(e);
            EndDrag(true);
        }

        private void EndDrag(bool commit) {
            if (!dragging) return;
            dragging = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            // l'image décalée reste affichée jusqu'à l'arrivée de l'aperçu recalculé
            if (commit && (Math.Abs(offset.X) > 1 || Math.Abs(offset.Y) > 1)) {
                PanChanged?.Invoke(this, (offset.X / lastRect.Width, offset.Y / lastRect.Height, true));
            } else {
                offset = new Vector();
                InvalidateVisual();
            }
        }

        #endregion

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            if (w < 4 || h < 4) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            // Rectangle du champ, centré, aux proportions du capteur
            double fw = w - 8, fh = fw / aspect;
            if (fh > h - 8) { fh = h - 8; fw = fh * aspect; }
            var rect = new Rect((w - fw) / 2, (h - fh) / 2, fw, fh);
            lastRect = rect;
            dc.DrawRectangle(Back, null, rect);
            if (image != null) {
                RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
                dc.PushClip(new RectangleGeometry(rect));
                dc.DrawImage(image, new Rect(rect.TopLeft + offset, rect.Size));
                dc.Pop();
            }
            dc.DrawRectangle(null, FramePen, rect);

            if (!string.IsNullOrEmpty(message)) {
                var ft = Make(message, 12, TextBrush);
                ft.MaxTextWidth = Math.Max(20, rect.Width - 20);
                ft.TextAlignment = TextAlignment.Center;
                dc.DrawText(ft, new Point(rect.Left + 10, rect.Top + rect.Height / 2 - ft.Height / 2));
            }

            // Repère : nord et est dans le champ (haut = nord tourné vers l'est de la rotation)
            double r = rotationDeg * SkyMath.Deg, len = Math.Min(28, rect.Height / 5);
            var o = new Point(rect.Right - len - 14, rect.Bottom - len - 14);
            var n = new Vector(Math.Sin(r), -Math.Cos(r));
            var e = new Vector(-Math.Cos(r), -Math.Sin(r));
            Arrow(dc, o, n, len, "N");
            Arrow(dc, o, e, len * 0.75, "E");
        }

        private void Arrow(DrawingContext dc, Point o, Vector dir, double len, string label) {
            var tip = o + dir * len;
            dc.DrawLine(CompassPen, o, tip);
            var ft = Make(label, 11, CompassBrush);
            var at = o + dir * (len + 8);
            dc.DrawText(ft, new Point(at.X - ft.Width / 2, at.Y - ft.Height / 2));
        }

        private FormattedText Make(string s, double size, Brush brush) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFont, size, brush,
                              VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
