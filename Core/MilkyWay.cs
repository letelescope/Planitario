using System;
using System.IO;
using System.IO.Compression;

namespace Planitario.Core {

    /// <summary>
    /// Luminosité de la Voie lactée sur tout le ciel (grille AD/Déc J2000 au demi-degré, intégrée au code).
    /// Lue avec interpolation bilinéaire pour un rendu doux.
    /// </summary>
    public sealed class MilkyWay {

        private static readonly Lazy<MilkyWay> instance = new Lazy<MilkyWay>(() => new MilkyWay());
        public static MilkyWay Instance => instance.Value;

        private readonly byte[] grid;
        private readonly int w = MilkyWayData.Width, h = MilkyWayData.Height;

        private MilkyWay() {
            try {
                using var input = new MemoryStream(Convert.FromBase64String(MilkyWayData.Base64));
                using var gz = new GZipStream(input, CompressionMode.Decompress);
                using var ms = new MemoryStream();
                gz.CopyTo(ms);
                grid = ms.ToArray();
                if (grid.Length != w * h) grid = null;
            } catch {
                grid = null;
            }
        }

        public bool IsAvailable => grid != null;

        /// <summary>Intensité 0..1 en un point du ciel (AD et Déc J2000 en radians).</summary>
        public double Sample(double raRad, double decRad) {
            if (grid == null) return 0;
            double x = raRad / SkyMath.Deg * 2.0 - 0.5;          // 0,5° par case
            double y = (90.0 - decRad / SkyMath.Deg) * 2.0 - 0.5;
            if (y < 0) y = 0;
            if (y > h - 1) y = h - 1;
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double fx = x - x0, fy = y - y0;
            int y1 = Math.Min(h - 1, y0 + 1);
            int xa = ((x0 % w) + w) % w, xb = (xa + 1) % w;
            double v00 = grid[y0 * w + xa], v10 = grid[y0 * w + xb];
            double v01 = grid[y1 * w + xa], v11 = grid[y1 * w + xb];
            double v = (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy;
            return v / 255.0;
        }
    }
}
