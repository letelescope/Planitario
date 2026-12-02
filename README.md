Planitario est un plugin N.I.N.A. proposant un planétarium ainsi que de nombreuses fonctions pour interagir avec N.I.N.A. (outils de cadrage, aide à la rotation de caméra, 
planification de soirée, pointage télescope, prévisions météo, etc...) 

La dernière version 1.9.0.0 est disponible ici : https://drive.google.com/file/d/1gPcQ4tlj_ZPJBIJXCtMo6kGr6Ada92OG/view?usp=drive_link

Installation

- **Avec l'installateur** : NINA fermé, lancer `Planitario-<version>-setup.exe`. Le plugin est copié dans
  `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Planitario` ; pas besoin des droits administrateur.
- **À la main** : copier `Planitario.dll` dans ce même dossier (le créer s'il n'existe pas), NINA fermé.

Puis, dans NINA : *Options > Plugins > Planitario*, choisir **Planétarium intégré (Planitario)**.
Planitario règle alors lui-même *Options > Équipement > Planétarium* (Stellarium, 127.0.0.1, port 8091)
et remet tes réglages d'origine si tu reviens à **Stellarium (logiciel)**.


Liste des fonctionnalités :

Intégration à NINA

Remplace Stellarium pour le bouton Import de l'assistant de cadrage : objet, centre ducadre, rotation.
Choix entre le vrai Stellarium et le planétarium intégré, avec sauvegarde etrestauration des réglages.
Ouverture au premier Import, au démarrage de NINA (case « Lancer au démarrage »)ou depuis le panneau à icône de l'onglet Acquisition.
Envoi du cadrage à NINA et reprise de la cible de l'assistant de cadrage.
Mosaïque synchronisée dans les deux sens avec l'assistant de cadrage.
Notification « Coordonnées acquises à partir de Stellarium » masquée.
Réglages d'affichage enregistrés dans le profil NINA.Pointages annoncés aux autres plugins par la messagerie de NINA ; lien avec Pianeta :pause de son aperçu pendant l'astrométrie, étoile de collimation partagée dans lesdeux sens.

Carte du ciel

118 000 étoiles Hipparcos avec noms, couleurs et magnitude limite réglable.
Objets du ciel profond de la base NINA, à leur taille et orientation réelles, filtrables parfamille.
Figures et noms français des 88 constellations.
Voie lactée (trois intensités) ou couverture nuageuse (image satellite à l'heureactuelle, ciel simulé d'après la prévision sinon), Soleil, Lune avec sa phase, planètes.
Couleur du ciel selon la hauteur du Soleil.
Méridien, équateur, écliptique, grilles équatoriale et azimutale, points cardinaux.
Sol, horizon local .hrz, réfraction atmosphérique.
Déplacement, zoom et sélection à la souris, suivi de l'objet sélectionné ; zoom sanssouris (−, niveaux, +) jusqu'au ciel entier.
Recherche avec suggestions : Messier, NGC, noms usuels, étoiles, HIP, Lune etplanètes.
Date et heure simulées : saisie, calendrier, pas de 10 min, 1 h ou 1 jour, « cette nuit », «maintenant ».

Cadrage

Cadre caméra calculé avec le matériel de l'assistant de cadrage.
Rotation par saisie, curseur ou Ctrl + molette, conforme à l'angle de NINA.
Mosaïque : panneaux horizontaux et verticaux, recouvrement.
Fenêtre Cadrage : courbe de hauteur, aperçu du champ tiré du cache Sky Survey horsligne (rotation comprise, déplaçable à la souris), réglages du cadre synchronisés,bouton Pointer et centrer.
Ouverture d'une image (FITS, XISF, TIFF) : astrométrie, cadre placé et orienté commel'image, image incrustée.

Télescope et séquences

Réticule de la monture, en temps réel pendant les mouvements de la raquette.
Pointer, pointer et centrer, pointer, centrer et tourner (avec rotateur), aussi quandPlanitario est ouvert depuis l'onglet Acquisition.
Incrustation de la dernière image après un centrage, avec l'orientation réelle de lacaméra et l'écart avec la rotation choisie.
Ajuster la caméra : poses et astrométrie en boucle, flèche indiquant le sens et l'anglede rotation à appliquer à la main.
Étoiles de collimation : 104 étoiles brillantes et isolées (la liste de Pianeta), triées prèsdu télescope, les plus hautes ou près du méridien, avec pointer et pointer et centrer.
Ajout au séquenceur simple, au séquenceur avancé (par modèle), à la liste de cibles,mise à jour d'une cible existante, avec avertissement si des averses sont prévues.
Annulation ou remplacement de l'action en cours.
Raquette de contrôle : N, S, E, O avec choix de la vitesse, stop, suivi, parcage, pointageAlt/Az ou AD/Déc, boutons verrouillés pendant un parcage ou un pointage.

Préparation de la nuit

Fiche de l'objet : lever, méridien, coucher, retournement, nuit astronomique, distance àla Lune.
Trajectoire de la nuit avec repères horaires, méridien et créneau de retournement ; clicpour l'heure.
Phase de la Lune dans la barre d'état.
Sélection d'objets : cibles adaptées au champ et à la nuit, filtres de hauteur,remplissage, Lune, types et bande étroite, objets plus grands que le champ avec lamosaïque nécessaire, popularité Wikipédia et limite aux X plus populaires, tri par clicsur les colonnes ; clic droit pour ouvrir le cadrage.
Courbe de hauteur : crépuscules, horizon local, hauteur minimale, méridien,retournement, Lune, heure actuelle, résumé du créneau exploitable.
Météo de la nuit : prévision horaire Open-Meteo (nuages par étage, pluie, rosée, vent),créneaux dégagés, choix du modèle, nuits suivantes ; images satellite Meteosatanimées ; consultable sans internet.
