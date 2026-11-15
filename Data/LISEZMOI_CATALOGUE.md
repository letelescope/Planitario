# Catalogue d'étoiles

`starcatalog.gz` contient les 117 951 étoiles Hipparcos de la base **HYG v4.1**
(David Nash, astronexus — https://github.com/astronexus/HYG-Database),
diffusée sous licence **Creative Commons BY-SA 4.0**. Ce fichier dérivé reste sous la même licence.

Format (petit-boutiste, compressé gzip) : en-tête `PLST`, version (int32), nombre d'étoiles (int32),
puis pour chaque étoile, triées par magnitude croissante :
HIP (int32), AD J2000 en radians (float32), Déc J2000 en radians (float32), magnitude ×100 (int16),
indice B-V ×100 (int16), nom propre (longueur sur 1 octet + UTF-8), désignation Bayer/Flamsteed (idem).

Régénération : `python build_stars.py hygdata_v41.csv starcatalog.gz`
