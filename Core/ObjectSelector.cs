using System;
using System.Collections.Generic;
using System.Linq;

namespace Planitario.Core {

    /// <summary>Une ligne de la sélection d'objets.</summary>
    public sealed class SelectionCandidate {
        public DsoEntry Dso { get; set; }
        public string Name { get; set; }
        public string FieldText { get; set; }        // « 85 % (2,5° × 0,9°) »
        public string MagnitudeText { get; set; }
        public string SurfaceText { get; set; }      // brillance de surface, mag/arcsec²
        public string MaxAltText { get; set; }       // hauteur maximale pendant la nuit
        public string TransitText { get; set; }      // heure du passage au méridien
        public string DurationText { get; set; }     // durée au-dessus de la hauteur minimale
        public string MoonText { get; set; }         // distance minimale à la Lune levée
        public double Fill { get; set; }
        public TimeSpan Visible { get; set; }
        public bool IsMessier { get; set; }
        public long Popularity { get; set; }          // consultations Wikipédia sur 12 mois (0 : inconnues)
        public string PopularityText { get; set; }
        public double MaxAltDeg { get; set; }
        public DateTime TransitUtc { get; set; }
        public double MoonDistDeg { get; set; }        // +∞ si la Lune est couchée pendant la visibilité
        public int Panels { get; set; } = 1;           // panneaux nécessaires pour couvrir l'objet
        public string MosaicText { get; set; }         // « 2 × 2 », vide si un seul panneau suffit
    }

    /// <summary>Réglages de l'outil, modifiables dans sa fenêtre.</summary>
    public sealed class SelectionOptions {
        public double MinAltitudeDeg { get; set; } = 30;
        public double MinFillPercent { get; set; } = 15;
        public bool AvoidMoon { get; set; } = true;
        public double MoonMinDistanceDeg { get; set; } = 30;
        /// <summary>Durée minimale au-dessus de la hauteur minimale pendant la nuit (heures, 1 à 10).</summary>
        public int MinVisibilityHours { get; set; } = 1;
        public bool Galaxies { get; set; } = true;
        public bool Nebulae { get; set; } = true;
        public bool PlanetaryNebulae { get; set; } = true;
        public bool Clusters { get; set; } = true;
        public bool DarkNebulae { get; set; } = true;

        /// <summary>
        /// Bande étroite (Hα, OIII, SII) : seulement les objets qui émettent dans ces raies (nébuleuses en émission,
        /// rémanents, planétaires). Utile quand la Lune est forte.
        /// </summary>
        public bool NarrowbandOnly { get; set; }

        /// <summary>Garder aussi les objets plus grands que le champ (la colonne Mosaïque dit combien de panneaux il faut).</summary>
        public bool IncludeLarger { get; set; }

        /// <summary>Un seul panneau (cadre caméra) et recouvrement des panneaux, pour la mosaïque nécessaire.</summary>
        public double PanelWidthDeg { get; set; }
        public double PanelHeightDeg { get; set; }
        public double PanelOverlap { get; set; } = 0.2;


        public bool AcceptsFamily(int family) {
            switch (family) {
                case 0: return Galaxies;
                case 1: return Nebulae;
                case 2: return PlanetaryNebulae;
                case 4: return DarkNebulae;
                default: return Clusters;
            }
        }
    }

    /// <summary>
    /// Outil « Sélection d'objets » : objets du ciel profond pertinents pour l'astrophoto avec le matériel du profil.
    /// Critères : tient dans le champ (cadre ou mosaïque) et le remplit assez, magnitude connue (sauf nébuleuses),
    /// assez haut assez longtemps pendant la nuit, pas trop près de la Lune levée.
    /// Tous les objets retenus sont renvoyés ; la fenêtre les trie selon la colonne choisie.
    /// </summary>
    public static class ObjectSelector {

        /// <summary>Durée minimale par défaut au-dessus de la hauteur minimale (réglable dans la fenêtre).</summary>
        public static readonly TimeSpan MinimumVisibility = TimeSpan.FromHours(1);

        private const int StepMinutes = 10;


        /// <summary>
        /// Types sans magnitude connue que l'on garde : nébuleuses en émission ou par réflexion, rémanents,
        /// amas avec nébuleuse, nébuleuses obscures. Pour eux la magnitude totale n'a guère de sens
        /// (beaucoup de Sharpless, IC 2177, NGC 7822… sont à 99,9 dans la base de NINA).
        /// </summary>
        private static readonly HashSet<string> NebulaTypes = new HashSet<string> {
            "BRTNB", "CL+NB", "SNREM", "GX+DN", "DRKNB", "LMCDN", "SMCDN", "LMCCN", "SMCCN"
        };

        /// <summary>Types qui émettent dans les raies Hα, OIII ou SII (les nébuleuses par réflexion sont classées avec, faute de distinction dans la base).</summary>
        public static readonly HashSet<string> EmissionTypes = new HashSet<string> {
            "BRTNB", "CL+NB", "SNREM", "PLNNB", "LMCDN", "SMCDN", "LMCCN", "SMCCN"
        };

        public static List<SelectionCandidate> Compute(SelectionOptions options, double fieldWidthDeg, double fieldHeightDeg,
                                                       DateTime nightStartUtc, DateTime nightEndUtc,
                                                       double latDeg, double lonDeg, Func<double, double> horizonAlt) {
            var result = new List<SelectionCandidate>();
            var dsos = DsoCatalog.Instance.Entries;
            if (dsos == null || dsos.Count == 0 || nightEndUtc <= nightStartUtc) return result;

            double fieldMax = Math.Max(fieldWidthDeg, fieldHeightDeg) * 3600;   // secondes d'arc
            double fieldMin = Math.Min(fieldWidthDeg, fieldHeightDeg) * 3600;
            double lat = latDeg * SkyMath.Deg;
            double minAlt = options.MinAltitudeDeg * SkyMath.Deg;
            double moonLimit = Math.Cos(options.MoonMinDistanceDeg * SkyMath.Deg);

            // Instants de la nuit : matrices date → horizon et position de la Lune, calculées une seule fois
            var instants = new List<(DateTime t, Mat3 m, Vec3 moonOfDate, bool moonUp, double moonIllum)>();
            for (var t = nightStartUtc; t <= nightEndUtc; t = t.AddMinutes(StepMinutes)) {
                var m = NightPlanner.DateToHorizon(t, latDeg, lonDeg);
                var moon = SolarSystem.ComputeOne("moon", t);
                bool up = moon != null && SolarSystem.HorizonDirection(moon, m).Z > 0;
                instants.Add((t, m, moon?.OfDate ?? new Vec3(0, 0, 1), up, moon?.Illuminated ?? 0));
            }
            var precession = SkyMath.Precession(SkyMath.JulianDate(nightStartUtc));
            DateTime middle = nightStartUtc + TimeSpan.FromTicks((nightEndUtc - nightStartUtc).Ticks / 2);

            foreach (var d in dsos) {
                // Type demandé ?
                int family = DsoCatalog.Family(d.Type);
                if (!options.AcceptsFamily(family)) continue;
                if (options.NarrowbandOnly && !EmissionTypes.Contains(d.Type)) continue;

                // Magnitude inconnue : seulement les nébuleuses (règle nuancée)
                if (double.IsNaN(d.Magnitude) && !NebulaTypes.Contains(d.Type)) continue;

                // Tient dans le champ : grand axe ≤ grand côté et petit axe ≤ petit côté (la rotation est réglable)
                if (double.IsNaN(d.SizeMaxArcsec) || d.SizeMaxArcsec <= 0) continue;
                double sMax = d.SizeMaxArcsec, sMin = double.IsNaN(d.SizeMinArcsec) ? sMax : d.SizeMinArcsec;
                bool tooLarge = sMax > fieldMax || sMin > fieldMin;
                if (tooLarge && !options.IncludeLarger) continue;

                // Remplit assez le champ
                double fill = sMax / fieldMax;
                if (fill * 100 < options.MinFillPercent) continue;

                // Peut-il monter assez haut à cette latitude ? (tri rapide)
                double culmination = Math.PI / 2 - Math.Abs(lat - d.DecRad);
                if (culmination < minAlt) continue;

                // Durée au-dessus de la hauteur minimale (et de l'horizon local), hauteur maximale, Lune
                var ofDate = precession.Apply(d.J2000);
                int count = 0;
                double bestAlt = -Math.PI / 2;
                double closestMoonCos = -1;   // cosinus de la plus petite distance à la Lune levée
                foreach (var inst in instants) {
                    var h = inst.m.Apply(ofDate);
                    double alt = h.Lat;
                    if (alt > bestAlt) bestAlt = alt;
                    if (alt <= minAlt || alt <= horizonAlt(Math.Atan2(h.Y, h.X))) continue;
                    count++;
                    if (inst.moonUp) {
                        double c = inst.moonOfDate.Dot(ofDate);
                        if (c > closestMoonCos) closestMoonCos = c;
                    }
                }
                var visible = TimeSpan.FromMinutes(count * StepMinutes);
                if (visible < TimeSpan.FromHours(Math.Max(1, options.MinVisibilityHours))) continue;

                // Trop près de la Lune pendant qu'on peut l'observer ?
                bool moonSeen = closestMoonCos > -1;
                if (options.AvoidMoon && moonSeen && closestMoonCos > moonLimit) continue;

                int panels = PanelsNeeded(sMax / 3600, sMin / 3600, options, out string mosaicText);
                result.Add(new SelectionCandidate {
                    Dso = d,
                    Name = string.IsNullOrEmpty(d.CommonName) ? d.Label : $"{d.Label} – {d.CommonName}",
                    Fill = fill,
                    FieldText = $"{fill * 100:0} % ({FormatSize(sMax)} × {FormatSize(sMin)})",
                    MagnitudeText = double.IsNaN(d.Magnitude) ? "–" : d.Magnitude.ToString("0.0"),
                    SurfaceText = double.IsNaN(d.SurfaceBrightness) ? "–" : d.SurfaceBrightness.ToString("0.0"),
                    MaxAltText = $"{bestAlt / SkyMath.Deg:0}°",
                    TransitText = NightPlanner.TransitUtc(ofDate, middle, lonDeg).ToLocalTime().ToString("HH'h'mm"),
                    Visible = visible,
                    DurationText = $"{(int)visible.TotalHours} h {visible.Minutes:00}",
                    MoonText = moonSeen ? $"{Math.Acos(Math.Max(-1, Math.Min(1, closestMoonCos))) / SkyMath.Deg:0}°" : "couchée",
                    IsMessier = d.IsMessier,
                    MaxAltDeg = bestAlt / SkyMath.Deg,
                    TransitUtc = NightPlanner.TransitUtc(ofDate, middle, lonDeg),
                    Panels = panels,
                    MosaicText = mosaicText,
                    MoonDistDeg = moonSeen ? Math.Acos(Math.Max(-1, Math.Min(1, closestMoonCos))) / SkyMath.Deg : double.PositiveInfinity,
                    Popularity = Popularity.Of(d),
                });
                result[result.Count - 1].PopularityText = Popularity.Format(result[result.Count - 1].Popularity);
            }

            // Tous les objets retenus ; l'ordre est choisi dans la fenêtre (clic sur un titre de colonne)
            return result;
        }

        /// <summary>
        /// Panneaux nécessaires pour couvrir un objet (grand axe, petit axe en degrés) avec le cadre caméra seul,
        /// en essayant les deux orientations ; « 3 × 2 » = 3 panneaux le long du grand axe.
        /// </summary>
        private static int PanelsNeeded(double majorDeg, double minorDeg, SelectionOptions o, out string text) {
            text = string.Empty;
            double pw = Math.Max(o.PanelWidthDeg, o.PanelHeightDeg), ph = Math.Min(o.PanelWidthDeg, o.PanelHeightDeg);
            if (pw <= 0 || ph <= 0) return 1;
            double step = 1 - Math.Max(0, Math.Min(0.9, o.PanelOverlap));
            int N(double size, double panel) => size <= panel ? 1 : (int)Math.Ceiling((size - panel) / (panel * step) - 1e-9) + 1;
            int a1 = N(majorDeg, pw), b1 = N(minorDeg, ph);   // grand axe le long du grand côté
            int a2 = N(majorDeg, ph), b2 = N(minorDeg, pw);   // ou le long du petit côté
            int na, nb;
            if (a1 * b1 <= a2 * b2) { na = a1; nb = b1; } else { na = a2; nb = b2; }
            if (na * nb > 1) text = $"{na} × {nb}";
            return na * nb;
        }

        private static string FormatSize(double arcsec) =>
            arcsec >= 3600 ? $"{arcsec / 3600:0.0}°" : arcsec >= 120 ? $"{arcsec / 60:0}'" : $"{arcsec:0}\"";
    }
}
