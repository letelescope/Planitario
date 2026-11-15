using NINA.Astrometry;
using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Planitario.Core {

    /// <summary>Objet du ciel profond, version allégée pour le dessin.</summary>
    public sealed class DsoEntry {
        public string Id;
        public string Label;          // nom court affiché sur la carte (M 31, NGC 7000…)
        public string CommonName;     // nom usuel (Andromeda Galaxy…), peut être vide
        public string[] Aliases;
        public string Type;           // code NINA (GALXY, PLNNB…)
        public double RaRad, DecRad;
        public Vec3 J2000;
        public double Magnitude;      // NaN si inconnue (79,9 / 99,9 / absente dans la base de NINA)
        public double SurfaceBrightness; // mag/arcsec², NaN si inconnue
        public double SizeMaxArcsec;  // NaN si inconnue
        public double SizeMinArcsec;  // NaN si inconnue
        public double PositionAngleDeg; // NaN si inconnue
        public bool IsMessier;
    }

    /// <summary>
    /// Objets du ciel profond lus dans la base de NINA (la même que l'Atlas du ciel).
    /// Chargés une fois, en arrière-plan, à la première ouverture de la carte.
    /// </summary>
    public sealed class DsoCatalog {

        public static DsoCatalog Instance { get; } = new DsoCatalog();

        public IReadOnlyList<DsoEntry> Entries { get; private set; } = Array.Empty<DsoEntry>();
        public bool IsLoaded { get; private set; }
        public event EventHandler Loaded;

        private Task loading;

        // Types sans intérêt pour le cadrage (étoiles simples, objets inexistants)
        private static readonly HashSet<string> SkippedTypes = new HashSet<string> {
            "1STAR", "2STAR", "3STAR", "4STAR", "NONEX", "QUASR"
        };

        public Task EnsureLoadedAsync() {
            lock (this) {
                return loading ??= Task.Run(Load);
            }
        }

        private async Task Load() {
            try {
                var db = new DatabaseInteraction();
                var dsos = await db.GetDeepSkyObjects(string.Empty, null,
                    new DatabaseInteraction.DeepSkyObjectSearchParams(), CancellationToken.None);

                var list = new List<DsoEntry>(dsos.Count);
                foreach (var d in dsos) {
                    if (d.Coordinates == null) continue;
                    if (d.DSOType != null && SkippedTypes.Contains(d.DSOType)) continue;

                    var aliases = (d.AlsoKnownAs ?? new List<string>()).Where(a => !string.IsNullOrWhiteSpace(a)).ToArray();
                    var e = new DsoEntry {
                        Id = d.Id,
                        Aliases = aliases,
                        Type = d.DSOType ?? string.Empty,
                        RaRad = d.Coordinates.RADegrees * SkyMath.Deg,
                        DecRad = d.Coordinates.Dec * SkyMath.Deg,
                        // La base de NINA met 79,9 (nébuleuses obscures) ou 99,9 quand la magnitude est inconnue
                        Magnitude = d.Magnitude.HasValue && d.Magnitude.Value < 50 ? d.Magnitude.Value : double.NaN,
                        SurfaceBrightness = d.SurfaceBrightness.HasValue && d.SurfaceBrightness.Value > 0 && d.SurfaceBrightness.Value < 50 ? d.SurfaceBrightness.Value : double.NaN,
                        SizeMaxArcsec = d.Size ?? double.NaN,
                        SizeMinArcsec = d.SizeMin ?? d.Size ?? double.NaN,
                        PositionAngleDeg = d.PositionAngle != null ? d.PositionAngle.Degree : double.NaN,
                    };
                    e.J2000 = Vec3.FromSpherical(e.RaRad, e.DecRad);
                    e.IsMessier = aliases.Any(IsMessierName);
                    e.Label = ChooseLabel(aliases, d.Id);
                    e.CommonName = ChooseCommonName(aliases, e.Label);
                    list.Add(e);
                }

                // Les plus brillants d'abord ; magnitude inconnue à la fin
                list.Sort((a, b) => (double.IsNaN(a.Magnitude) ? 99 : a.Magnitude).CompareTo(double.IsNaN(b.Magnitude) ? 99 : b.Magnitude));
                Entries = list;
                IsLoaded = true;
                Logger.Info($"Planitario : {list.Count} objets du ciel profond chargés depuis la base de NINA");
            } catch (Exception ex) {
                Logger.Error($"Planitario : échec du chargement des objets du ciel profond : {ex.Message}");
                IsLoaded = true;
            }
            Loaded?.Invoke(this, EventArgs.Empty);
        }

        // "M 31" est un Messier ; "M 1-67" (Minkowski, nébuleuse planétaire) n'en est pas un
        private static readonly Regex MessierRegex = new Regex(@"^M \d{1,3}$", RegexOptions.Compiled);

        public static bool IsMessierName(string alias) => MessierRegex.IsMatch(alias);

        /// <summary>Préférence : Messier, puis NGC, IC, Caldwell, Sharpless, Barnard, autres.</summary>
        private static string ChooseLabel(string[] aliases, string id) {
            var messier = aliases.FirstOrDefault(IsMessierName);
            if (messier != null) return messier;
            string[] order = { "NGC ", "IC ", "Caldwell ", "Sh ", "Barnard ", "LDN ", "LBN ", "Abell ", "PK ", "Collinder ", "Melotte " };
            foreach (var prefix in order) {
                var hit = aliases.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal));
                if (hit != null) return hit;
            }
            return aliases.OrderBy(a => a.Length).FirstOrDefault() ?? id;
        }

        /// <summary>Le nom usuel est un alias sans préfixe de catalogue (catalogue "NAME" dans la base) ; on prend le plus long.</summary>
        private static string ChooseCommonName(string[] aliases, string label) {
            string[] catalogues = { "M ", "NGC ", "IC ", "UGC ", "ESO ", "MCG ", "PK ", "Barnard ", "Ruprecht ", "ZwG ", "Henize ",
                "LDN ", "Collinder ", "Abell ", "LBN ", "Berkeley ", "NPM1G ", "Sh ", "K ", "Caldwell ", "Melotte ", "PGC ", "Arp ", "vdB ", "Cr " };
            return aliases
                .Where(a => a != label && !catalogues.Any(c => a.StartsWith(c, StringComparison.Ordinal)))
                .OrderByDescending(a => a.Length)
                .FirstOrDefault() ?? string.Empty;
        }

        public static string TypeLabel(string type) {
            switch (type) {
                case "GALXY": return "Galaxie";
                case "GX+DN": return "Galaxie avec nébuleuse";
                case "GALCL": return "Amas de galaxies";
                case "PLNNB": return "Nébuleuse planétaire";
                case "BRTNB": return "Nébuleuse brillante";
                case "DRKNB": return "Nébuleuse obscure";
                case "CL+NB": return "Amas et nébuleuse";
                case "OPNCL": return "Amas ouvert";
                case "GLOCL": return "Amas globulaire";
                case "ASTER": return "Astérisme";
                case "SNREM": return "Rémanent de supernova";
                case "LMCOC": return "Amas ouvert (Grand Nuage de Magellan)";
                case "LMCGC": return "Amas globulaire (Grand Nuage de Magellan)";
                case "LMCCN": return "Amas et nébuleuse (Grand Nuage de Magellan)";
                case "LMCDN": return "Nébuleuse (Grand Nuage de Magellan)";
                case "SMCOC": return "Amas ouvert (Petit Nuage de Magellan)";
                case "SMCGC": return "Amas globulaire (Petit Nuage de Magellan)";
                case "SMCCN": return "Amas et nébuleuse (Petit Nuage de Magellan)";
                case "SMCDN": return "Nébuleuse (Petit Nuage de Magellan)";
                default: return string.IsNullOrEmpty(type) ? "Objet du ciel profond" : type;
            }
        }

        /// <summary>Famille de dessin : 0 galaxie, 1 nébuleuse, 2 planétaire, 3 amas, 4 nébuleuse obscure.</summary>
        public static int Family(string type) {
            switch (type) {
                case "GALXY": case "GX+DN": case "GALCL": return 0;
                case "BRTNB": case "CL+NB": case "SNREM": case "LMCDN": case "SMCDN": case "LMCCN": case "SMCCN": return 1;
                case "PLNNB": return 2;
                case "DRKNB": return 4;
                default: return 3;
            }
        }
    }
}
