# Étoiles de collimation pour Pianeta et Planitario (J10c), tirées du catalogue de Planitario (Hipparcos, HYG v4.1, CC BY-SA 4.0).
# Critères : magnitude <= 3,0, déclinaison >= -35°, pas de voisine du catalogue à moins de 100" plus brillante que mag + 5,
# et pas de double serrée connue (la liste ci-dessous : couples que le catalogue ne sépare pas), ni de variable de grande amplitude.
# Usage (depuis le dossier Planitario) :
#   python Data/build_collim_stars.py Data/starcatalog.gz Core/CollimationStars.cs Planitario.Core
#   python Data/build_collim_stars.py Data/starcatalog.gz ../Pianeta/Core/Collimation/CollimationStars.cs Pianeta.Core.Collimation
import gzip, struct, sys, math

MAG_MAX, DEC_MIN, NEIGHBOR_ARCSEC, NEIGHBOR_DMAG = 3.0, -35.0, 100.0, 5.0

# Doubles serrées (séparation 0,5" à 60", écart de magnitude <= 5) et variables écartées, par désignation du catalogue
EXCLUDED = {
    'α Gem': 'Castor, double 5″ (1,9 + 3,0)',
    'γ1 Leo': 'Algieba, double 4,7″ (2,4 + 3,6)',
    'γ Leo': 'Algieba, double 4,7″ (2,4 + 3,6)',
    'ε Boo': 'Izar, double 2,9″ (2,6 + 4,8)',
    'α Sco': 'Antarès, double 2,7″ (1,0 + 5,4)',
    'ζ Ori': 'Alnitak, double 2,2″ (1,9 + 3,7)',
    'γ1 And': 'Almach, double 9,6″ (2,3 + 5,0)',
    'γ And': 'Almach, double 9,6″ (2,3 + 5,0)',
    'β1 Sco': 'Acrab, double 13,6″ (2,6 + 4,9)',
    'β Sco': 'Acrab, double 13,6″ (2,6 + 4,9)',
    'ζ UMa': 'Mizar, double 14″ (2,2 + 3,9)',
    'α2 CVn': 'Cor Caroli, double 19″ (2,9 + 5,6)',
    'α CVn': 'Cor Caroli, double 19″ (2,9 + 5,6)',
    'δ Ori': 'Mintaka, double 52″ (2,4 + 6,8)',
    'δ Cyg': 'double 2,7″ (2,9 + 6,3)',
    'γ Vir': 'Porrima, double 3″ (3,5 + 3,5)',
    'ζ Her': 'double 1,5″ (2,9 + 5,5)',
    'θ Aur': 'double 3,6″ (2,6 + 7,2)',
    'ι Ori': 'Hatysa, double 11″ (2,8 + 6,9)',
    'β Lep': 'Nihal, double 2,6″ (2,8 + 7,3)',
    'η Oph': 'Sabik, double serrée 0,5″ (2,4 + 3,0)',
    'ζ Sgr': 'Ascella, double serrée 0,5″ (3,2 + 3,4)',
    'β1 Cyg': 'Albireo, double 34″ (3,1 + 5,1)',
    'β Cyg': 'Albireo, double 34″ (3,1 + 5,1)',
    'α1 Her': 'Rasalgethi, double 4,6″ (3,5 variable + 5,4)',
    'α Her': 'Rasalgethi, double 4,6″ (3,5 variable + 5,4)',
    'ε Per': 'double 8,8″ (2,9 + 7,6)',
    'ο Cet': 'Mira, variable (2 à 10)',
}

src, dst, ns = sys.argv[1], sys.argv[2], sys.argv[3]
data = gzip.open(src).read()
assert data[:4] == b'PLST'
n = struct.unpack_from('<i', data, 8)[0]
p = 12
stars = []
for i in range(n):
    hip, ra, de, mag, ci = struct.unpack_from('<iffhh', data, p); p += 16
    names = []
    for _ in range(2):
        L = data[p]; names.append(data[p+1:p+1+L].decode('utf-8')); p += 1 + L
    stars.append((hip, ra, de, mag / 100.0, names[0], names[1]))

def vec(ra, de): return (math.cos(de)*math.cos(ra), math.cos(de)*math.sin(ra), math.sin(de))
V = [vec(s[1], s[2]) for s in stars]
cosr = math.cos(NEIGHBOR_ARCSEC / 3600 * math.pi / 180)

keep, rejected = [], []
for i, s in enumerate(stars):
    hip, ra, de, mag, name, desig = s
    if mag > MAG_MAX: break
    if de * 180 / math.pi < DEC_MIN: continue
    if desig in EXCLUDED:
        rejected.append((name or desig, desig, EXCLUDED[desig])); continue
    near = []
    for j, t in enumerate(stars):
        if j == i or t[3] > mag + NEIGHBOR_DMAG: continue
        c = V[i][0]*V[j][0] + V[i][1]*V[j][1] + V[i][2]*V[j][2]
        if c > cosr:
            near.append((t[4] or t[5] or 'HIP %d' % t[0], t[3], math.degrees(math.acos(min(1, c))) * 3600))
    if near:
        rejected.append((name or desig, desig, 'voisine ' + ', '.join('%s mag %.1f à %.0f″' % x for x in near))); continue
    keep.append(s)

keep.sort(key=lambda s: s[3])
def cs(x): return '"' + x.replace('\\', '\\\\').replace('"', '\\"') + '"'
lines = []
lines.append('// Fichier généré par Planitario/Data/build_collim_stars.py à partir du catalogue de Planitario (Hipparcos, HYG v4.1, CC BY-SA 4.0). Ne pas modifier à la main.')
lines.append('namespace %s {' % ns)
lines.append('')
lines.append('    /// <summary>Étoile de collimation : coordonnées J2000 en degrés.</summary>')
lines.append('    internal readonly struct CollimStarEntry {')
lines.append('        public readonly int Hip; public readonly string Name, Designation; public readonly double RaDeg, DecDeg, Mag;')
lines.append('        public CollimStarEntry(int hip, string name, string designation, double raDeg, double decDeg, double mag) {')
lines.append('            Hip = hip; Name = name; Designation = designation; RaDeg = raDeg; DecDeg = decDeg; Mag = mag;')
lines.append('        }')
lines.append('    }')
lines.append('')
lines.append('    /// <summary>')
lines.append('    /// %d étoiles de magnitude 3,0 au plus, de déclinaison -35° au moins, sans voisine du catalogue à moins de %d″ plus brillante' % (len(keep), NEIGHBOR_ARCSEC))
lines.append('    /// que leur magnitude + %d, hors doubles serrées connues et variables de grande amplitude (voir le script).' % NEIGHBOR_DMAG)
lines.append('    /// </summary>')
lines.append('    internal static class CollimationStars {')
lines.append('        public static readonly CollimStarEntry[] All = {')
for hip, ra, de, mag, name, desig in keep:
    lines.append('            new CollimStarEntry(%d, %s, %s, %.5f, %.5f, %.2f),' % (hip, cs(name), cs(desig), math.degrees(ra) % 360, math.degrees(de), mag))
lines.append('        };')
lines.append('')
lines.append('        public static bool Contains(int hip) {')
lines.append('            foreach (var s in All) if (s.Hip == hip) return true;')
lines.append('            return false;')
lines.append('        }')
lines.append('    }')
lines.append('}')
open(dst, 'w', encoding='utf-8-sig', newline='\r\n').write('\n'.join(lines) + '\n')
print(len(keep), 'étoiles gardées ;', len(rejected), 'écartées :')
for r in rejected: print('  -', r[0], '(' + r[1] + ') :', r[2])
