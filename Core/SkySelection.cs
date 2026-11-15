using System;

namespace Planitario.Core {

    public enum SkySelectionKind { Star, DeepSky, SolarSystem, Point }

    /// <summary>Objet sélectionné sur la carte (étoile ou objet du ciel profond).</summary>
    public sealed class SkySelection {
        public SkySelectionKind Kind { get; }
        public int StarIndex { get; } = -1;
        public DsoEntry Dso { get; }

        /// <summary>Clé du corps du système solaire (sun, moon, mars…), sinon null. Sa position change avec le temps.</summary>
        public string BodyKey { get; private set; }

        public string Name { get; }
        public string TypeCode { get; }
        public double RaRad { get; }
        public double DecRad { get; }
        public Vec3 J2000 { get; }
        public double Magnitude { get; }

        private SkySelection(SkySelectionKind kind, int starIndex, DsoEntry dso, string name, string type,
                             double ra, double dec, Vec3 j2000, double mag) {
            Kind = kind; StarIndex = starIndex; Dso = dso; Name = name; TypeCode = type;
            RaRad = ra; DecRad = dec; J2000 = j2000; Magnitude = mag;
        }

        public static SkySelection FromStar(StarCatalog cat, int i) =>
            new SkySelection(SkySelectionKind.Star, i, null, cat.DisplayName(i), "star",
                             cat.RaRad[i], cat.DecRad[i], cat.J2000[i], cat.Mag[i]);

        public static SkySelection FromDso(DsoEntry d) =>
            new SkySelection(SkySelectionKind.DeepSky, -1, d, d.Label, d.Type, d.RaRad, d.DecRad, d.J2000, d.Magnitude);

        /// <summary>Corps du système solaire ; j2000 = direction vue depuis le lieu (parallaxe comprise pour la Lune).</summary>
        public static SkySelection FromBody(SolarBody b, Vec3 j2000) =>
            new SkySelection(SkySelectionKind.SolarSystem, -1, null, b.Name, b.Key, j2000.Lon, j2000.Lat, j2000, b.Magnitude) { BodyKey = b.Key };

        /// <summary>Point libre du ciel (par exemple le centre d'une image résolue par astrométrie).</summary>
        public static SkySelection FromPoint(string name, Vec3 j2000) =>
            new SkySelection(SkySelectionKind.Point, -1, null, name, string.Empty, j2000.Lon, j2000.Lat, j2000, double.NaN);

        public bool IsMoving => BodyKey != null;

        public bool SameAs(SkySelection other) =>
            other != null && other.Kind == Kind && other.StarIndex == StarIndex && ReferenceEquals(other.Dso, Dso) && other.BodyKey == BodyKey
            && (Kind != SkySelectionKind.Point || (other.Name == Name && other.J2000.Dot(J2000) > 0.9999999999));
    }
}
