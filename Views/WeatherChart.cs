using Planitario.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Planitario.Views {

    /// <summary>Une colonne (une heure) du tableau météo.</summary>
    public sealed class WeatherColumn {
        public DateTime Utc;            // début de l'heure
        public WeatherHour Hour;        // null si la prévision ne couvre pas cette heure
        public double SunAltDeg;        // au milieu de l'heure
        public double MoonAltDeg;       // au milieu de l'heure
        public int Seeing;              // classe 7Timer! 1 (excellent) à 8, 0 = inconnue
        public int Transparency;        // classe 7Timer! 1 (excellente) à 8, 0 = inconnue
    }

    public sealed class WeatherChartData {
        public List<WeatherColumn> Columns = new List<WeatherColumn>();
        public double MoonIllumination;  // 0..1
        public DateTime? NowUtc;
        public double ClearThreshold = 25;
    }

    /// <summary>
    /// Tableau horaire de la nuit, dans l'esprit des prévisions astronomiques de meteoblue :
    /// une colonne par heure, une ligne par variable, cases colorées (bleu nuit = ciel clair, gris clair = couvert).
    /// </summary>
    public sealed class WeatherChart : FrameworkElement {

        private const double LabelWidth = 86, HeaderHeight = 24, RowHeight = 24, Gap = 6;

        private static readonly string[] RowNames = {
            "Nuages", "  bas", "  moyens", "  hauts", "Pluie", "Température", "Écart rosée", "Humidité", "Vent / rafales", "Lune", "Seeing", "Transparence"
        };

        private static readonly Typeface UiFont = new Typeface("Segoe UI");
        private static readonly Typeface UiBold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        private static readonly Brush AxisBrush = Freeze(new SolidColorBrush(Color.FromRgb(170, 180, 200)));
        private static readonly Brush EmptyBrush = Freeze(new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)));
        private static readonly Pen CellPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0))), 1));
        private static readonly Pen NowPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(80, 230, 120))), 2));
        private static readonly Pen HoverPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255))), 1.5));
        private static readonly Brush ClearMark = Freeze(new SolidColorBrush(Color.FromRgb(80, 230, 120)));
        private static readonly Pen InconsistentPen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(255, 150, 40))), 2));

        private WeatherChartData data;
        private int hover = -1;

        public event EventHandler<int> HoverChanged;

        public WeatherChartData Data {
            get => data;
            set { data = value; hover = -1; InvalidateMeasure(); InvalidateVisual(); }
        }

        protected override Size MeasureOverride(Size availableSize) =>
            new Size(double.IsInfinity(availableSize.Width) ? 600 : availableSize.Width,
                     HeaderHeight + Gap + RowNames.Length * RowHeight + 4 * Gap + 8);

        private double ColWidth => data == null || data.Columns.Count == 0 ? 0 : Math.Max(10, (ActualWidth - LabelWidth) / data.Columns.Count);

        private double RowTop(int r) {
            double y = HeaderHeight + Gap + r * RowHeight;
            if (r >= 4) y += Gap;   // après les nuages
            if (r >= 5) y += Gap;   // après la pluie
            if (r >= 9) y += Gap;   // Lune
            if (r >= 10) y += Gap;  // seeing et transparence (7Timer!)
            return y;
        }

        protected override void OnRender(DrawingContext dc) {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (data == null || data.Columns.Count == 0) return;
            var cols = data.Columns;
            double cw = ColWidth;
            double fontSize = cw < 30 ? 9 : 10.5;

            // Libellés des lignes
            for (int r = 0; r < RowNames.Length; r++)
                Text(dc, RowNames[r], 11, r == 0 ? UiBold : UiFont, AxisBrush, 0, RowTop(r) + (RowHeight - 15) / 2);

            for (int i = 0; i < cols.Count; i++) {
                var c = cols[i];
                double x = LabelWidth + i * cw;

                // En-tête : heure locale sur fond jour / crépuscule / nuit
                dc.DrawRectangle(SkyBrush(c.SunAltDeg), CellPen, new Rect(x, 0, cw, HeaderHeight));
                CenterText(dc, c.Utc.ToLocalTime().ToString("HH'h'", CultureInfo.InvariantCulture), fontSize, UiFont, AxisBrush, x, 0, cw, HeaderHeight);

                var h = c.Hour;
                // Nuages : total, bas, moyens, hauts
                double[] clouds = h == null ? null : new[] { h.CloudTotal, h.CloudLow, h.CloudMid, h.CloudHigh };
                for (int r = 0; r < 4; r++) {
                    double v = clouds == null ? double.NaN : clouds[r];
                    var rect = new Rect(x, RowTop(r), cw, RowHeight);
                    dc.DrawRectangle(double.IsNaN(v) ? EmptyBrush : CloudBrush(v), CellPen, rect);
                    if (!double.IsNaN(v)) CenterText(dc, $"{v:0}", fontSize, r == 0 ? UiBold : UiFont, v > 55 ? Brushes.Black : Brushes.White, x, rect.Top, cw, RowHeight);
                }
                // Total incompatible avec les couches : case entourée en orange
                if (h != null && h.CloudInconsistent)
                    dc.DrawRectangle(null, InconsistentPen, new Rect(x + 1.5, RowTop(0) + 1.5, cw - 3, RowHeight - 3));
                // Repère vert sous la ligne « Nuages » quand l'heure est dégagée (total et couches) et de nuit
                if (h != null && !double.IsNaN(h.CloudMax) && h.CloudMax <= data.ClearThreshold && c.SunAltDeg < -12)
                    dc.DrawRectangle(ClearMark, null, new Rect(x + 1, RowTop(0) + RowHeight - 3, cw - 2, 3));

                // Pluie : probabilité si le modèle la donne, sinon quantité en mm
                if (h != null && !double.IsNaN(h.PrecipProbability))
                    Cell(dc, x, 4, cw, h.PrecipProbability, v => Shade(Color.FromRgb(60, 130, 230), v / 100), v => $"{v:0} %", fontSize);
                else
                    Cell(dc, x, 4, cw, h?.Precipitation ?? double.NaN, v => Shade(Color.FromRgb(60, 130, 230), v <= 0 ? 0 : 0.3 + v / 3),
                         v => v <= 0 ? "0" : v < 0.1 ? "<0,1" : v.ToString("0.#", CultureInfo.CurrentCulture), fontSize);
                // Température
                Cell(dc, x, 5, cw, h?.Temperature ?? double.NaN, TempBrush, v => $"{v:0}°", fontSize);
                // Écart température – rosée : risque de buée
                Cell(dc, x, 6, cw, h?.DewSpread ?? double.NaN,
                     v => v < 2 ? Fixed(200, 60, 60) : v < 4 ? Fixed(200, 130, 40) : Fixed(40, 110, 70), v => $"{v:0.#}", fontSize);
                // Humidité
                Cell(dc, x, 7, cw, h?.Humidity ?? double.NaN, v => Shade(Color.FromRgb(70, 150, 200), Math.Max(0, (v - 50) / 50)), v => $"{v:0}", fontSize);
                // Vent
                double wind = h?.Wind ?? double.NaN, gust = h?.Gust ?? double.NaN;
                Cell(dc, x, 8, cw, wind,
                     v => Math.Max(v, double.IsNaN(gust) ? 0 : gust * 0.6) > 25 ? Fixed(200, 60, 60) : Math.Max(v, double.IsNaN(gust) ? 0 : gust * 0.6) > 15 ? Fixed(200, 130, 40) : Fixed(40, 110, 70),
                     v => cw >= 44 && !double.IsNaN(gust) ? $"{v:0}/{gust:0}" : $"{v:0}", fontSize);
                // Lune : hauteur, d'autant plus claire qu'elle est haute et pleine
                double moon = c.MoonAltDeg;
                var mr = new Rect(x, RowTop(9), cw, RowHeight);
                if (moon > 0) {
                    dc.DrawRectangle(Shade(Color.FromRgb(225, 220, 170), 0.15 + 0.85 * data.MoonIllumination * Math.Min(1, moon / 40)), CellPen, mr);
                    CenterText(dc, $"{moon:0}°", fontSize, UiFont, Brushes.White, x, mr.Top, cw, RowHeight);
                } else {
                    dc.DrawRectangle(EmptyBrush, CellPen, mr);
                }

                // Seeing et transparence 7Timer! : vert = bon, rouge = mauvais
                Cell(dc, x, 10, cw, c.Seeing > 0 ? c.Seeing : double.NaN, v => QualityBrush((int)v), v => SeeingService.SeeingLabels[(int)v], fontSize);
                Cell(dc, x, 11, cw, c.Transparency > 0 ? c.Transparency : double.NaN, v => QualityBrush((int)v), v => SeeingService.TransparencyLabels[(int)v], fontSize);
            }

            // Heure actuelle
            if (data.NowUtc.HasValue) {
                var first = cols[0].Utc;
                double x = LabelWidth + cw * (data.NowUtc.Value - first).TotalHours;
                if (x >= LabelWidth && x <= LabelWidth + cw * cols.Count)
                    dc.DrawLine(NowPen, new Point(x, 0), new Point(x, RowTop(11) + RowHeight));
            }

            // Colonne survolée
            if (hover >= 0 && hover < cols.Count)
                dc.DrawRectangle(null, HoverPen, new Rect(LabelWidth + hover * cw, 0, cw, RowTop(11) + RowHeight));
        }

        private void Cell(DrawingContext dc, double x, int row, double cw, double v, Func<double, Brush> brush, Func<double, string> text, double fontSize) {
            var rect = new Rect(x, RowTop(row), cw, RowHeight);
            if (double.IsNaN(v)) { dc.DrawRectangle(EmptyBrush, CellPen, rect); return; }
            dc.DrawRectangle(brush(v), CellPen, rect);
            CenterText(dc, text(v), fontSize, UiFont, Brushes.White, x, rect.Top, cw, RowHeight);
        }

        /// <summary>0 % : bleu nuit, 100 % : gris clair (comme meteoblue).</summary>
        private static Brush CloudBrush(double pct) {
            double u = Math.Max(0, Math.Min(1, pct / 100));
            byte L(double a, double b) => (byte)(a + (b - a) * u);
            return Fixed(L(14, 205), L(38, 210), L(92, 218));
        }

        /// <summary>Classe 7Timer! 1 à 8 : vert (bon) → orange → rouge (mauvais).</summary>
        private static Brush QualityBrush(int k) =>
            k <= 2 ? Fixed(40, 130, 70) : k <= 3 ? Fixed(70, 130, 60) : k <= 4 ? Fixed(130, 130, 50) : k <= 5 ? Fixed(180, 120, 40) : Fixed(190, 70, 50);

        private static Brush TempBrush(double t) {
            if (t <= -5) return Fixed(70, 90, 190);
            if (t <= 0) return Fixed(70, 130, 200);
            if (t <= 10) return Fixed(50, 140, 140);
            if (t <= 20) return Fixed(150, 140, 50);
            return Fixed(190, 90, 50);
        }

        private static Brush Shade(Color c, double alpha) {
            alpha = Math.Max(0.08, Math.Min(1, alpha));
            return Freeze(new SolidColorBrush(Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B)));
        }

        private static Brush Fixed(byte r, byte g, byte b) => Freeze(new SolidColorBrush(Color.FromRgb(r, g, b)));
        private static Brush Fixed(int r, int g, int b) => Fixed((byte)r, (byte)g, (byte)b);

        private static readonly Brush DayBrush = Fixed(46, 62, 92), CivilBrush = Fixed(34, 46, 74), NauticalBrush = Fixed(24, 32, 56),
                                      AstroBrush = Fixed(16, 22, 40), NightBrush = Fixed(7, 10, 22);

        private static Brush SkyBrush(double sunAlt) =>
            sunAlt > -0.833 ? DayBrush : sunAlt > -6 ? CivilBrush : sunAlt > -12 ? NauticalBrush : sunAlt > -18 ? AstroBrush : NightBrush;

        private void Text(DrawingContext dc, string s, double size, Typeface tf, Brush b, double x, double y) =>
            dc.DrawText(Make(s, size, tf, b), new Point(x, y));

        private void CenterText(DrawingContext dc, string s, double size, Typeface tf, Brush b, double x, double y, double w, double h) {
            var ft = Make(s, size, tf, b);
            if (ft.Width > w - 2) return;   // colonne trop étroite : pas de texte plutôt qu'un texte tronqué
            dc.DrawText(ft, new Point(x + (w - ft.Width) / 2, y + (h - ft.Height) / 2));
        }

        private FormattedText Make(string s, double size, Typeface tf, Brush b) =>
            new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            int idx = -1;
            if (data != null && data.Columns.Count > 0) {
                var pos = e.GetPosition(this);
                double cw = ColWidth;
                if (pos.X >= LabelWidth && cw > 0) idx = Math.Min(data.Columns.Count - 1, (int)((pos.X - LabelWidth) / cw));
            }
            SetHover(idx);
        }

        protected override void OnMouseLeave(MouseEventArgs e) {
            base.OnMouseLeave(e);
            SetHover(-1);
        }

        private void SetHover(int idx) {
            if (idx == hover) return;
            hover = idx;
            InvalidateVisual();
            HoverChanged?.Invoke(this, idx);
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }
}
