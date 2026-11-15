using System;
using System.Collections.Generic;

namespace Planitario.Core {

    /// <summary>Un point de la trajectoire d'un objet : instant, direction apparente, Soleil.</summary>
    public readonly struct TrajectoryPoint {
        public readonly DateTime Utc;
        public readonly Vec3 Horizon;      // direction apparente (nord, est, zénith)
        public readonly double SunAltDeg;

        public TrajectoryPoint(DateTime utc, Vec3 horizon, double sunAltDeg) { Utc = utc; Horizon = horizon; SunAltDeg = sunAltDeg; }
    }

    /// <summary>Nuit d'observation : coucher et lever du Soleil, début et fin de la nuit astronomique.</summary>
    public sealed class NightWindow {
        public DateTime SunsetUtc, SunriseUtc;
        public DateTime? AstroStartUtc, AstroEndUtc;   // null si le Soleil ne descend pas sous -18°
    }

    /// <summary>Lever, passage au méridien et coucher d'un objet.</summary>
    public sealed class ObjectEvents {
        public DateTime? RiseUtc, SetUtc;
        public DateTime TransitUtc;
        public double TransitAltDeg;
        public bool AlwaysUp, NeverUp;
    }

    /// <summary>
    /// Calculs pour la nuit : position du Soleil (Meeus, chapitre 25, précision ~0,01°, largement suffisante ici),
    /// crépuscules, trajectoire d'un objet, heures de lever, de passage et de coucher.
    /// </summary>
    public static class NightPlanner {

        public const double SunsetAltDeg = -0.833;   // bord supérieur du Soleil, réfraction comprise
        public const double AstroAltDeg = -18.0;

        /// <summary>Direction du Soleil, équinoxe de la date.</summary>
        public static Vec3 SunOfDate(double jd) {
            double t = (jd - 2451545.0) / 36525.0;
            double l0 = 280.46646 + 36000.76983 * t;
            double m = (357.52911 + 35999.05029 * t) * SkyMath.Deg;
            double c = (1.914602 - 0.004817 * t) * Math.Sin(m) + (0.019993 - 0.000101 * t) * Math.Sin(2 * m) + 0.000289 * Math.Sin(3 * m);
            double lambda = (l0 + c) * SkyMath.Deg;
            double eps = (23.439291 - 0.0130042 * t) * SkyMath.Deg;
            return new Vec3(Math.Cos(lambda), Math.Sin(lambda) * Math.Cos(eps), Math.Sin(lambda) * Math.Sin(eps));
        }

        /// <summary>Matrice équatoriale de la date → horizontale.</summary>
        public static Mat3 DateToHorizon(DateTime utc, double latDeg, double lonDeg) {
            double jd = SkyMath.JulianDate(utc);
            double lst = SkyMath.Gmst(jd) + lonDeg * SkyMath.Deg;
            double lat = latDeg * SkyMath.Deg;
            double s = Math.Sin(lat), c = Math.Cos(lat);
            return new Mat3(-s, 0, c, 0, 1, 0, c, 0, s) * Mat3.R3(lst);
        }

        public static double SunAltitudeDeg(DateTime utc, double latDeg, double lonDeg) {
            var h = DateToHorizon(utc, latDeg, lonDeg).Apply(SunOfDate(SkyMath.JulianDate(utc)));
            return h.Lat / SkyMath.Deg;
        }

        /// <summary>
        /// Nuit à afficher : celle en cours si le Soleil est couché, sinon la prochaine.
        /// </summary>
        public static NightWindow NightAround(DateTime nowUtc, double latDeg, double lonDeg) {
            Func<DateTime, double> sun = t => SunAltitudeDeg(t, latDeg, lonDeg);
            var night = new NightWindow();
            bool dark = sun(nowUtc) < SunsetAltDeg;

            night.SunsetUtc = dark
                ? FindCrossing(sun, nowUtc, -1, SunsetAltDeg) ?? nowUtc.AddHours(-12)
                : FindCrossing(sun, nowUtc, +1, SunsetAltDeg) ?? nowUtc;
            night.SunriseUtc = FindCrossing(sun, night.SunsetUtc.AddMinutes(1), +1, SunsetAltDeg) ?? night.SunsetUtc.AddHours(12);

            // Nuit astronomique entre les deux (peut ne pas exister en été à nos latitudes)
            var astroStart = FindCrossing(sun, night.SunsetUtc, +1, AstroAltDeg, night.SunriseUtc);
            if (astroStart.HasValue) {
                night.AstroStartUtc = astroStart;
                night.AstroEndUtc = FindCrossing(sun, astroStart.Value.AddMinutes(1), +1, AstroAltDeg, night.SunriseUtc);
            }
            return night;
        }

        /// <summary>
        /// Premier passage de f(t) par la valeur « level », en avançant (dir = +1) ou en reculant (dir = -1)
        /// par pas de 5 minutes sur au plus 30 heures, puis affiné par dichotomie.
        /// </summary>
        public static DateTime? FindCrossing(Func<DateTime, double> f, DateTime from, int dir, double level, DateTime? limit = null) {
            var step = TimeSpan.FromMinutes(5 * dir);
            var t0 = from;
            double v0 = f(t0) - level;
            for (int i = 0; i < 360; i++) {
                var t1 = t0 + step;
                if (limit.HasValue && ((dir > 0 && t1 > limit.Value) || (dir < 0 && t1 < limit.Value))) return null;
                double v1 = f(t1) - level;
                if (Math.Sign(v0) != Math.Sign(v1)) {
                    DateTime a = t0, b = t1; double va = v0;
                    for (int k = 0; k < 20; k++) {
                        var mid = a + TimeSpan.FromTicks((b - a).Ticks / 2);
                        double vm = f(mid) - level;
                        if (Math.Sign(vm) == Math.Sign(va)) { a = mid; va = vm; } else b = mid;
                    }
                    return a + TimeSpan.FromTicks((b - a).Ticks / 2);
                }
                t0 = t1; v0 = v1;
            }
            return null;
        }

        /// <summary>
        /// Passage au méridien supérieur (angle horaire nul) le plus proche de « nearUtc », pour une direction
        /// équatoriale de la date.
        /// </summary>
        public static DateTime TransitUtc(Vec3 ofDate, DateTime nearUtc, double lonDeg) {
            double lst = SkyMath.Gmst(SkyMath.JulianDate(nearUtc)) + lonDeg * SkyMath.Deg;
            double ha = lst - Math.Atan2(ofDate.Y, ofDate.X);             // angle horaire, radians
            ha = Math.IEEERemainder(ha, 2 * Math.PI);                      // ramené entre -π et π
            double hours = ha / SkyMath.Deg / 15.0 / 1.0027379;            // heures solaires
            return nearUtc.AddHours(-hours);
        }

        /// <summary>Trajectoire apparente d'un objet fixe (J2000) entre deux instants.</summary>
        public static List<TrajectoryPoint> Trajectory(Vec3 j2000, DateTime startUtc, DateTime endUtc,
                                                       double latDeg, double lonDeg, bool refraction, int stepMinutes = 2) {
            var ofDate = SkyMath.Precession(SkyMath.JulianDate(startUtc)).Apply(j2000); // ne varie pas sur une nuit
            return Trajectory((t, m) => m.Apply(ofDate), startUtc, endUtc, latDeg, lonDeg, refraction, stepMinutes);
        }

        /// <summary>
        /// Trajectoire apparente d'un objet quelconque : horizonAt(instant, matrice date → horizon) donne sa direction
        /// avant réfraction (sert aussi pour la Lune et les planètes, qui se déplacent pendant la nuit).
        /// </summary>
        public static List<TrajectoryPoint> Trajectory(Func<DateTime, Mat3, Vec3> horizonAt, DateTime startUtc, DateTime endUtc,
                                                       double latDeg, double lonDeg, bool refraction, int stepMinutes = 2) {
            var list = new List<TrajectoryPoint>();
            for (var t = startUtc; t <= endUtc; t = t.AddMinutes(stepMinutes)) {
                var m = DateToHorizon(t, latDeg, lonDeg);
                var h = horizonAt(t, m);
                if (refraction && h.Z > -0.04) h = SkyMath.ApplyRefraction(h);
                double sunAlt = m.Apply(SunOfDate(SkyMath.JulianDate(t))).Lat / SkyMath.Deg;
                list.Add(new TrajectoryPoint(t, h, sunAlt));
            }
            return list;
        }

        /// <summary>
        /// Lever, passage au méridien et coucher sur les 24 heures qui suivent « fromUtc ».
        /// horizonAlt donne l'altitude de l'horizon (radians) pour un azimut (radians) : horizon local ou 0.
        /// </summary>
        public static ObjectEvents Events(Vec3 j2000, DateTime fromUtc, double latDeg, double lonDeg, Func<double, double> horizonAlt) {
            var ofDate = SkyMath.Precession(SkyMath.JulianDate(fromUtc)).Apply(j2000);
            return Events((t, m) => m.Apply(ofDate), fromUtc, latDeg, lonDeg, horizonAlt);
        }

        /// <summary>Même calcul pour un objet qui se déplace (Lune, planètes).</summary>
        public static ObjectEvents Events(Func<DateTime, Mat3, Vec3> horizonAt, DateTime fromUtc, double latDeg, double lonDeg, Func<double, double> horizonAlt) {
            Vec3 Hz(DateTime t) => horizonAt(t, DateToHorizon(t, latDeg, lonDeg));
            double Margin(DateTime t) {
                var h = Hz(t);
                return h.Lat - horizonAlt(Math.Atan2(h.Y, h.X));   // > 0 : au-dessus de l'horizon
            }
            double Alt(DateTime t) => Hz(t).Lat;

            var ev = new ObjectEvents();
            // Passage au méridien : altitude maximale sur 24 h (pas de 5 min puis affinage)
            DateTime best = fromUtc; double bestAlt = double.MinValue;
            for (int i = 0; i <= 288; i++) {
                var t = fromUtc.AddMinutes(5 * i);
                double a = Alt(t);
                if (a > bestAlt) { bestAlt = a; best = t; }
            }
            for (double span = 2.5; span > 0.01; span /= 2) {
                double a1 = Alt(best.AddMinutes(-span)), a2 = Alt(best.AddMinutes(span));
                if (a1 > bestAlt) { bestAlt = a1; best = best.AddMinutes(-span); }
                else if (a2 > bestAlt) { bestAlt = a2; best = best.AddMinutes(span); }
            }
            ev.TransitUtc = best;
            ev.TransitAltDeg = bestAlt / SkyMath.Deg;

            // Lever et coucher : changements de signe de la marge
            bool upAtStart = Margin(fromUtc) > 0;
            bool everDown = !upAtStart, everUp = upAtStart;
            double prev = Margin(fromUtc);
            for (int i = 1; i <= 288; i++) {
                var t = fromUtc.AddMinutes(5 * i);
                double cur = Margin(t);
                if (cur > 0) everUp = true; else everDown = true;
                if (prev <= 0 && cur > 0 && !ev.RiseUtc.HasValue) ev.RiseUtc = FindCrossing(Margin, t.AddMinutes(-5), +1, 0, t.AddMinutes(1));
                if (prev > 0 && cur <= 0 && !ev.SetUtc.HasValue) ev.SetUtc = FindCrossing(Margin, t.AddMinutes(-5), +1, 0, t.AddMinutes(1));
                prev = cur;
            }
            ev.AlwaysUp = !everDown;
            ev.NeverUp = !everUp;
            return ev;
        }
    }
}
