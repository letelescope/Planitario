// Fichier généré par Planitario/Data/build_collim_stars.py à partir du catalogue de Planitario (Hipparcos, HYG v4.1, CC BY-SA 4.0). Ne pas modifier à la main.
namespace Planitario.Core {

    /// <summary>Étoile de collimation : coordonnées J2000 en degrés.</summary>
    internal readonly struct CollimStarEntry {
        public readonly int Hip; public readonly string Name, Designation; public readonly double RaDeg, DecDeg, Mag;
        public CollimStarEntry(int hip, string name, string designation, double raDeg, double decDeg, double mag) {
            Hip = hip; Name = name; Designation = designation; RaDeg = raDeg; DecDeg = decDeg; Mag = mag;
        }
    }

    /// <summary>
    /// 104 étoiles de magnitude 3,0 au plus, de déclinaison -35° au moins, sans voisine du catalogue à moins de 100″ plus brillante
    /// que leur magnitude + 5, hors doubles serrées connues et variables de grande amplitude (voir le script).
    /// </summary>
    internal static class CollimationStars {
        public static readonly CollimStarEntry[] All = {
            new CollimStarEntry(32349, "Sirius", "α CMa", 101.28722, -16.71612, -1.44),
            new CollimStarEntry(69673, "Arcturus", "α Boo", 213.91545, 19.18241, -0.05),
            new CollimStarEntry(91262, "Vega", "α Lyr", 279.23461, 38.78369, 0.03),
            new CollimStarEntry(24608, "Capella", "α Aur", 79.17225, 45.99799, 0.08),
            new CollimStarEntry(24436, "Rigel", "β Ori", 78.63447, -8.20164, 0.18),
            new CollimStarEntry(37279, "Procyon", "α CMi", 114.82549, 5.22499, 0.40),
            new CollimStarEntry(27989, "Betelgeuse", "α Ori", 88.79294, 7.40706, 0.45),
            new CollimStarEntry(97649, "Altair", "α Aql", 297.69582, 8.86832, 0.76),
            new CollimStarEntry(21421, "Aldebaran", "α Tau", 68.98016, 16.50930, 0.87),
            new CollimStarEntry(65474, "Spica", "α Vir", 201.29824, -11.16132, 0.98),
            new CollimStarEntry(37826, "Pollux", "β Gem", 116.32916, 28.02620, 1.16),
            new CollimStarEntry(113368, "Fomalhaut", "α PsA", 344.41256, -29.62224, 1.17),
            new CollimStarEntry(102098, "Deneb", "α Cyg", 310.35798, 45.28034, 1.25),
            new CollimStarEntry(49669, "Regulus", "α Leo", 152.09299, 11.96721, 1.36),
            new CollimStarEntry(33579, "Adhara", "ε CMa", 104.65645, -28.97208, 1.50),
            new CollimStarEntry(25336, "Bellatrix", "γ Ori", 81.28276, 6.34970, 1.64),
            new CollimStarEntry(25428, "Elnath", "β Tau", 81.57297, 28.60745, 1.65),
            new CollimStarEntry(26311, "Alnilam", "ε Ori", 84.05339, -1.20192, 1.69),
            new CollimStarEntry(62956, "Alioth", "ε UMa", 193.50709, 55.95982, 1.76),
            new CollimStarEntry(15863, "Mirfak", "α Per", 51.08067, 49.86118, 1.79),
            new CollimStarEntry(90185, "Kaus Australis", "ε Sgr", 276.04302, -34.38462, 1.79),
            new CollimStarEntry(54061, "Dubhe", "α UMa", 165.93233, 61.75103, 1.81),
            new CollimStarEntry(34444, "Wezen", "δ CMa", 107.09786, -26.39320, 1.83),
            new CollimStarEntry(67301, "Alkaid", "η UMa", 206.88531, 49.31327, 1.85),
            new CollimStarEntry(28360, "Menkalinan", "β Aur", 89.88224, 44.94743, 1.90),
            new CollimStarEntry(31681, "Alhena", "γ Gem", 99.42792, 16.39925, 1.93),
            new CollimStarEntry(11767, "Polaris", "α UMi", 37.94625, 89.26411, 1.97),
            new CollimStarEntry(30324, "Mirzam", "β CMa", 95.67493, -17.95592, 1.98),
            new CollimStarEntry(46390, "Alphard", "α Hya", 141.89685, -8.65860, 1.99),
            new CollimStarEntry(9884, "Hamal", "α Ari", 31.79333, 23.46242, 2.01),
            new CollimStarEntry(3419, "Diphda", "β Cet", 10.89735, -17.98660, 2.04),
            new CollimStarEntry(92855, "Nunki", "σ Sgr", 283.81635, -26.29672, 2.05),
            new CollimStarEntry(677, "Alpheratz", "α And", 2.09687, 29.09043, 2.07),
            new CollimStarEntry(5447, "Mirach", "β And", 17.43291, 35.62056, 2.07),
            new CollimStarEntry(27366, "Saiph", "κ Ori", 86.93911, -9.66960, 2.07),
            new CollimStarEntry(72607, "Kochab", "β UMi", 222.67657, 74.15551, 2.07),
            new CollimStarEntry(86032, "Rasalhague", "α Oph", 263.73360, 12.56003, 2.08),
            new CollimStarEntry(14576, "Algol", "β Per", 47.04222, 40.95565, 2.09),
            new CollimStarEntry(57632, "Denebola", "β Leo", 177.26495, 14.57206, 2.14),
            new CollimStarEntry(4427, "Cih", "γ Cas", 14.17715, 60.71674, 2.15),
            new CollimStarEntry(76267, "Alphecca", "α CrB", 233.67192, 26.71469, 2.22),
            new CollimStarEntry(100453, "Sadr", "γ Cyg", 305.55709, 40.25668, 2.23),
            new CollimStarEntry(3179, "Schedar", "α Cas", 10.12674, 56.53733, 2.24),
            new CollimStarEntry(87833, "Eltanin", "γ Dra", 269.15155, 51.48890, 2.24),
            new CollimStarEntry(746, "Caph", "β Cas", 2.29330, 59.14978, 2.28),
            new CollimStarEntry(78401, "Dschubba", "δ Sco", 240.08336, -22.62171, 2.29),
            new CollimStarEntry(82396, "Larawag", "ε Sco", 252.54119, -34.29323, 2.29),
            new CollimStarEntry(53910, "Merak", "β UMa", 165.46016, 56.38243, 2.34),
            new CollimStarEntry(107315, "Enif", "ε Peg", 326.04648, 9.87501, 2.38),
            new CollimStarEntry(58001, "Phecda", "γ UMa", 178.45752, 53.69476, 2.41),
            new CollimStarEntry(113881, "Scheat", "β Peg", 345.94351, 28.08279, 2.44),
            new CollimStarEntry(35904, "Aludra", "η CMa", 111.02376, -29.30310, 2.45),
            new CollimStarEntry(105199, "Alderamin", "α Cep", 319.64444, 62.58557, 2.45),
            new CollimStarEntry(102488, "Aljanah", "ε Cyg", 311.55266, 33.97026, 2.48),
            new CollimStarEntry(113963, "Markab", "α Peg", 346.19021, 15.20526, 2.49),
            new CollimStarEntry(14135, "Menkar", "α Cet", 45.56988, 4.08973, 2.54),
            new CollimStarEntry(81377, "", "ζ Oph", 249.28975, -10.56709, 2.54),
            new CollimStarEntry(54872, "Zosma", "δ Leo", 168.52708, 20.52372, 2.56),
            new CollimStarEntry(25985, "Arneb", "α Lep", 83.18256, -17.82229, 2.58),
            new CollimStarEntry(59803, "Gienah", "γ Crv", 183.95156, -17.54193, 2.58),
            new CollimStarEntry(74785, "Zubeneschamali", "β Lib", 229.25175, -9.38292, 2.61),
            new CollimStarEntry(77070, "Unukalhai", "α Ser", 236.06697, 6.42563, 2.63),
            new CollimStarEntry(8903, "Sheratan", "β Ari", 28.66002, 20.80803, 2.64),
            new CollimStarEntry(26634, "Phact", "α Col", 84.91226, -34.07411, 2.65),
            new CollimStarEntry(61359, "Kraz", "β Crv", 188.59681, -23.39676, 2.65),
            new CollimStarEntry(6686, "Ruchbah", "δ Cas", 21.45324, 60.23528, 2.66),
            new CollimStarEntry(67927, "Muphrid", "η Boo", 208.67116, 18.39772, 2.68),
            new CollimStarEntry(23015, "Hassaleh", "ι Aur", 74.24841, 33.16609, 2.69),
            new CollimStarEntry(89931, "Kaus Media", "δ Sgr", 275.24851, -29.82810, 2.72),
            new CollimStarEntry(97278, "Tarazed", "γ Aql", 296.56490, 10.61326, 2.72),
            new CollimStarEntry(79593, "Yed Prior", "δ Oph", 243.58640, -3.69432, 2.73),
            new CollimStarEntry(80331, "Athebyne", "η Dra", 245.99790, 61.51421, 2.73),
            new CollimStarEntry(72622, "Zubenelgenubi", "α2 Lib", 222.71966, -16.04178, 2.75),
            new CollimStarEntry(86742, "Cebalrai", "β Oph", 265.86815, 4.56730, 2.76),
            new CollimStarEntry(23875, "Cursa", "β Eri", 76.96243, -5.08645, 2.78),
            new CollimStarEntry(80816, "Kornephoros", "β Her", 247.55502, 21.48961, 2.78),
            new CollimStarEntry(85670, "Rastaban", "β Dra", 262.60821, 52.30139, 2.79),
            new CollimStarEntry(81266, "Paikauhale", "τ Sco", 248.97064, -28.21602, 2.82),
            new CollimStarEntry(90496, "Kaus Borealis", "λ Sgr", 276.99269, -25.42170, 2.82),
            new CollimStarEntry(1067, "Algenib", "γ Peg", 3.30897, 15.18360, 2.83),
            new CollimStarEntry(39757, "Tureis", "ρ Pup", 121.88605, -24.30432, 2.83),
            new CollimStarEntry(18246, "", "ζ Per", 58.53300, 31.88363, 2.84),
            new CollimStarEntry(17702, "Alcyone", "η Tau", 56.87115, 24.10514, 2.85),
            new CollimStarEntry(63608, "Vindemiatrix", "ε Vir", 195.54416, 10.95915, 2.85),
            new CollimStarEntry(107556, "Deneb Algedi", "δ Cap", 326.76016, -16.12729, 2.85),
            new CollimStarEntry(30343, "Tejat", "μ Gem", 95.74009, 22.51359, 2.87),
            new CollimStarEntry(94141, "Albaldah", "π Sgr", 287.44097, -21.02361, 2.88),
            new CollimStarEntry(36188, "Gomeisa", "β CMi", 111.78768, 8.28931, 2.89),
            new CollimStarEntry(78265, "Fang", "π Sco", 239.71297, -26.11410, 2.89),
            new CollimStarEntry(80112, "Alniyat", "σ Sco", 245.29715, -25.59280, 2.90),
            new CollimStarEntry(106278, "Sadalsuud", "β Aqr", 322.88973, -5.57117, 2.90),
            new CollimStarEntry(14328, "", "γ Per", 46.19913, 53.50644, 2.91),
            new CollimStarEntry(112158, "Matar", "η Peg", 340.75057, 30.22124, 2.93),
            new CollimStarEntry(60965, "Algorab", "δ Crv", 187.46608, -16.51543, 2.94),
            new CollimStarEntry(109074, "Sadalmelik", "α Aqr", 331.44599, -0.31985, 2.95),
            new CollimStarEntry(18543, "Zaurak", "γ Eri", 59.50735, -13.50852, 2.97),
            new CollimStarEntry(26451, "Tianguan", "ζ Tau", 84.41119, 21.14255, 2.97),
            new CollimStarEntry(47908, "Ras Elased Australis", "ε Leo", 146.46282, 23.77425, 2.97),
            new CollimStarEntry(88635, "Alnasl", "γ2 Sgr", 271.45204, -30.42409, 2.98),
            new CollimStarEntry(64962, "", "γ Hya", 199.73039, -23.17151, 2.99),
            new CollimStarEntry(93747, "Okab", "ζ Aql", 286.35254, 13.86348, 2.99),
            new CollimStarEntry(10064, "", "β Tri", 32.38587, 34.98730, 3.00),
            new CollimStarEntry(54539, "", "ψ UMa", 167.41593, 44.49849, 3.00),
            new CollimStarEntry(75097, "Pherkad", "γ UMi", 230.18224, 71.83401, 3.00),
        };

        public static bool Contains(int hip) {
            foreach (var s in All) if (s.Hip == hip) return true;
            return false;
        }
    }
}
