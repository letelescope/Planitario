using System;

namespace Planitario.Core {

    /// <summary>
    /// Vue du ciel en projection stéréographique, orientée en altitude/azimut (zénith en haut).
    /// La projection stéréographique conserve les formes : les constellations restent reconnaissables
    /// même en grand champ, comme dans Stellarium.
    /// </summary>
    public sealed class SkyView {

        public const double MinFov = 0.5 * SkyMath.Deg;
        // Au-delà de 180° de champ horizontal, on voit tout le ciel : vers 230-250° (selon les proportions
        // de la fenêtre), le cercle de l'horizon tient entièrement dans la hauteur de la fenêtre, zénith au centre.
        public const double MaxFov = 270.0 * SkyMath.Deg;
        private const double WideFov = 170.0 * SkyMath.Deg;
        private const double MaxAlt = 89.5 * SkyMath.Deg;

        private double az = 180 * SkyMath.Deg;  // regard vers le sud
        private double alt = 35 * SkyMath.Deg;
        private double fov = 90 * SkyMath.Deg;  // champ horizontal

        public double Az { get => az; set { az = Wrap2Pi(value); Update(); } }
        public double Alt { get => alt; set { alt = Math.Max(-MaxAlt, Math.Min(MaxAlt, value)); Update(); } }
        public double Fov {
            get => fov;
            set {
                double old = fov;
                fov = Math.Max(MinFov, Math.Min(MaxFov, value));
                // Dézoom au-delà du grand champ : la vue se relève progressivement vers le zénith,
                // pour que le ciel entier finisse centré dans la fenêtre
                if (fov > old && fov > WideFov) {
                    double t = Math.Min(1, (fov - Math.Max(old, WideFov)) / (MaxFov - WideFov) * 2.5);
                    alt += (MaxAlt - alt) * t;
                }
                Update();
            }
        }

        public double Width { get; private set; } = 800;
        public double Height { get; private set; } = 600;

        /// <summary>Pixels (DIP) par unité de projection.</summary>
        public double Scale { get; private set; }

        // Base de la vue dans le repère horizontal
        private Vec3 forward, right, up;

        public SkyView() { Update(); }

        public void SetSize(double width, double height) {
            Width = Math.Max(1, width);
            Height = Math.Max(1, height);
            Update();
        }

        private void Update() {
            forward = Vec3.FromSpherical(az, alt);
            right = new Vec3(-Math.Sin(az), Math.Cos(az), 0);
            up = new Vec3(-Math.Sin(alt) * Math.Cos(az), -Math.Sin(alt) * Math.Sin(az), Math.Cos(alt));
            Scale = (Width / 2.0) / (2.0 * Math.Tan(fov / 4.0));
        }

        public Vec3 Center => forward;

        /// <summary>Projette une direction horizontale sur l'écran. Faux si elle est derrière l'observateur.</summary>
        public bool Project(in Vec3 h, out double x, out double y) {
            double c = h.X * forward.X + h.Y * forward.Y + h.Z * forward.Z;
            if (c < -0.98) { x = y = 0; return false; }
            double k = 2.0 / (1.0 + c);
            double px = k * (h.X * right.X + h.Y * right.Y + h.Z * right.Z);
            double py = k * (h.X * up.X + h.Y * up.Y + h.Z * up.Z);
            x = Width / 2.0 + px * Scale;
            y = Height / 2.0 - py * Scale;
            return true;
        }

        /// <summary>Direction horizontale correspondant à un point de l'écran.</summary>
        public Vec3 Unproject(double x, double y) {
            double px = (x - Width / 2.0) / Scale;
            double py = (Height / 2.0 - y) / Scale;
            double rho2 = px * px + py * py;
            double d = 4.0 + rho2;
            return ((4.0 - rho2) / d) * forward + (4.0 * px / d) * right + (4.0 * py / d) * up;
        }

        /// <summary>Déplace la vue pour que le point de ciel sous 'from' passe sous 'to' (glisser à la souris).</summary>
        public void Drag(double fromX, double fromY, double toX, double toY) {
            var a = Unproject(fromX, fromY);
            var b = Unproject(toX, toY);
            double dAz = WrapPi(Math.Atan2(b.Y, b.X) - Math.Atan2(a.Y, a.X));
            double dAlt = b.Lat - a.Lat;
            az = Wrap2Pi(az - dAz);
            alt = Math.Max(-MaxAlt, Math.Min(MaxAlt, alt - dAlt));
            Update();
        }

        /// <summary>Zoom en gardant fixe le point de ciel sous le curseur.</summary>
        public void ZoomAt(double factor, double x, double y) {
            var before = Unproject(x, y);
            Fov = fov * factor;
            if (fov > WideFov) return;   // très grand champ : la vue se recentre vers le zénith (voir Fov)
            var after = Unproject(x, y);
            double dAz = WrapPi(Math.Atan2(after.Y, after.X) - Math.Atan2(before.Y, before.X));
            az = Wrap2Pi(az - dAz);
            alt = Math.Max(-MaxAlt, Math.Min(MaxAlt, alt - (after.Lat - before.Lat)));
            Update();
        }

        /// <summary>Centre la vue sur une direction horizontale.</summary>
        public void CenterOn(Vec3 h) {
            az = Wrap2Pi(Math.Atan2(h.Y, h.X));
            alt = Math.Max(-MaxAlt, Math.Min(MaxAlt, h.Lat));
            Update();
        }

        private static double Wrap2Pi(double a) { a %= 2 * Math.PI; return a < 0 ? a + 2 * Math.PI : a; }

        private static double WrapPi(double a) {
            a = Wrap2Pi(a);
            return a > Math.PI ? a - 2 * Math.PI : a;
        }
    }
}
