using System;

namespace Planitario.Core {

    /// <summary>
    /// Réglages du retournement au méridien (minutes), repris du profil NINA :
    /// la séquence s'arrête « PauseBefore » minutes avant le méridien, et le retournement a lieu
    /// entre « MinAfter » et « MaxAfter » minutes après le passage.
    /// </summary>
    public readonly struct FlipSettings {
        public readonly double PauseBefore, MinAfter, MaxAfter;

        public FlipSettings(double pauseBefore, double minAfter, double maxAfter) {
            PauseBefore = Math.Max(0, pauseBefore);
            MinAfter = Math.Max(0, minAfter);
            MaxAfter = Math.Max(MinAfter, maxAfter);
        }

        /// <summary>Valeurs par défaut de NINA (5 et 10 minutes après le méridien, sans pause).</summary>
        public static FlipSettings Default => new FlipSettings(0, 5, 10);

        /// <summary>Début de l'interruption autour du méridien (pause ou délai minimal).</summary>
        public DateTime StartUtc(DateTime transitUtc) =>
            PauseBefore > 0 ? transitUtc.AddMinutes(-PauseBefore) : transitUtc.AddMinutes(MinAfter);

        /// <summary>Fin du créneau : au plus tard à ce moment, la monture a retourné.</summary>
        public DateTime EndUtc(DateTime transitUtc) => transitUtc.AddMinutes(MaxAfter);
    }
}
