using NINA.Core.Utility;
using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Planitario.Core {

    /// <summary>
    /// Catalogue Hipparcos (≈118 000 étoiles jusqu'à mag ~12), intégré à la DLL.
    /// Source : HYG Database v4.1 (astronexus), licence CC BY-SA 4.0.
    /// Les étoiles sont triées par magnitude croissante : on arrête le parcours à la magnitude limite.
    /// </summary>
    public sealed class StarCatalog {

        private static readonly Lazy<StarCatalog> instance = new Lazy<StarCatalog>(Load);
        public static StarCatalog Instance => instance.Value;

        public int Count { get; private set; }
        public int[] Hip { get; private set; }
        public double[] RaRad { get; private set; }
        public double[] DecRad { get; private set; }
        public float[] Mag { get; private set; }
        public float[] ColorIndex { get; private set; }
        public string[] ProperName { get; private set; }
        public string[] Designation { get; private set; }

        /// <summary>Vecteurs unitaires J2000 précalculés.</summary>
        public Vec3[] J2000 { get; private set; }

        public string DisplayName(int i) {
            if (!string.IsNullOrEmpty(ProperName[i])) return ProperName[i];
            if (!string.IsNullOrEmpty(Designation[i])) return Designation[i];
            return $"HIP {Hip[i]}";
        }

        /// <summary>Index de la première étoile plus faible que la magnitude donnée.</summary>
        public int CountBrighterThan(double mag) {
            int lo = 0, hi = Count;
            while (lo < hi) {
                int mid = (lo + hi) / 2;
                if (Mag[mid] <= mag) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        private static StarCatalog Load() {
            var cat = new StarCatalog();
            try {
                var asm = typeof(StarCatalog).Assembly;
                // Le nom exact dépend de la façon dont le fichier a été ajouté au projet : on cherche la terminaison
                string resName = Array.Find(asm.GetManifestResourceNames(), n => n.EndsWith("starcatalog.gz", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException(
                        "ressource starcatalog.gz introuvable dans la DLL (ressources présentes : " +
                        string.Join(", ", asm.GetManifestResourceNames()) + "). " +
                        "Vérifie que Data\\starcatalog.gz a l'action de génération « Ressource incorporée ».");
                using var res = asm.GetManifestResourceStream(resName);
                using var gz = new GZipStream(res, CompressionMode.Decompress);
                using var ms = new MemoryStream();
                gz.CopyTo(ms);
                ms.Position = 0;
                using var br = new BinaryReader(ms, Encoding.UTF8);

                if (new string(br.ReadChars(4)) != "PLST") throw new InvalidDataException("en-tête invalide");
                br.ReadInt32(); // version
                int n = br.ReadInt32();

                cat.Count = n;
                cat.Hip = new int[n];
                cat.RaRad = new double[n];
                cat.DecRad = new double[n];
                cat.Mag = new float[n];
                cat.ColorIndex = new float[n];
                cat.ProperName = new string[n];
                cat.Designation = new string[n];
                cat.J2000 = new Vec3[n];

                for (int i = 0; i < n; i++) {
                    cat.Hip[i] = br.ReadInt32();
                    cat.RaRad[i] = br.ReadSingle();
                    cat.DecRad[i] = br.ReadSingle();
                    cat.Mag[i] = br.ReadInt16() / 100f;
                    cat.ColorIndex[i] = br.ReadInt16() / 100f;
                    cat.ProperName[i] = ReadShortString(br);
                    cat.Designation[i] = ReadShortString(br);
                    cat.J2000[i] = Vec3.FromSpherical(cat.RaRad[i], cat.DecRad[i]);
                }
                Logger.Info($"Planitario : catalogue d'étoiles chargé ({n} étoiles)");
            } catch (Exception ex) {
                Logger.Error($"Planitario : échec du chargement du catalogue d'étoiles : {ex.Message}");
                cat.Count = 0;
                cat.Hip = Array.Empty<int>();
                cat.RaRad = cat.DecRad = Array.Empty<double>();
                cat.Mag = cat.ColorIndex = Array.Empty<float>();
                cat.ProperName = cat.Designation = Array.Empty<string>();
                cat.J2000 = Array.Empty<Vec3>();
            }
            return cat;
        }

        private static string ReadShortString(BinaryReader br) {
            int len = br.ReadByte();
            return len == 0 ? string.Empty : Encoding.UTF8.GetString(br.ReadBytes(len));
        }
    }
}
