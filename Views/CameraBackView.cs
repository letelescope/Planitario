using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Planitario.Views {

    /// <summary>
    /// Arrière de la caméra vu par l'utilisateur (caméra montée sur le télescope, on regarde vers le ciel) :
    /// le capteur est dessiné dans son orientation actuelle, le cadre voulu en pointillés vert, et une flèche
    /// courbe indique dans quel sens tourner la caméra et de combien.
    /// </summary>
    public sealed class CameraBackView : FrameworkElement {

        private static readonly Typeface UiFont = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Brush BodyBrush = Frozen(new RadialGradientBrush(Color.FromRgb(70, 76, 88), Color.FromRgb(36, 40, 48)));
        private static readonly Pen RimPen = FrozenPen(Color.FromRgb(120, 128, 142), 3);
        private static readonly Brush ScrewBrush = Frozen(new SolidColorBrush(Color.FromRgb(150, 156, 168)));
        private static readonly Brush PanelBrush = Frozen(new SolidColorBrush(Color.FromRgb(24, 27, 33)));
        private static readonly Pen PanelPen = FrozenPen(Color.FromRgb(200, 205, 215), 1.5);
        private static readonly Brush PortBrush = Frozen(new SolidColorBrush(Color.FromRgb(90, 160, 230)));
        private static readonly Pen TargetPen = FrozenPen(Color.FromRgb(80, 220, 120), 2, true);
        private static readonly Brush ArrowBrush = Frozen(new SolidColorBrush(Color.FromRgb(255, 170, 40)));
        private static readonly Brush OkBrush = Frozen(new SolidColorBrush(Color.FromRgb(80, 220, 120)));
        private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(230, 232, 238)));

        private double turnDeg = double.NaN;
        private double tolerance = 0.5;

        /// <summary>Rotation à appliquer à la caméra, vue de l'arrière : positif = sens horaire. NaN : pas encore de mesure.</summary>
        public double TurnDeg { get => turnDeg; set { turnDeg = value; InvalidateVisual(); } }

        /// <summary>Écart en dessous duquel la caméra est considérée comme alignée (degrés).</summary>
        public double ToleranceDeg { get => tolerance; set { tolerance = value; InvalidateVisual(); } }

        protected override Size MeasureOverride(Size availableSize) => new Size(300, 300);

        protected override void OnRender(DrawingContext dc) {
            double w = ActualWidth, h = ActualHeight;
            double size = Math.Min(w, h);
            var c = new Point(w / 2, h / 2);
            double R = size * 0.36;
            bool measured = !double.IsNaN(turnDeg);
            bool aligned = measured && Math.Abs(turnDeg) <= tolerance;

            // Cadre voulu (fixe, vertical) en pointillés, légèrement plus grand que le capteur
            double sw = R * 1.05, sh = R * 0.72;
            dc.DrawRectangle(null, TargetPen, new Rect(c.X - sw / 2 - 6, c.Y - sh / 2 - 6, sw + 12, sh + 12));

            // Corps de la caméra, tourné de l'écart actuel (la caméra devra tourner de TurnDeg pour revenir au cadre)
            double current = measured ? -turnDeg : 0;
            dc.PushTransform(new RotateTransform(current, c.X, c.Y));
            dc.DrawEllipse(BodyBrush, RimPen, c, R, R);
            for (int i = 0; i < 4; i++) {
                double a = (45 + 90 * i) * Math.PI / 180;
                dc.DrawEllipse(ScrewBrush, null, new Point(c.X + R * 0.86 * Math.Cos(a), c.Y + R * 0.86 * Math.Sin(a)), 3.5, 3.5);
            }
            // Capteur (vu par transparence) et repère « haut » de l'image : prises en haut
            dc.DrawRectangle(PanelBrush, PanelPen, new Rect(c.X - sw / 2, c.Y - sh / 2, sw, sh));
            dc.DrawRoundedRectangle(PortBrush, null, new Rect(c.X - 14, c.Y - R * 0.86 - 5, 12, 8), 2, 2);
            dc.DrawRoundedRectangle(PortBrush, null, new Rect(c.X + 2, c.Y - R * 0.86 - 5, 12, 8), 2, 2);
            var up = Text("HAUT", 10, TextBrush);
            dc.DrawText(up, new Point(c.X - up.Width / 2, c.Y - sh / 2 + 4));
            dc.Pop();

            if (!measured) {
                var t = Text("En attente de mesure", 14, TextBrush);
                dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
                return;
            }

            if (aligned) {
                var t = Text("Aligné ✔", 22, OkBrush);
                dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
                return;
            }

            // Flèche courbe autour de la caméra, dans le sens où tourner
            double arc = Math.Max(25, Math.Min(150, Math.Abs(turnDeg) * 2));
            bool cw = turnDeg > 0;
            double ar = R + 18;
            double startA = -90 - (cw ? arc / 2 : -arc / 2);   // centré en haut
            double endA = -90 + (cw ? arc / 2 : -arc / 2);
            Point P(double deg, double rad) => new Point(c.X + rad * Math.Cos(deg * Math.PI / 180), c.Y + rad * Math.Sin(deg * Math.PI / 180));
            var geo = new StreamGeometry();
            using (var g = geo.Open()) {
                g.BeginFigure(P(startA, ar), false, false);
                g.ArcTo(P(endA, ar), new Size(ar, ar), 0, arc > 180, cw ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, new Pen(ArrowBrush, 6) { StartLineCap = PenLineCap.Round }, geo);
            // Pointe de flèche
            double tipDir = endA + (cw ? 90 : -90);   // tangente au bout de l'arc
            var tip = P(endA, ar);
            var head = new StreamGeometry();
            using (var g = head.Open()) {
                double td = tipDir * Math.PI / 180;
                var a1 = new Point(tip.X + 16 * Math.Cos(td), tip.Y + 16 * Math.Sin(td));
                var b1 = new Point(tip.X + 11 * Math.Cos(td + 2.3), tip.Y + 11 * Math.Sin(td + 2.3));
                var b2 = new Point(tip.X + 11 * Math.Cos(td - 2.3), tip.Y + 11 * Math.Sin(td - 2.3));
                g.BeginFigure(a1, true, true);
                g.LineTo(b1, true, false);
                g.LineTo(b2, true, false);
            }
            head.Freeze();
            dc.DrawGeometry(ArrowBrush, null, head);

            // Angle au centre
            var txt = Text($"{Math.Abs(turnDeg):0.0}°", 26, ArrowBrush);
            dc.DrawText(txt, new Point(c.X - txt.Width / 2, c.Y - txt.Height / 2));
            var sub = Text(cw ? "sens horaire" : "sens anti-horaire", 12, TextBrush);
            dc.DrawText(sub, new Point(c.X - sub.Width / 2, c.Y + txt.Height / 2));
        }

        private FormattedText Text(string s, double size, Brush b) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFont, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

        private static Pen FrozenPen(Color c, double t, bool dashed = false) {
            var p = new Pen(new SolidColorBrush(c), t);
            if (dashed) p.DashStyle = new DashStyle(new double[] { 3, 2 }, 0);
            p.Freeze();
            return p;
        }
    }
}
