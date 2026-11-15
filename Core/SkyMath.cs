using System;

namespace Planitario.Core {

    /// <summary>Vecteur 3D (direction sur la sphère céleste).</summary>
    public readonly struct Vec3 {
        public readonly double X, Y, Z;

        public Vec3(double x, double y, double z) { X = x; Y = y; Z = z; }

        public static Vec3 FromSpherical(double lon, double lat) {
            double c = Math.Cos(lat);
            return new Vec3(c * Math.Cos(lon), c * Math.Sin(lon), Math.Sin(lat));
        }

        public double Dot(Vec3 o) => X * o.X + Y * o.Y + Z * o.Z;

        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

        public Vec3 Normalized() { double l = Length; return new Vec3(X / l, Y / l, Z / l); }

        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(double k, Vec3 a) => new Vec3(k * a.X, k * a.Y, k * a.Z);

        /// <summary>Longitude (atan2(y, x)) dans [0, 2π[.</summary>
        public double Lon { get { double a = Math.Atan2(Y, X); return a < 0 ? a + 2 * Math.PI : a; } }

        /// <summary>Latitude (asin(z)).</summary>
        public double Lat => Math.Asin(Math.Max(-1, Math.Min(1, Z)));
    }

    /// <summary>Matrice 3×3 de rotation.</summary>
    public readonly struct Mat3 {
        public readonly double M00, M01, M02, M10, M11, M12, M20, M21, M22;

        public Mat3(double m00, double m01, double m02, double m10, double m11, double m12, double m20, double m21, double m22) {
            M00 = m00; M01 = m01; M02 = m02; M10 = m10; M11 = m11; M12 = m12; M20 = m20; M21 = m21; M22 = m22;
        }

        public static Mat3 operator *(Mat3 a, Mat3 b) => new Mat3(
            a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20, a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21, a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
            a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20, a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21, a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
            a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20, a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21, a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22);

        public Vec3 Apply(Vec3 v) => new Vec3(
            M00 * v.X + M01 * v.Y + M02 * v.Z,
            M10 * v.X + M11 * v.Y + M12 * v.Z,
            M20 * v.X + M21 * v.Y + M22 * v.Z);

        /// <summary>Pour une rotation, l'inverse est la transposée.</summary>
        public Mat3 Transpose() => new Mat3(M00, M10, M20, M01, M11, M21, M02, M12, M22);

        /// <summary>Rotation du repère autour de Z.</summary>
        public static Mat3 R3(double a) {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new Mat3(c, s, 0, -s, c, 0, 0, 0, 1);
        }

        /// <summary>Rotation du repère autour de Y.</summary>
        public static Mat3 R2(double a) {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new Mat3(c, 0, -s, 0, 1, 0, s, 0, c);
        }
    }

    /// <summary>
    /// Calculs astronomiques. Formules de Meeus (Astronomical Algorithms), vérifiées
    /// sur ses exemples 13.b (altitude/azimut) et 21.b (précession).
    /// Repère horizontal : X = nord, Y = est, Z = zénith ; azimut compté depuis le nord vers l'est.
    /// </summary>
    public static class SkyMath {

        public const double Deg = Math.PI / 180.0;
        public const double ArcSec = Deg / 3600.0;

        public static double JulianDate(DateTime utc) {
            if (utc.Kind == DateTimeKind.Local) utc = utc.ToUniversalTime();
            return utc.ToOADate() + 2415018.5;
        }

        /// <summary>Temps sidéral moyen de Greenwich (radians).</summary>
        public static double Gmst(double jd) {
            double t = (jd - 2451545.0) / 36525.0;
            double deg = 280.46061837 + 360.98564736629 * (jd - 2451545.0) + 0.000387933 * t * t - t * t * t / 38710000.0;
            deg %= 360.0;
            if (deg < 0) deg += 360.0;
            return deg * Deg;
        }

        /// <summary>Précession J2000 → équinoxe de la date (IAU 1976).</summary>
        public static Mat3 Precession(double jd) {
            double t = (jd - 2451545.0) / 36525.0;
            double zeta = (2306.2181 * t + 0.30188 * t * t + 0.017998 * t * t * t) * ArcSec;
            double z = (2306.2181 * t + 1.09468 * t * t + 0.018203 * t * t * t) * ArcSec;
            double theta = (2004.3109 * t - 0.42665 * t * t - 0.041833 * t * t * t) * ArcSec;
            return Mat3.R3(-z) * Mat3.R2(theta) * Mat3.R3(-zeta);
        }

        /// <summary>
        /// Matrice complète J2000 → horizontal (nord, est, zénith) pour un lieu et un instant.
        /// latitude et longitude en degrés, longitude positive vers l'est.
        /// </summary>
        public static Mat3 J2000ToHorizon(DateTime utc, double latitudeDeg, double longitudeDeg) {
            double jd = JulianDate(utc);
            double lst = Gmst(jd) + longitudeDeg * Deg;
            double lat = latitudeDeg * Deg;
            double s = Math.Sin(lat), c = Math.Cos(lat);
            var toHorizon = new Mat3(-s, 0, c, 0, 1, 0, c, 0, s);
            return toHorizon * Mat3.R3(lst) * Precession(jd);
        }

        /// <summary>Réfraction atmosphérique (Sæmundsson), altitude vraie → apparente, en radians.</summary>
        public static double Refraction(double trueAlt) {
            double h = trueAlt / Deg;
            if (h < -2.0) return 0;
            if (h > 89.9) return 0;
            double r = 1.02 / Math.Tan((h + 10.3 / (h + 5.11)) * Deg); // minutes d'arc
            return Math.Max(0, r) / 60.0 * Deg;
        }

        /// <summary>Applique la réfraction à une direction horizontale.</summary>
        public static Vec3 ApplyRefraction(Vec3 h) {
            double alt = h.Lat;
            double r = Refraction(alt);
            if (r == 0) return h;
            return Vec3.FromSpherical(Math.Atan2(h.Y, h.X), alt + r);
        }

        /// <summary>Retire (approximativement) la réfraction : apparente → vraie.</summary>
        public static Vec3 RemoveRefraction(Vec3 h) {
            double alt = h.Lat;
            double r = Refraction(alt);
            if (r == 0) return h;
            // une itération suffit pour l'affichage
            r = Refraction(alt - r);
            return Vec3.FromSpherical(Math.Atan2(h.Y, h.X), alt - r);
        }

        public static string FormatRa(double raRad) {
            double h = raRad / Deg / 15.0;
            h = ((h % 24) + 24) % 24;
            int hh = (int)h; double m = (h - hh) * 60; int mm = (int)m; double ss = (m - mm) * 60;
            if (ss >= 59.95) { ss = 0; mm++; if (mm == 60) { mm = 0; hh = (hh + 1) % 24; } }
            return $"{hh:00}h{mm:00}m{ss:00.0}s";
        }

        public static string FormatDms(double rad, bool signed = true) {
            double d = rad / Deg;
            string sign = d < 0 ? "-" : (signed ? "+" : "");
            d = Math.Abs(d);
            int dd = (int)d; double m = (d - dd) * 60; int mm = (int)m; double ss = (m - mm) * 60;
            if (ss >= 59.5) { ss = 0; mm++; if (mm == 60) { mm = 0; dd++; } }
            return $"{sign}{dd:00}°{mm:00}'{ss:00}\"";
        }
    }
}
