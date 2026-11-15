# Construit la carte de la Voie lactée (grille AD/Déc J2000 au 1/2 degré) à partir de mw.json (d3-celestial, BSD-3, Olaf Frohn)
import json, sys, numpy as np
from matplotlib.path import Path
src = sys.argv[1]
d = json.load(open(src))
W, H = 720, 360
ra = (np.arange(W) + 0.5) * 0.5          # 0..360
dec = 90 - (np.arange(H) + 0.5) * 0.5    # 90..-90
RA, DEC = np.meshgrid(ra, dec)
lon = np.where(RA > 180, RA - 360, RA)    # mw.json : longitude -180..180
pts = np.column_stack([lon.ravel(), DEC.ravel()])
grid = np.zeros(H * W, dtype=np.float32)
for f in d['features']:
    inside = np.zeros(H * W, dtype=bool)
    for poly in f['geometry']['coordinates']:
        for ring in poly:
            r = np.array(ring)
            # anneaux qui traversent ±180° : on décale les longitudes pour rester continu
            lons = r[:, 0].copy()
            for i in range(1, len(lons)):
                while lons[i] - lons[i-1] > 180: lons[i] -= 360
                while lons[i] - lons[i-1] < -180: lons[i] += 360
            lats = r[:, 1]
            if abs(lons[-1] - lons[0]) > 180:
                # anneau qui fait le tour du ciel (bord de la bande) : on le ferme par le pôle nord,
                # ce qui donne « tout ce qui est au nord du bord » ; le XOR des deux bords donne la bande
                lons = np.concatenate([lons, [lons[-1], lons[0]]])
                lats = np.concatenate([lats, [90.0, 90.0]])
            r = np.column_stack([lons, lats])
            acc = np.zeros(H * W, dtype=bool)
            for shift in (-720, -360, 0, 360, 720):
                acc |= Path(r + [shift, 0]).contains_points(pts)
            inside ^= acc
    grid += inside
print('max level', grid.max(), 'cover', (grid > 0).mean())
np.save('/tmp/mw.npy', grid.reshape(H, W))

# Lissage léger (flou gaussien ~0,75°) et conversion en octets 0..255
from numpy.fft import fft2, ifft2
g = grid.reshape(H, W)
k = np.zeros((H, W)); sig = 1.5
yy, xx = np.meshgrid(np.fft.fftfreq(H) * H, np.fft.fftfreq(W) * W, indexing='ij')
k = np.exp(-(xx**2 + yy**2) / (2 * sig**2)); k /= k.sum()
g = np.real(ifft2(fft2(g) * fft2(k)))
g = np.clip(g / 5.0, 0, 1) ** 0.8
data = (g * 255).astype(np.uint8)
import gzip, base64, textwrap
raw = gzip.compress(data.tobytes(), 9)
b64 = base64.b64encode(raw).decode()
out = sys.argv[2]
with open(out, 'w', encoding='utf-8') as fo:
    fo.write('// Fichier généré par Data/build_milkyway.py — ne pas modifier à la main.\n')
    fo.write('// Voie lactée : grille AD/Déc J2000 de 720 × 360 cases (0,5°), intensité 0..255, compressée gzip.\n')
    fo.write('// Source : contours de luminosité de la Voie lactée de d3-celestial (Olaf Frohn), licence BSD-3.\n')
    fo.write('namespace Planitario.Core {\n    internal static class MilkyWayData {\n')
    fo.write('        public const int Width = 720, Height = 360;\n')
    fo.write('        public const string Base64 =\n')
    lines = textwrap.wrap(b64, 120)
    fo.write('\n'.join(f'            "{l}"' + (' +' if i < len(lines) - 1 else ';') for i, l in enumerate(lines)))
    fo.write('\n    }\n}\n')
print('gz', len(raw), 'b64', len(b64))
