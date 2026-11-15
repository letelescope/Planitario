using NINA.Core.Utility;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

namespace Planitario.Core {

    /// <summary>
    /// Popularité des objets : consultations de leur page Wikipédia (en anglais) sur 12 mois,
    /// générées par Data/build_popularity.py et incorporées à la DLL (popularity.csv.gz).
    /// Sans ce fichier, la popularité est simplement indisponible.
    /// </summary>
    public static class Popularity {

        private static Dictionary<string, long> views;
        private static readonly object gate = new object();

        public static bool IsAvailable { get { Load(); return views.Count > 0; } }

        /// <summary>Clé de recherche : lettres et chiffres en majuscules (« NGC 224 » → « NGC224 », « Sh2-155 » → « SH2155 »).</summary>
        public static string Normalize(string s) {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
            var k = sb.ToString();
            // « MESSIER31 » → « M31 », « CALDWELL33 » → « C33 », « BARNARD33 » → « B33 »
            if (k.StartsWith("MESSIER")) k = "M" + k.Substring(7);
            else if (k.StartsWith("CALDWELL")) k = "C" + k.Substring(8);
            else if (k.StartsWith("BARNARD")) k = "B" + k.Substring(7);
            else if (k.StartsWith("SH2")) k = "SH2" + k.Substring(3).TrimStart('0');
            // Zéros en tête du numéro : « NGC0224 » → « NGC224 »
            int i = 0;
            while (i < k.Length && char.IsLetter(k[i])) i++;
            if (i > 0 && i < k.Length) {
                string num = k.Substring(i).TrimStart('0');
                k = k.Substring(0, i) + (num.Length > 0 ? num : "0");
            }
            return k;
        }

        /// <summary>Consultations sur 12 mois pour un objet (plus grande valeur parmi ses désignations), 0 si inconnues.</summary>
        public static long Of(DsoEntry d) {
            Load();
            if (views.Count == 0 || d == null) return 0;
            long best = 0;
            void Try(string s) {
                if (views.TryGetValue(Normalize(s), out long v) && v > best) best = v;
            }
            Try(d.Id);
            Try(d.Label);
            if (d.Aliases != null) foreach (var a in d.Aliases) Try(a);
            return best;
        }

        /// <summary>Texte court : « 1,2 M », « 45 k », « 820 ».</summary>
        public static string Format(long v) {
            if (v <= 0) return string.Empty;
            if (v >= 1_000_000) return (v / 1e6).ToString("0.#") + " M";
            if (v >= 10_000) return (v / 1e3).ToString("0") + " k";
            if (v >= 1_000) return (v / 1e3).ToString("0.#") + " k";
            return v.ToString();
        }

        private static void Load() {
            if (views != null) return;
            lock (gate) {
                if (views != null) return;
                var dict = new Dictionary<string, long>();
                try {
                    var asm = Assembly.GetExecutingAssembly();
                    string res = Array.Find(asm.GetManifestResourceNames(), n => n.EndsWith("popularity.csv.gz", StringComparison.OrdinalIgnoreCase));
                    if (res == null) {
                        Logger.Debug("Planitario : popularity.csv.gz absent de la DLL, popularité indisponible");
                    } else {
                        using (var s = asm.GetManifestResourceStream(res))
                        using (var gz = new GZipStream(s, CompressionMode.Decompress))
                        using (var r = new StreamReader(gz, Encoding.UTF8)) {
                            string line;
                            while ((line = r.ReadLine()) != null) {
                                if (line.Length == 0 || line[0] == '#') continue;
                                var parts = line.Split(';');
                                if (parts.Length < 2 || !long.TryParse(parts[1], out long v)) continue;
                                var key = Normalize(parts[0]);
                                if (!dict.TryGetValue(key, out long old) || v > old) dict[key] = v;
                            }
                        }
                        Logger.Debug($"Planitario : popularité chargée ({dict.Count} désignations)");
                    }
                } catch (Exception ex) {
                    Logger.Warning($"Planitario : popularité illisible ({ex.Message})");
                }
                views = dict;
            }
        }
    }
}
