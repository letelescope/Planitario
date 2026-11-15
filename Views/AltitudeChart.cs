using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Planitario.Views {

    /// <summary>Un instant de la courbe de hauteur.</summary>
    public readonly struct AltitudeSample {
        public readonly DateTime Utc;
        public readonly double AltDeg, AzDeg;      // objet (hauteur apparente)
        public readonly double SunAltDeg;
        public readonly double MoonAltDeg;         // NaN si la Lune n'est pas tracée
        public readonly double HorizonAltDeg;      // horizon local dans la direction de l'objet (0 sans fichier .hrz)
        public readonly double MoonSeparationDeg;

        public AltitudeSample(DateTime utc, double alt, double az, double sunAlt, double moonAlt, double horizonAlt, double moonSep) {
            Utc = utc; AltDeg = alt; AzDeg = az; SunAltDeg = sunAlt; MoonAltDeg = moonAlt; HorizonAltDeg = horizonAlt; MoonSeparationDeg = moonSep;
        }
    }

    /// <summary>Données d'une courbe de hauteur sur la nuit.</summary>
    public sealed class AltitudeChartData {
        public List<AltitudeSample> Samples = new List<AltitudeSample>();
        public double MinAltDeg = 30;
        public bool HasLocalHorizon;
        public DateTime? TransitUtc, FlipStartUtc, FlipEndUtc, NowUtc;
        public string MoonLabel;
    }

    /// <summary>
    /// Graphique hauteur / heure pour une nuit, dessiné à la main aux couleurs de NINA :
    /// fond selon les crépuscules, horizon local, hauteur minimale, méridien et retournement, Lune, objet, heure actuelle.
    /// Le survol de la souris donne l'instant pointé (événement HoverChanged).
    /// </summary>
    public sealed class AltitudeChart : FrameworkElement {

        private static readonly Brush DayBrush = Freeze(new SolidColorBrush(Color.FromRgb(46, 62, 92)));
        private static readonly Brush CivilBrush = Freeze(new SolidColorBrush(Color.FromRgb(34, 46, 74)));
        private static readonly Brush NauticalBrush = Freeze(new SolidColorBrush(Color.FromRgb(24, 32, 56)));
        private static readonly Brush AstroBrush = Freeze(new SolidColorBrush(Color.FromRgb(16, 22, 40)));
        private static readonly Brush NightBrush = Freeze(new SolidColorBrush(Color.FromRgb(7, 10, 22)));
        private static readonly Pen GridPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(60, 200, 210, 230))), 0.7));
        private static readonly Brush AxisBrush = Freeze(new SolidColorBrush(Color.FromRgb(170, 180, 200)));
        private static readonly Brush HorizonFill = Freeze(new SolidColorBrush(Color.FromArgb(200, 70, 60, 38)));
        private static readonly Pen HorizonPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(150, 135, 85))), 1.2));
        private static readonly Pen MinAltPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 230, 110, 110))), 1.2) { DashStyle = Freeze(new DashStyle(new double[] { 5, 4 }, 0)) });
        private static readonly Brush MinAltBrush = Freeze(new SolidColorBrush(Color.FromRgb(230, 130, 130)));
        private static readonly Brush FlipFill = Freeze(new SolidColorBrush(Color.FromArgb(70, 255, 160, 60)));
        private static readonly Brush FlipBrush = Freeze(new SolidColorBrush(Color.FromRgb(255, 175, 80)));
        private static readonly Pen TransitPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 210, 95, 95))), 1.2) { DashStyle = Freeze(new DashStyle(new double[] { 2, 3 }, 0)) });
        private static readonly Brush TransitBrush = Freeze(new SolidColorBrush(Color.FromRgb(225, 120, 120)));
        private static readonly Pen MoonPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(200, 215, 215, 205))), 1.3) { DashStyle = Freeze(new DashStyle(new double[] { 4, 3 }, 0)) });
        private static readonly Brush MoonBrush = Freeze(new SolidColorBrush(Color.FromRgb(215, 215, 205)));
        private static readonly Pen ObjectPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(120, 200, 255))), 2.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        private static readonly Pen ObjectLowPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(130, 120, 200, 255))), 1.5));
        private static readonly Pen NowPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(80, 230, 120))), 1.4));
        private static readonly Brush NowBrush = Freeze(new SolidColorBrush(Color.FromRgb(80, 230, 120)));
        private static readonly Pen CursorPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(160, 255, 255, 255))), 1.0));
        private static readonly Typeface UiFont = new Typeface("Segoe UI");

        private const double Left = 38, Right = 12, Top = 12, Bottom = 24;
        private const double AltMin = 0, AltMax = 90;

        private AltitudeChartData data;
        private int hover = -1;

        /// <summary>Indice de l'instant survolé (-1 quand la souris quitte le graphique).</summary>
        public event EventHandler<int> HoverChanged;

        public AltitudeChartData Data {
            get => data;
            set { data = value; hover = -1; InvalidateVisual(); }
        }

        private Rect Plot => new Rect(Left, Top, Math.Max(10, ActualWidth - Left - Right), Math.Max(10, ActualHeight - Top - Bottom));

        private double X(DateTime t) {
            var p = Plot;
            var s = data.Samples;
            double span = (s[s.Count - 1].Utc - s[0].Utc).TotalSeconds;
            return p.Left + p.Width * (t - s[0].Utc).TotalSeconds / Math.Max(1, span);
        }

        private double Y(double altDeg) {
            var p = Plot;
            double a = Math.Max(AltMin, Math.Min(AltMax, altDeg));
            return p.Bottom - p.Height * (a - AltMin) / (AltMax - AltMin);
        }

        protected override void OnRender(DrawingContext dc) {
            var p = Plot;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // pour recevoir la souris
            if (data == null || data.Samples.Count < 2) return;
            var s = data.Samples;
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));

            // Fond : jour, crépuscules civil / nautique / astronomique, nuit
            for (int i = 0; i < s.Count - 1; i++) {
                double x0 = X(s[i].Utc), x1 = X(s[i + 1].Utc);
                dc.DrawRectangle(SkyBrush(s[i].SunAltDeg), null, new Rect(x0, p.Top, Math.Max(0.5, x1 - x0 + 0.5), p.Height));
            }

            // Retournement au méridien
            if (data.FlipStartUtc.HasValue && data.FlipEndUtc.HasValue) {
                double x0 = Clamp(X(data.FlipStartUtc.Value), p.Left, p.Right), x1 = Clamp(X(data.FlipEndUtc.Value), p.Left, p.Right);
                if (x1 > x0) {
                    dc.DrawRectangle(FlipFill, null, new Rect(x0, p.Top, Math.Max(2, x1 - x0), p.Height));
                    Text(dc, "Retournement", 10, FlipBrush, x1 + 3, p.Top + 16);
                }
            }

            // Grille : hauteurs tous les 15°, heures pleines
            for (int a = 0; a <= 90; a += 15) {
                double y = Y(a);
                dc.DrawLine(GridPen, new Point(p.Left, y), new Point(p.Right, y));
                var ft = Make($"{a}°", 10, AxisBrush);
                dc.DrawText(ft, new Point(p.Left - ft.Width - 5, y - ft.Height / 2));
            }
            var firstLocal = s[0].Utc.ToLocalTime();
            var hourLocal = new DateTime(firstLocal.Year, firstLocal.Month, firstLocal.Day, firstLocal.Hour, 0, 0, DateTimeKind.Local).AddHours(1);
            double lastLabelX = double.MinValue;
            for (var t = hourLocal; t.ToUniversalTime() <= s[s.Count - 1].Utc; t = t.AddHours(1)) {
                double x = X(t.ToUniversalTime());
                dc.DrawLine(GridPen, new Point(x, p.Top), new Point(x, p.Bottom));
                var ft = Make($"{t.Hour}h", 10, AxisBrush);
                if (x - ft.Width / 2 > lastLabelX + 4) {
                    dc.DrawText(ft, new Point(x - ft.Width / 2, p.Bottom + 4));
                    lastLabelX = x + ft.Width / 2;
                }
            }

            // Horizon local dans la direction de l'objet
            if (data.HasLocalHorizon) {
                var geo = new StreamGeometry();
                using (var g = geo.Open()) {
                    g.BeginFigure(new Point(X(s[0].Utc), Y(0)), true, true);
                    foreach (var smp in s) g.LineTo(new Point(X(smp.Utc), Y(smp.HorizonAltDeg)), true, false);
                    g.LineTo(new Point(X(s[s.Count - 1].Utc), Y(0)), true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(HorizonFill, null, geo);
                var line = new StreamGeometry();
                using (var g = line.Open()) {
                    g.BeginFigure(new Point(X(s[0].Utc), Y(s[0].HorizonAltDeg)), false, false);
                    foreach (var smp in s) g.LineTo(new Point(X(smp.Utc), Y(smp.HorizonAltDeg)), true, false);
                }
                line.Freeze();
                dc.DrawGeometry(null, HorizonPen, line);
            }

            // Hauteur minimale
            if (data.MinAltDeg > 0) {
                double y = Y(data.MinAltDeg);
                dc.DrawLine(MinAltPen, new Point(p.Left, y), new Point(p.Right, y));
                var ft = Make($"Hauteur min. {data.MinAltDeg:0}°", 10, MinAltBrush);
                dc.DrawText(ft, new Point(p.Right - ft.Width - 4, y - ft.Height - 1));
            }

            // Passage au méridien
            if (data.TransitUtc.HasValue) {
                double x = X(data.TransitUtc.Value);
                if (x >= p.Left && x <= p.Right) {
                    dc.DrawLine(TransitPen, new Point(x, p.Top), new Point(x, p.Bottom));
                    Text(dc, $"Méridien {data.TransitUtc.Value.ToLocalTime():HH'h'mm}", 10, TransitBrush, x + 3, p.Top + 2);
                }
            }

            // Lune
            if (!double.IsNaN(s[0].MoonAltDeg)) {
                DrawCurve(dc, s, smp => smp.MoonAltDeg, _ => MoonPen);
                // étiquette au point le plus haut de la Lune
                int best = -1; double bestAlt = 2;
                for (int i = 0; i < s.Count; i++) if (s[i].MoonAltDeg > bestAlt) { bestAlt = s[i].MoonAltDeg; best = i; }
                if (best >= 0 && !string.IsNullOrEmpty(data.MoonLabel)) {
                    Text(dc, data.MoonLabel, 10, MoonBrush, Clamp(X(s[best].Utc) + 4, p.Left, p.Right - 120), Y(bestAlt) - 15);
                }
            }

            // Objet : trait épais quand il est exploitable (au-dessus de la hauteur minimale et de l'horizon local)
            DrawCurve(dc, s, smp => smp.AltDeg, smp => Usable(smp) ? ObjectPen : ObjectLowPen);

            // Heure actuelle (ou simulée)
            if (data.NowUtc.HasValue) {
                double x = X(data.NowUtc.Value);
                if (x >= p.Left && x <= p.Right) {
                    dc.DrawLine(NowPen, new Point(x, p.Top), new Point(x, p.Bottom));
                    Text(dc, data.NowUtc.Value.ToLocalTime().ToString("HH'h'mm"), 10, NowBrush, x + 3, p.Bottom - 16);
                }
            }

            // Curseur de la souris
            if (hover >= 0 && hover < s.Count) {
                double x = X(s[hover].Utc), y = Y(s[hover].AltDeg);
                dc.DrawLine(CursorPen, new Point(x, p.Top), new Point(x, p.Bottom));
                if (s[hover].AltDeg >= AltMin) dc.DrawEllipse(ObjectPen.Brush, null, new Point(x, y), 4, 4);
            }

            dc.Pop();
        }

        /// <summary>L'objet est-il exploitable à cet instant (hors crépuscule non compris) ?</summary>
        public bool Usable(AltitudeSample smp) =>
            smp.AltDeg >= data.MinAltDeg && smp.AltDeg >= smp.HorizonAltDeg && smp.AltDeg > 0;

        private void DrawCurve(DrawingContext dc, List<AltitudeSample> s, Func<AltitudeSample, double> alt, Func<AltitudeSample, Pen> pen) {
            // Segments regroupés par stylo, coupés sous l'horizon mathématique
            var groups = new Dictionary<Pen, StreamGeometryContext>();
            var geos = new Dictionary<Pen, StreamGeometry>();
            try {
                for (int i = 0; i < s.Count - 1; i++) {
                    double a0 = alt(s[i]), a1 = alt(s[i + 1]);
                    if (double.IsNaN(a0) || double.IsNaN(a1) || (a0 < AltMin && a1 < AltMin)) continue;
                    var pn = pen(s[i]);
                    if (!groups.TryGetValue(pn, out var g)) {
                        var geo = new StreamGeometry();
                        geos[pn] = geo;
                        g = geo.Open();
                        groups[pn] = g;
                    }
                    g.BeginFigure(new Point(X(s[i].Utc), Y(a0)), false, false);
                    g.LineTo(new Point(X(s[i + 1].Utc), Y(a1)), true, false);
                }
            } finally {
                foreach (var g in groups.Values) g.Close();
            }
            foreach (var kv in geos) {
                kv.Value.Freeze();
                dc.DrawGeometry(null, kv.Key, kv.Value);
            }
        }

        private static Brush SkyBrush(double sunAlt) =>
            sunAlt > -0.833 ? DayBrush : sunAlt > -6 ? CivilBrush : sunAlt > -12 ? NauticalBrush : sunAlt > -18 ? AstroBrush : NightBrush;

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            if (data == null || data.Samples.Count < 2) return;
            var pos = e.GetPosition(this);
            var p = Plot;
            int idx = -1;
            if (pos.X >= p.Left && pos.X <= p.Right) {
                var s = data.Samples;
                double u = (pos.X - p.Left) / p.Width;
                idx = (int)Math.Round(u * (s.Count - 1));
                idx = Math.Max(0, Math.Min(s.Count - 1, idx));
            }
            if (idx != hover) {
                hover = idx;
                InvalidateVisual();
                HoverChanged?.Invoke(this, idx);
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e) {
            base.OnMouseLeave(e);
            if (hover != -1) {
                hover = -1;
                InvalidateVisual();
                HoverChanged?.Invoke(this, -1);
            }
        }

        private void Text(DrawingContext dc, string text, double size, Brush brush, double x, double y) {
            dc.DrawText(Make(text, size, brush), new Point(x, y));
        }

        private FormattedText Make(string s, double size, Brush brush) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFont, size, brush,
                              VisualTreeHelper.GetDpi(this).PixelsPerDip);

        private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
