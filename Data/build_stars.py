# Construit Data/starcatalog.gz (catalogue Hipparcos issu de HYG v4.1, CC BY-SA 4.0)
import csv, gzip, struct, sys, math
GREEK={'Alp':'α','Bet':'β','Gam':'γ','Del':'δ','Eps':'ε','Zet':'ζ','Eta':'η','The':'θ','Iot':'ι','Kap':'κ','Lam':'λ','Mu':'μ','Nu':'ν','Xi':'ξ','Omi':'ο','Pi':'π','Rho':'ρ','Sig':'σ','Tau':'τ','Ups':'υ','Phi':'φ','Chi':'χ','Psi':'ψ','Ome':'ω'}
src, dst = sys.argv[1], sys.argv[2]
rows=[]
for r in csv.DictReader(open(src, encoding='utf-8')):
    if not r['hip'] or not r['mag']: continue
    ra=float(r['ra'])*15*math.pi/180; de=float(r['dec'])*math.pi/180
    mag=float(r['mag']); ci=float(r['ci']) if r['ci'] else 0.6
    bayer=r['bayer']; key=bayer.rstrip('0123456789-'); sup=bayer[len(key):].lstrip('-')
    desig=''
    if key in GREEK: desig=GREEK[key]+(sup if sup else '')+' '+r['con']
    elif r['flam']: desig=r['flam']+' '+r['con']
    rows.append((int(r['hip']),ra,de,mag,ci,r['proper'] or '',desig))
rows.sort(key=lambda x:x[3])  # tri par magnitude : on peut s'arrêter dès qu'on dépasse la limite
out=bytearray(b'PLST')+struct.pack('<ii',1,len(rows))
for hip,ra,de,mag,ci,name,desig in rows:
    out+=struct.pack('<iffhh',hip,ra,de,round(mag*100),round(max(-0.5,min(2.5,ci))*100))
    for s in (name,desig):
        b=s.encode('utf-8'); out+=struct.pack('<B',len(b))+b
open(dst,'wb').write(gzip.compress(bytes(out),9))
print(len(rows),'étoiles,',len(out),'octets ->',len(gzip.compress(bytes(out),9)),'compressés')
