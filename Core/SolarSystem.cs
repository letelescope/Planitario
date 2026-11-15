using System;
using System.Collections.Generic;

namespace Planitario.Core {

    /// <summary>Soleil, Lune ou planète à un instant donné.</summary>
    public sealed class SolarBody {
        public string Name;            // nom affiché (français)
        public string Key;             // identifiant stable (sun, moon, mars…)
        public string TypeLabel;       // « Planète », « Satellite naturel de la Terre », « Étoile »
        public Vec3 OfDate;            // direction géocentrique, équateur et équinoxe de la date
        public Vec3 J2000;             // direction géocentrique J2000 (topocentrique pour la Lune, voir SkyMapControl)
        public double Distance;        // ua (Lune : rayons terrestres)
        public double Magnitude;
        public double DiameterArcsec;  // diamètre apparent
        public double Illuminated;     // fraction éclairée 0..1 (1 pour le Soleil et les planètes lointaines)
        public double PhaseAngleDeg;
        public bool IsMoon => Key == "moon";
        public bool IsSun => Key == "sun";
    }

    /// <summary>
    /// Positions du Soleil, de la Lune et des planètes : méthode de Paul Schlyter (« How to compute planetary
    /// positions »), éléments orbitaux moyens et principales perturbations (Lune, Jupiter, Saturne, Uranus).
    /// Précision de l'ordre de la minute d'arc pour les planètes et de quelques minutes pour la Lune :
    /// largement suffisant pour repérer, éviter la Lune ou planifier une nuit.
    /// Vérifié en Python sur les phases de la Lune et les positions planétaires de 2026.
    /// </summary>
    public static class SolarSystem {

        private static readonly string[] PlanetKeys = { "mercury", "venus", "mars", "jupiter", "saturn", "uranus", "neptune" };

        public static readonly (string key, string name)[] Names = {
            ("sun", "Soleil"), ("moon", "Lune"), ("mercury", "Mercure"), ("venus", "Vénus"), ("mars", "Mars"),
            ("jupiter", "Jupiter"), ("saturn", "Saturne"), ("uranus", "Uranus"), ("neptune", "Neptune")
        };

        // Diamètre équatorial (km) pour le diamètre apparent
        private static double RadiusKm(string key) {
            switch (key) {
                case "sun": return 696000; case "moon": return 1737.4; case "mercury": return 2439.7; case "venus": return 6051.8;
                case "mars": return 3389.5; case "jupiter": return 69911; case "saturn": return 58232; case "uranus": return 25362;
                default: return 24622;
            }
        }

        private const double AuKm = 149597870.7;
        private const double EarthRadiusKm = 6378.14;

        private static double Rev(double x) { x %= 360; return x < 0 ? x + 360 : x; }
        private static double Sind(double x) => Math.Sin(x * SkyMath.Deg);
        private static double Cosd(double x) => Math.Cos(x * SkyMath.Deg);

        /// <summary>Éléments orbitaux (N, i, w, a, e, M) en degrés et ua (Lune : rayons terrestres), d = JD − 2451543,5.</summary>
        private static (double N, double i, double w, double a, double e, double M) Elements(string key, double d) {
            switch (key) {
                case "sun": return (0, 0, 282.9404 + 4.70935E-5 * d, 1.0, 0.016709 - 1.151E-9 * d, 356.0470 + 0.9856002585 * d);
                case "moon": return (125.1228 - 0.0529538083 * d, 5.1454, 318.0634 + 0.1643573223 * d, 60.2666, 0.054900, 115.3654 + 13.0649929509 * d);
                case "mercury": return (48.3313 + 3.24587E-5 * d, 7.0047 + 5.00E-8 * d, 29.1241 + 1.01444E-5 * d, 0.387098, 0.205635 + 5.59E-10 * d, 168.6562 + 4.0923344368 * d);
                case "venus": return (76.6799 + 2.46590E-5 * d, 3.3946 + 2.75E-8 * d, 54.8910 + 1.38374E-5 * d, 0.723330, 0.006773 - 1.302E-9 * d, 48.0052 + 1.6021302244 * d);
                case "mars": return (49.5574 + 2.11081E-5 * d, 1.8497 - 1.78E-8 * d, 286.5016 + 2.92961E-5 * d, 1.523688, 0.093405 + 2.516E-9 * d, 18.6021 + 0.5240207766 * d);
                case "jupiter": return (100.4542 + 2.76854E-5 * d, 1.3030 - 1.557E-7 * d, 273.8777 + 1.64505E-5 * d, 5.20256, 0.048498 + 4.469E-9 * d, 19.8950 + 0.0830853001 * d);
                case "saturn": return (113.6634 + 2.38980E-5 * d, 2.4886 - 1.081E-7 * d, 339.3939 + 2.97661E-5 * d, 9.55475, 0.055546 - 9.499E-9 * d, 316.9670 + 0.0334442282 * d);
                case "uranus": return (74.0005 + 1.3978E-5 * d, 0.7733 + 1.9E-8 * d, 96.6612 + 3.0565E-5 * d, 19.18171 - 1.55E-8 * d, 0.047318 + 7.45E-9 * d, 142.5905 + 0.011725806 * d);
                default: return (131.7806 + 3.0173E-5 * d, 1.7700 - 2.55E-7 * d, 272.8461 - 6.027E-6 * d, 30.05826 + 3.313E-8 * d, 0.008606 + 2.15E-9 * d, 260.2471 + 0.005995147 * d);
            }
        }

        private static double Kepler(double M, double e) {
            double E = M + e / SkyMath.Deg * Sind(M) * (1 + e * Cosd(M));
            for (int k = 0; k < 15; k++) {
                double dE = (E - e / SkyMath.Deg * Sind(E) - M) / (1 - e * Cosd(E));
                E -= dE;
                if (Math.Abs(dE) < 1e-7) break;
            }
            return E;
        }

        /// <summary>Position écliptique (de la date) sur l'orbite : x, y, z.</summary>
        private static (double x, double y, double z) Orbit(string key, double d) {
            var (N, i, w, a, e, M0) = Elements(key, d);
            double M = Rev(M0);
            double E = Kepler(M, e);
            double xv = a * (Cosd(E) - e), yv = a * Math.Sqrt(1 - e * e) * Sind(E);
            double v = Math.Atan2(yv, xv) / SkyMath.Deg, r = Math.Sqrt(xv * xv + yv * yv);
            double x = r * (Cosd(N) * Cosd(v + w) - Sind(N) * Sind(v + w) * Cosd(i));
            double y = r * (Sind(N) * Cosd(v + w) + Cosd(N) * Sind(v + w) * Cosd(i));
            double z = r * Sind(v + w) * Sind(i);
            return (x, y, z);
        }

        private static (double x, double y, double z) FromLonLat(double lon, double lat, double r) =>
            (r * Cosd(lon) * Cosd(lat), r * Sind(lon) * Cosd(lat), r * Sind(lat));

        private static (double lon, double lat, double r) ToLonLat(double x, double y, double z) =>
            (Math.Atan2(y, x) / SkyMath.Deg, Math.Atan2(z, Math.Sqrt(x * x + y * y)) / SkyMath.Deg, Math.Sqrt(x * x + y * y + z * z));

        /// <summary>Calcule tous les corps à un instant (UTC).</summary>
        public static List<SolarBody> Compute(DateTime utc) {
            double jd = SkyMath.JulianDate(utc);
            double d = jd - 2451543.5;
            double ecl = 23.4393 - 3.563E-7 * d;
            var toJ2000 = SkyMath.Precession(jd).Transpose();

            var sun = Orbit("sun", d);
            double rSun = Math.Sqrt(sun.x * sun.x + sun.y * sun.y + sun.z * sun.z);
            var list = new List<SolarBody>();

            SolarBody Make(string key, double x, double y, double z, double dist) {
                // écliptique de la date → équateur de la date
                double xe = x, ye = y * Cosd(ecl) - z * Sind(ecl), ze = y * Sind(ecl) + z * Cosd(ecl);
                var ofDate = new Vec3(xe, ye, ze).Normalized();
                var name = Array.Find(Names, n => n.key == key).name;
                double distKm = key == "moon" ? dist * EarthRadiusKm : dist * AuKm;
                return new SolarBody {
                    Key = key, Name = name, OfDate = ofDate, J2000 = toJ2000.Apply(ofDate), Distance = dist,
                    DiameterArcsec = 2 * Math.Atan(RadiusKm(key) / distKm) / SkyMath.ArcSec,
                    TypeLabel = key == "sun" ? "Étoile" : key == "moon" ? "Satellite naturel de la Terre" : "Planète",
                    Illuminated = 1
                };
            }

            // Soleil
            var sb = Make("sun", sun.x, sun.y, sun.z, rSun);
            sb.Magnitude = -26.7;
            list.Add(sb);

            // Lune, avec ses principales perturbations
            {
                var m = Orbit("moon", d);
                var (lon, lat, r) = ToLonLat(m.x, m.y, m.z);
                var es = Elements("sun", d); var em = Elements("moon", d);
                double Ms = es.M, Mm = em.M, Ls = es.w + es.M, Lm = em.N + em.w + em.M, D = Lm - Ls, F = Lm - em.N;
                lon += -1.274 * Sind(Mm - 2 * D) + 0.658 * Sind(2 * D) - 0.186 * Sind(Ms) - 0.059 * Sind(2 * Mm - 2 * D)
                       - 0.057 * Sind(Mm - 2 * D + Ms) + 0.053 * Sind(Mm + 2 * D) + 0.046 * Sind(2 * D - Ms) + 0.041 * Sind(Mm - Ms)
                       - 0.035 * Sind(D) - 0.031 * Sind(Mm + Ms) - 0.015 * Sind(2 * F - 2 * D) + 0.011 * Sind(Mm - 4 * D);
                lat += -0.173 * Sind(F - 2 * D) - 0.055 * Sind(Mm - F - 2 * D) - 0.046 * Sind(Mm + F - 2 * D)
                       + 0.033 * Sind(F + 2 * D) + 0.017 * Sind(2 * Mm + F);
                r += -0.58 * Cosd(Mm - 2 * D) - 0.46 * Cosd(2 * D);
                var p = FromLonLat(lon, lat, r);
                var mb = Make("moon", p.x, p.y, p.z, r);
                // Phase : élongation par rapport au Soleil
                double elong = Math.Acos(Math.Max(-1, Math.Min(1, mb.OfDate.Dot(sb.OfDate)))) / SkyMath.Deg;
                mb.PhaseAngleDeg = 180 - elong;
                mb.Illuminated = (1 - Cosd(elong)) / 2;
                mb.Magnitude = -12.7 + 0.026 * Math.Abs(mb.PhaseAngleDeg) + 4E-9 * Math.Pow(mb.PhaseAngleDeg, 4);
                list.Add(mb);
            }

            // Planètes
            var Mj = Elements("jupiter", d).M; var Mst = Elements("saturn", d).M; var Mu = Elements("uranus", d).M;
            foreach (var key in PlanetKeys) {
                var h = Orbit(key, d);
                if (key == "jupiter" || key == "saturn" || key == "uranus") {
                    var (lon, lat, r) = ToLonLat(h.x, h.y, h.z);
                    if (key == "jupiter") {
                        lon += -0.332 * Sind(2 * Mj - 5 * Mst - 67.6) - 0.056 * Sind(2 * Mj - 2 * Mst + 21) + 0.042 * Sind(3 * Mj - 5 * Mst + 21)
                               - 0.036 * Sind(Mj - 2 * Mst) + 0.022 * Cosd(Mj - Mst) + 0.023 * Sind(2 * Mj - 3 * Mst + 52) - 0.016 * Sind(Mj - 5 * Mst - 69);
                    } else if (key == "saturn") {
                        lon += 0.812 * Sind(2 * Mj - 5 * Mst - 67.6) - 0.229 * Cosd(2 * Mj - 4 * Mst - 2) + 0.119 * Sind(Mj - 2 * Mst - 3)
                               + 0.046 * Sind(2 * Mj - 6 * Mst - 69) + 0.014 * Sind(Mj - 3 * Mst + 32);
                        lat += -0.020 * Cosd(2 * Mj - 4 * Mst - 2) + 0.018 * Sind(2 * Mj - 6 * Mst - 49);
                    } else {
                        lon += 0.040 * Sind(Mst - 2 * Mu + 6) + 0.035 * Sind(Mst - 3 * Mu + 33) - 0.015 * Sind(Mj - Mu + 20);
                    }
                    h = FromLonLat(lon, lat, r);
                }
                double rh = Math.Sqrt(h.x * h.x + h.y * h.y + h.z * h.z);
                double gx = h.x + sun.x, gy = h.y + sun.y, gz = h.z + sun.z;
                double rg = Math.Sqrt(gx * gx + gy * gy + gz * gz);
                var pb = Make(key, gx, gy, gz, rg);
                double cosFv = (rh * rh + rg * rg - rSun * rSun) / (2 * rh * rg);
                double fv = Math.Acos(Math.Max(-1, Math.Min(1, cosFv))) / SkyMath.Deg;
                pb.PhaseAngleDeg = fv;
                pb.Illuminated = (1 + Cosd(fv)) / 2;
                double l5 = 5 * Math.Log10(rh * rg);
                switch (key) {
                    case "mercury": pb.Magnitude = -0.36 + l5 + 0.027 * fv + 2.2E-13 * Math.Pow(fv, 6); break;
                    case "venus": pb.Magnitude = -4.34 + l5 + 0.013 * fv + 4.2E-7 * Math.Pow(fv, 3); break;
                    case "mars": pb.Magnitude = -1.51 + l5 + 0.016 * fv; break;
                    case "jupiter": pb.Magnitude = -9.25 + l5 + 0.014 * fv; break;
                    case "saturn": pb.Magnitude = -9.0 + l5 + 0.044 * fv - 0.3; break; // anneaux en moyenne
                    case "uranus": pb.Magnitude = -7.15 + l5 + 0.001 * fv; break;
                    default: pb.Magnitude = -6.90 + l5 + 0.001 * fv; break;
                }
                list.Add(pb);
            }
            return list;
        }

        /// <summary>
        /// Direction apparente (repère horizontal, avant réfraction) d'un corps à un instant, parallaxe comprise
        /// pour la Lune (jusqu'à 1° près de l'horizon).
        /// </summary>
        public static Vec3 HorizonDirection(SolarBody body, Mat3 dateToHorizon) {
            var h = dateToHorizon.Apply(body.OfDate);
            if (!body.IsMoon) return h;
            // vecteur Terre-Lune en rayons terrestres, moins la position de l'observateur (vers le zénith)
            return new Vec3(h.X * body.Distance, h.Y * body.Distance, h.Z * body.Distance - 1).Normalized();
        }

        /// <summary>Un seul corps, par sa clé, à un instant donné.</summary>
        public static SolarBody ComputeOne(string key, DateTime utc) => Compute(utc).Find(b => b.Key == key);

        /// <summary>Phase de la Lune : fraction éclairée (0..1) et sens (croissante si élongation est).</summary>
        public static (double illuminated, bool waxing) MoonPhase(DateTime utc) {
            var all = Compute(utc);
            var m = all.Find(b => b.IsMoon); var s = all.Find(b => b.IsSun);
            if (m == null || s == null) return (0, true);
            double d = (m.OfDate.Lon - s.OfDate.Lon) / SkyMath.Deg;
            d = ((d % 360) + 360) % 360;
            return (m.Illuminated, d < 180);
        }

        /// <summary>Nom de la phase de la Lune.</summary>
        public static string MoonPhaseName(double k, bool waxing) {
            if (k < 0.03) return "Nouvelle lune";
            if (k > 0.97) return "Pleine lune";
            if (Math.Abs(k - 0.5) < 0.06) return waxing ? "Premier quartier" : "Dernier quartier";
            if (k < 0.5) return waxing ? "Premier croissant" : "Dernier croissant";
            return waxing ? "Gibbeuse croissante" : "Gibbeuse décroissante";
        }

        /// <summary>Recherche par nom français ou anglais (« lune », « moon », « Vénus », « venus »…).</summary>
        public static string KeyFromName(string text) {
            var q = SkySearch.Normalize(text);
            foreach (var (key, name) in Names) {
                if (SkySearch.Normalize(name) == q || key == q) return key;
            }
            return null;
        }
    }
}
