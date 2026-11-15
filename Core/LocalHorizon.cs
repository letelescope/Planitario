using NINA.Core.Model;
using System;

namespace Planitario.Core {

    /// <summary>
    /// Horizon local (fichier .hrz déclaré dans le profil NINA), mis en table tous les 0,1° d'azimut
    /// pour pouvoir le consulter pour chaque étoile sans ralentir le dessin.
    /// </summary>
    public sealed class LocalHorizon {

        private const int Steps = 3600;
        private readonly double[] altRad = new double[Steps];

        public bool HasData { get; }
        public double MaxAltitudeRad { get; }

        public LocalHorizon(CustomHorizon horizon) {
            if (horizon == null) return;
            try {
                double max = 0;
                for (int i = 0; i < Steps; i++) {
                    double a = horizon.GetAltitude(i * 0.1) * SkyMath.Deg;
                    altRad[i] = a;
                    if (a > max) max = a;
                }
                MaxAltitudeRad = max;
                HasData = true;
            } catch {
                HasData = false;
            }
        }

        /// <summary>Altitude de l'horizon (radians) pour un azimut en radians (depuis le nord, vers l'est).</summary>
        public double AltitudeAt(double azRad) {
            if (!HasData) return 0;
            double deg = azRad / SkyMath.Deg;
            deg %= 360;
            if (deg < 0) deg += 360;
            double f = deg * 10;
            int i0 = (int)f;
            int i1 = (i0 + 1) % Steps;
            double t = f - i0;
            return altRad[i0 % Steps] * (1 - t) + altRad[i1] * t;
        }

        /// <summary>Une direction horizontale (nord, est, zénith) est-elle sous l'horizon local ?</summary>
        public bool IsBelow(in Vec3 h) {
            if (!HasData) return h.Z < 0;
            if (h.Z > Math.Sin(MaxAltitudeRad)) return false; // au-dessus du point le plus haut : rien à calculer
            double az = Math.Atan2(h.Y, h.X);
            return h.Lat < Math.Max(0, AltitudeAt(az));
        }
    }
}
