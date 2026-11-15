# Génère Core/ConstellationData.cs : lignes et noms (français) des constellations.
# Données : d3-celestial (Olaf Frohn), licence BSD-3-Clause — constellations.lines.json et constellations.json.
# Utilisation : python build_constellations.py <dossier data de d3-celestial> ../Core/ConstellationData.cs
import json, sys, os

src, out = sys.argv[1], sys.argv[2]
lines = json.load(open(os.path.join(src, 'constellations.lines.json'), encoding='utf-8'))
names = json.load(open(os.path.join(src, 'constellations.json'), encoding='utf-8'))

def ra(lon):
    return lon + 360 if lon < 0 else lon

def num(v):
    return f"{v:.4f}".rstrip('0').rstrip('.')

out_lines = []
for f in lines['features']:
    for poly in f['geometry']['coordinates']:
        pts = []
        for lon, lat in poly:
            pts += [num(ra(lon)), num(lat)]
        out_lines.append(f"            new double[] {{ {', '.join(pts)} }}, // {f['id']}")

out_names = []
seen = set()
for f in names['features']:
    p = f['properties']
    key = (f['id'], p.get('fr', p['name']))
    if key in seen:
        continue
    seen.add(key)
    lon, lat = f['geometry']['coordinates']
    name = p.get('fr', p['name']).replace('"', '\\"')
    out_names.append(f'            ("{f["id"]}", "{name}", {num(ra(lon))}, {num(lat)}, {int(p.get("rank", "3"))}),')

cs = f'''// Fichier généré par Data/build_constellations.py : ne pas modifier à la main.
// Lignes et noms des constellations : d3-celestial, (c) 2015 Olaf Frohn, licence BSD-3-Clause
// (https://github.com/ofrohn/d3-celestial).

namespace Planitario.Core {{

    internal static class ConstellationData {{

        /// <summary>Tracés des figures : suites de points AD, Déc (degrés, J2000) reliés dans l'ordre.</summary>
        public static readonly double[][] Lines = {{
{chr(10).join(out_lines)}
        }};

        /// <summary>Noms français et position de l'étiquette (degrés, J2000) ; rang 1 = constellation majeure.</summary>
        public static readonly (string Code, string Name, double RaDeg, double DecDeg, int Rank)[] Names = {{
{chr(10).join(out_names)}
        }};
    }}
}}
'''
open(out, 'w', encoding='utf-8').write(cs)
print(len(out_lines), 'tracés,', len(out_names), 'noms')
