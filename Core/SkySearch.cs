using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Planitario.Core {

    /// <summary>Une suggestion de la recherche : nom trouvé, précision (type, magnitude), et l'objet visé.</summary>
    public sealed class SearchHit {
        public string Label { get; set; }      // le nom qui correspond à la saisie (M 31, Andromeda Galaxy, Véga…)
        public string Detail { get; set; }     // type, autre nom, magnitude
        public string BodyKey { get; set; }    // Lune, planètes : position recalculée par la carte
        public Func<SkySelection> Make { get; set; }
        public override string ToString() => Label;
    }

    /// <summary>
    /// Recherche par nom : "M31", "m 31", "NGC 7000", "Andromeda", "Vega", "Véga", "α Lyr", "HIP 91262", "Lune", "Mars"…
    /// Insensible à la casse, aux accents et aux espaces. Fournit aussi la liste de suggestions pendant la saisie.
    /// </summary>
    public static class SkySearch {

        private sealed class Entry {
            public string Key;       // nom normalisé
            public string Display;   // nom tel qu'affiché
            public object Target;    // objet visé (pour ne proposer chaque objet qu'une fois)
            public int Rank;         // 0 = nom principal du ciel profond, 1 = nom courant, 2 = désignation, 3 = HIP
            public double Mag;
            public Func<SkySelection> Make;
            public Func<string> Detail;
        }

        private static List<Entry> index;
        private static bool indexHasDso;

        public static SkySelection Find(string query) {
            var hit = Suggest(query, 1).FirstOrDefault();
            return hit?.Make?.Invoke();
        }

        /// <summary>
        /// Suggestions pour la saisie en cours : correspondances exactes, puis débuts de nom (les plus courts et les plus
        /// brillants d'abord), puis noms qui contiennent la saisie. Chaque objet n'apparaît qu'une fois.
        /// La Lune, le Soleil et les planètes sont proposés en tête quand leur nom correspond.
        /// </summary>
        public static List<SearchHit> Suggest(string query, int max = 12) {
            var result = new List<SearchHit>();
            var q = Normalize(query);
            if (q.Length == 0) return result;

            foreach (var (key, name) in SolarSystem.Names) {
                var n = Normalize(name);
                if (n.StartsWith(q, StringComparison.Ordinal) || key.StartsWith(q, StringComparison.Ordinal)) {
                    result.Add(new SearchHit {
                        Label = name, BodyKey = key,
                        Detail = key == "sun" ? "Étoile (Soleil)" : key == "moon" ? "Satellite naturel" : "Planète"
                    });
                }
            }

            var idx = GetIndex();
            var seen = new HashSet<object>();
            void Take(IEnumerable<Entry> entries) {
                foreach (var e in entries) {
                    if (result.Count >= max) return;
                    if (!seen.Add(e.Target)) continue;
                    result.Add(new SearchHit { Label = e.Display, Detail = e.Detail(), Make = e.Make });
                }
            }
            Take(idx.Where(e => e.Key == q).OrderBy(e => e.Rank).ThenBy(e => e.Mag));
            Take(idx.Where(e => e.Key.Length > q.Length && e.Key.StartsWith(q, StringComparison.Ordinal))
                    .OrderBy(e => e.Key.Length).ThenBy(e => e.Rank).ThenBy(e => e.Mag).Take(max * 4));
            if (q.Length >= 3) {
                Take(idx.Where(e => !e.Key.StartsWith(q, StringComparison.Ordinal) && e.Key.Contains(q))
                        .OrderBy(e => e.Key.Length).ThenBy(e => e.Mag).Take(max * 4));
            }
            return result.Count > max ? result.GetRange(0, max) : result;
        }

        private static List<Entry> GetIndex() {
            var dsoCat = DsoCatalog.Instance;
            if (index != null && (indexHasDso || !dsoCat.IsLoaded)) return index;

            var list = new List<Entry>();
            var stars = StarCatalog.Instance;
            for (int i = 0; i < stars.Count; i++) {
                int k = i;
                object target = k; // l'index de l'étoile sert d'identité
                string StarDetail() {
                    var other = !string.IsNullOrEmpty(stars.ProperName[k]) && !string.IsNullOrEmpty(stars.Designation[k]) ? stars.Designation[k] + " · " : "";
                    return $"{other}Étoile, mag {stars.Mag[k]:0.0}";
                }
                if (!string.IsNullOrEmpty(stars.ProperName[i]))
                    list.Add(new Entry { Key = Normalize(stars.ProperName[i]), Display = stars.ProperName[i], Target = target, Rank = 1, Mag = stars.Mag[i], Make = () => SkySelection.FromStar(stars, k), Detail = StarDetail });
                if (!string.IsNullOrEmpty(stars.Designation[i]))
                    list.Add(new Entry { Key = Normalize(stars.Designation[i]), Display = stars.Designation[i], Target = target, Rank = 2, Mag = stars.Mag[i], Make = () => SkySelection.FromStar(stars, k), Detail = StarDetail });
                list.Add(new Entry { Key = "hip" + stars.Hip[i], Display = $"HIP {stars.Hip[i]}", Target = target, Rank = 3, Mag = stars.Mag[i], Make = () => SkySelection.FromStar(stars, k), Detail = StarDetail });
            }
            foreach (var d in dsoCat.Entries) {
                var entry = d;
                double mag = double.IsNaN(d.Magnitude) ? 20 : d.Magnitude;
                string DsoDetail(string shown) {
                    var parts = new List<string>();
                    if (shown != entry.Label) parts.Add(entry.Label);
                    else if (!string.IsNullOrEmpty(entry.CommonName)) parts.Add(entry.CommonName);
                    parts.Add(DsoCatalog.TypeLabel(entry.Type));
                    if (!double.IsNaN(entry.Magnitude)) parts.Add($"mag {entry.Magnitude:0.0}");
                    return string.Join(" · ", parts);
                }
                list.Add(new Entry { Key = Normalize(d.Label), Display = d.Label, Target = entry, Rank = 0, Mag = mag, Make = () => SkySelection.FromDso(entry), Detail = () => DsoDetail(entry.Label) });
                foreach (var a in d.Aliases) {
                    if (a == d.Label) continue;
                    var alias = a;
                    list.Add(new Entry { Key = Normalize(a), Display = a, Target = entry, Rank = 1, Mag = mag, Make = () => SkySelection.FromDso(entry), Detail = () => DsoDetail(alias) });
                }
            }
            index = list;
            indexHasDso = dsoCat.IsLoaded;
            return index;
        }

        public static string Normalize(string s) {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            var decomposed = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(decomposed.Length);
            foreach (var c in decomposed) {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsWhiteSpace(c) || c == '_') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
