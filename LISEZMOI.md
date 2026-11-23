# Planitario 1.9

Planétarium léger pour NINA 3.2, pensé pour les mini-PC où Stellarium est trop lourd.
Planitario se fait passer pour Stellarium : le bouton **Import** de l'assistant de cadrage récupère
l'objet, le centre du cadre et la rotation sans lancer Stellarium. Le vrai Stellarium reste utilisable,
au choix dans les options du plugin.

## Installation

- **Avec l'installateur** : NINA fermé, lancer `Planitario-<version>-setup.exe`. Le plugin est copié dans
  `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Planitario` ; pas besoin des droits administrateur.
- **À la main** : copier `Planitario.dll` dans ce même dossier (le créer s'il n'existe pas), NINA fermé.

Puis, dans NINA : *Options > Plugins > Planitario*, choisir **Planétarium intégré (Planitario)**.
Planitario règle alors lui-même *Options > Équipement > Planétarium* (Stellarium, 127.0.0.1, port 8091)
et remet tes réglages d'origine si tu reviens à **Stellarium (logiciel)**.

## Utilisation

- **Import** dans l'assistant de cadrage : ouvre Planitario s'il est fermé ; sinon, envoie à NINA l'objet
  sélectionné, le centre du cadre et sa rotation. Le bouton **Envoyer au cadrage NINA** fait la même chose.
- Souris : glisser pour déplacer, molette pour zoomer, clic pour sélectionner, double-clic pour sélectionner
  et centrer, clic droit pour pointer, pointer et centrer, ou ajouter à une séquence (simple ou avancée).
- Panneau de droite : fiche de l'objet (lever, méridien, retournement, coucher, distance à la Lune),
  cadre (rotation, mosaïque), monture, synchronisation avec NINA.
- Barre du bas : phase de la Lune, date et heure (réelles ou simulées, pas de 10 min, 1 h, 1 jour,
  calendrier, « cette nuit », « maintenant »).
- Menu **Affichage** : étoiles, ciel profond par famille, Voie lactée, Soleil, Lune et planètes, lignes et
  grilles, constellations, trajectoire de la nuit et créneau de retournement, sol, horizon local, réfraction, cadre, réticule.
- Menu **Outils** :
  - **Sélection d'objets** : cibles adaptées au champ (ou à la mosaïque) et à la nuit, avec hauteur
    minimale, remplissage minimal, distance à la Lune, types d'objets et option bande étroite.
    Un clic sur une ligne centre l'objet.
  - **Cadrage** : courbe de hauteur de l'objet sélectionné pendant la nuit, avec crépuscules, horizon local,
    hauteur minimale, méridien, créneau de retournement et Lune, avec en dessous un aperçu du champ de la caméra
    (cache Sky Survey hors ligne de NINA, rotation comprise). Elle suit la sélection, la date et la rotation.
  - **Étoiles de collimation** (aussi l'icône étoile de la barre du bas) : étoiles de magnitude 3 au plus et isolées
    (doubles serrées et grandes variables écartées : la même liste que le plugin Pianeta), au-dessus d'une hauteur minimale,
    triées près du télescope, les plus hautes ou près du méridien, avec hauteur, direction, passage au méridien et distance
    au télescope ; la liste suit l'heure de la carte et se recalcule toutes les 30 s. Clic : l'étoile est sélectionnée ;
    double-clic ou **Pointer et centrer** : pointage puis astrométrie ; **Pointer** : pointage seul.
  - **Contrôle télescope** : raquette (N, S, E, O maintenus enfoncés, vitesse au choix), Stop, suivi,
    parcage, pointage vers des coordonnées Alt/Az ou AD/Déc. Un second clic sur le menu ferme la fenêtre.

Le créneau de retournement est calculé avec les réglages du profil NINA
(*Options > Imagerie > Retournement au méridien* : pause avant le méridien, minutes après le méridien,
minutes max. après le méridien).

## Lien avec Pianeta

Planitario annonce chacun de ses pointages aux autres plugins par la messagerie de NINA (3.1 et plus) :
`Planitario-SlewStarted` avant le pointage, `Planitario-SlewEnded` après (en-têtes : `Mode` Slew, Center ou
CenterAndRotate, `RaDeg` et `DecDeg` en J2000, `Hip`, `Designation` et `Magnitude` si la cible est une étoile du catalogue
à moins de 30″, `CollimationStar` si elle est dans la liste de collimation, `Success` à la fin). Pianeta met alors son aperçu
vidéo en pause pendant l'astrométrie (Planitario attend sa réponse 10 s au plus), le relance ensuite et note l'étoile dans son
journal de collimation. Dans l'autre sens, une étoile pointée depuis Pianeta (`Pianeta-CollimationStar`) est sélectionnée sur
la carte.

La liste d'étoiles est produite par `Data/build_collim_stars.py` à partir de `Data/starcatalog.gz`, pour Planitario
(`Core/CollimationStars.cs`) et pour Pianeta (`Core/Collimation/CollimationStars.cs`).

## Nouveautés

- **1.9** : Outils › Étoiles de collimation (liste commune avec Pianeta, tri près du télescope, les plus hautes ou près du méridien, pointer et centrer) ; chaque pointage est annoncé aux autres plugins (lien avec Pianeta : pause de son aperçu pendant l'astrométrie, étoile notée dans son journal) ; une étoile pointée depuis Pianeta est sélectionnée sur la carte.
- **1.8** : Ajuster la caméra : option « Mettre à jour la calibration du guidage » (Internal Guider 0.3.2+ : après la rotation, il garde ses vitesses et remesure l'orientation des axes ; impossible avec PHD2) ; Outils › Champ du guidage (PHD2 ou Internal Guider 0.3.1+) : astrométrie de la caméra principale puis de l'image de guidage récupérée auprès de PHD2, différence d'orientation, cadre bleu du guidage sur le planétarium (mémorisé, suit le cadre rouge) ; ouverture de Planitario en plein écran ; Météo de la nuit : onglet meteoblue (widgets gratuits Astronomie ou Cartes, code d'intégration collé une fois, affiché dans le navigateur intégré WebView2 de NINA) ; Météo de la nuit : lignes Seeing et Transparence (7Timer!) ; onglet Satellite : radar de pluie RainViewer superposé et animé ; Sélection d'objets : colonne « Popularité » (consultations Wikipédia sur 12 mois, fichier généré par Data/build_popularity.py), tous les objets retenus affichés et tri par clic sur les titres de colonne (croissant puis décroissant), option « Inclure les objets plus grands que le champ » avec colonne Mosaïque (panneaux nécessaires), liste « Les plus populaires » (20, 50, 100 ou tous) ; zoom sans souris dans la barre de titre (− / niveaux de champ / +) ; icône « Ajuster la caméra » dans la barre du bas ; avertissement si des averses sont prévues cette nuit avant d'ajouter une cible à la séquence (Confirmer / Annuler) ; durées de visibilité du Cadrage calculées avec l'horizon local seulement quand il est affiché, et recalculées dès qu'on l'affiche ou le masque. Outils › Ajuster la caméra : poses et astrométrie en boucle (réglages d'astrométrie du profil), image incrustée dans le planétarium, écart avec la rotation du cadre et flèche indiquant le sens dans lequel tourner la caméra (vue de l'arrière) ; Stop arrête et ferme. dézoom jusqu'à 270° de champ : au-delà de 170°, la vue se relève vers le zénith et le ciel entier tient dans la fenêtre. Affichage › Voie lactée / nuages : au choix la Voie lactée ou la couverture nuageuse (essai) : dernière image infrarouge Meteosat (±3,5°) projetée sur le ciel : hauteur de chaque nuage estimée d'après sa température (1,5 à 11 km), visée suivie le long de la courbure de la Terre, parallaxe du satellite corrigée ; renouvelée tous les quarts d'heure. À une autre heure que l'heure actuelle : ciel de nuages tirés au hasard dont la couverture (bas, moyens, hauts) suit la prévision Open-Meteo (modèle automatique) de l'heure pleine la plus proche. Outils › Météo de la nuit (et icône nuage dans la barre du bas) : prévision horaire Open-Meteo pour le lieu du profil NINA (nuages bas / moyens / hauts, pluie, température, écart avec le point de rosée, humidité, vent, hauteur de la Lune), résumé des créneaux dégagés, choix du modèle (Météo-France : AROME puis ARPEGE, chaque heure venant d'un seul modèle), heures incohérentes signalées, nuits suivantes ; onglet Satellite : images Meteosat (EUMETView d'EUMETSAT) centrées sur le lieu, en infrarouge pour la nuit, animées sur 1, 3 ou 6 h ; la dernière prévision est gardée pour être consultée sans internet.
- **1.7.2** : « Pointer et centrer » fonctionne aussi quand Planitario est ouvert depuis l'onglet Acquisition, sans avoir affiché l'onglet Cadrage de NINA.
- **1.7** : bouton « Sauvegarde… » (cadre enregistré dans un fichier .cdp : centre, rotation, mosaïque) ; « Fichier… » ouvre aussi les fichiers .cdp ; raccourcis vers les outils dans la barre du bas.
- **1.6** : image du cache Sky Survey hors ligne affichée dans le cadre quand on zoome sur le cadre ; durée de visibilité minimale réglable (1 à 10 h) dans la Sélection d'objets ; fenêtre « Cadrage » (anciennement Courbe de hauteur).
- **1.5** : bouton « Fichier… » sous la recherche : astrométrie d'une image (FITS, XISF, TIFF), puis cadre placé et orienté d'après le résultat, image incrustée dans la carte.
- **1.4** : après un « Pointer et centrer », la dernière image de la caméra est incrustée dans la carte (placée et orientée par astrométrie, sous le cadre rouge) avec l'orientation du capteur et l'écart avec la rotation choisie ; aperçu déplaçable à la souris et bouton « Pointer et centrer » dans la fenêtre Courbe de hauteur.
- **1.3** : aperçu du champ de la caméra (rotation comprise) sous la courbe de hauteur, tiré du cache Sky Survey hors ligne de NINA ; bouton à icône et case « Lancer au démarrage » dans le panneau de l'onglet Acquisition.
- **1.2** : figures et noms des constellations (Affichage › Lignes) ; position de la monture en temps réel dans Contrôle télescope ; boutons verrouillés pendant un parcage ou un pointage.
- **1.1** : Outils › Contrôle télescope ; clic droit dans la Sélection d'objets pour ouvrir la courbe de hauteur.
- **1.0** : Courbe de hauteur (menu Outils) ; créneau du retournement au méridien sur la trajectoire et
  dans la fiche ; phase de la Lune dans la barre d'état et dans la Sélection d'objets ; option
  « Bande étroite seulement » ; notification « Coordonnées acquises à partir de Stellarium » masquée ;
  journaux détaillés passés au niveau Debug ; crédits ; installateur et manifeste.
- **0.9** : Outils › Sélection d'objets (critères, colonnes brillance de surface, hauteur max, méridien,
  Lune ; mise à jour immédiate des filtres) ; suggestions dans la recherche ; curseur de rotation et
  compteurs de mosaïque.
- **0.8** : Soleil, Lune (phase, parallaxe) et planètes ; mosaïques synchronisées avec NINA.
- **0.7** : Voie lactée, couleur du ciel selon la hauteur du Soleil, date et heure simulées.
- **0.6** : trajectoire de la nuit cliquable, lever / méridien / coucher, nuit astronomique.
- **0.5** : menu Affichage enregistré dans le profil, horizon local `.hrz`.
- **0.4** : réticule du télescope, pointer / centrer, ajout aux séquenceurs.
- **0.3** : ciel profond de NINA, cadre caméra, recherche, échange avec l'assistant de cadrage.
- **0.2** : carte du ciel (étoiles Hipparcos).
- **0.1** : émulation de Stellarium pour le bouton Import.

## Compilation et diffusion (développeur)

1. Ouvrir `Planitario.csproj` dans Visual Studio et compiler en **Release**. La DLL est aussi copiée dans le
   dossier des plugins de NINA du PC de développement.
2. Changer la version dans `Properties/AssemblyInfo.cs` avant chaque diffusion (`AssemblyVersion` et
   `AssemblyFileVersion`).
3. Dans le dossier `Installer`, lancer `powershell -ExecutionPolicy Bypass -File .\Publier.ps1`. Le script :
   - compile l'installateur avec Inno Setup 6 (`Installer\Sortie\Planitario-<version>-setup.exe`) ;
   - copie `Planitario.dll` dans `Installer\Sortie` ;
   - écrit `Installer\Sortie\manifest.json` (version, somme SHA256, adresse de téléchargement).
4. Sur GitHub (`fredM1968/Planitario`), créer une release `v<version>` (par exemple `v1.0.0.0`) et y joindre
   `Planitario.dll` et l'installateur.
5. Pour apparaître dans le gestionnaire de plugins de NINA : proposer `manifest.json` au dépôt des manifestes
   de NINA (`nina.plugin.manifests`, dossier `manifests/p/Planitario/3.0.0/<version>/`), comme pour
   Internal Guider.

## Crédits et licences

- **Planitario** : © 2026 Fred, licence MPL-2.0 (`LICENSE.txt`).
- **Étoiles** : base HYG v4.1 (David Nash, astronexus.com, https://github.com/astronexus/HYG-Database),
  d'après le catalogue Hipparcos de l'ESA, licence **CC BY-SA 4.0**. Le fichier `Data/starcatalog.gz`
  intégré à la DLL en est dérivé et reste sous cette licence (voir `Data/LISEZMOI_CATALOGUE.md`).
- **Météo** : Weather data by Open-Meteo.com (https://open-meteo.com), licence CC BY 4.0, usage non commercial.
- **Popularité** : consultations des pages de Wikipédia (en anglais), API Wikimedia Pageviews.
- **Seeing et transparence** : 7Timer! (www.7timer.info), produit ASTRO.
- **Radar de pluie** : Weather data by RainViewer (www.rainviewer.com), usage personnel.
- **Widgets meteoblue** : © meteoblue AG, affichés tels quels selon leurs conditions d'utilisation.
- **Images satellite** : © EUMETSAT, service EUMETView (https://view.eumetsat.int), licence CC BY 4.0.
- **Voie lactée et constellations** : données de d3-celestial (Olaf Frohn, https://github.com/ofrohn/d3-celestial),
  licence BSD-3-Clause, converties par `Data/build_milkyway.py` et `Data/build_constellations.py`.
- **Ciel profond, horizon, matériel** : base de données et profil de NINA.
- **Calculs** : Jean Meeus, *Astronomical Algorithms* (précession, temps sidéral, réfraction, Soleil) ;
  Paul Schlyter, *How to compute planetary positions* (Lune et planètes).

## Fichiers du projet

- `PlanitarioPlugin.cs` : options, bascule Stellarium / intégré, lien avec le profil et l'assistant de cadrage.
- `Server/StellariumEmulator.cs` : mini serveur HTTP qui imite les adresses de Stellarium utilisées par NINA.
- `Core/` : calculs (SkyMath, SkyView, NightPlanner, SolarSystem, FlipSettings), catalogues (StarCatalog,
  DsoCatalog, MilkyWay), recherche, sélection, horizon local, réglages d'affichage, Sélection d'objets.
- `Services/NinaActions.cs` : pointage, centrage, séquenceurs ; `Services/NotificationSuppressor.cs` :
  masque la notification « Coordonnées acquises à partir de Stellarium ».
- `Views/` : fenêtre du planétarium, carte du ciel, Sélection d'objets, Courbe de hauteur, Contrôle télescope.
- `Dockables/`, `Resources/` : panneau de l'onglet Imagerie et page d'options.
- `Installer/` : script Inno Setup, texte affiché avant l'installation, script de publication.
- `Data/` : catalogue d'étoiles et scripts de génération.
