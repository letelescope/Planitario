using System.Reflection;
using System.Runtime.InteropServices;

// Identifiant unique du plugin : ne plus jamais le changer après la première diffusion
[assembly: Guid("b6a3f1d2-7c4e-4a59-9e1b-3d52c8a0f417")]

[assembly: AssemblyTitle("Planitario")]
[assembly: AssemblyDescription("Planétarium léger intégré à NINA, compatible avec le bouton Import de l'assistant de cadrage.")]
[assembly: AssemblyCompany("Fred")]
[assembly: AssemblyProduct("Planitario")]
[assembly: AssemblyCopyright("Copyright © 2026 Fred")]

[assembly: AssemblyVersion("1.9.0.0")]
[assembly: AssemblyFileVersion("1.9.0.0")]

[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.0")]
[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/fredM1968/Planitario")]
[assembly: AssemblyMetadata("Homepage", "https://github.com/fredM1968/Planitario")]
[assembly: AssemblyMetadata("Tags", "Planétarium,Cadrage,Stellarium,Carte du ciel")]
[assembly: AssemblyMetadata("ShortDescription", "Planétarium léger intégré, remplace Stellarium pour l'import du cadrage.")]
[assembly: AssemblyMetadata("LongDescription", "Planitario affiche une carte du ciel légère directement dans NINA, pensée pour les mini-PC où Stellarium est trop lourd. Il se fait passer pour Stellarium : le bouton Import de l'assistant de cadrage récupère l'objet, le centre du cadre et la rotation sans lancer Stellarium (le vrai Stellarium reste utilisable, au choix dans les options).\n\nFonctions : 118 000 étoiles Hipparcos, objets du ciel profond de NINA, Voie lactée, Soleil, Lune et planètes, couleur du ciel selon l'heure ; cadre caméra et mosaïque synchronisés avec l'assistant de cadrage ; réticule du télescope, pointer / pointer et centrer, ajout aux séquenceurs simple et avancé ; horizon local .hrz ; trajectoire de la nuit avec méridien et créneau de retournement ; date et heure simulées ; recherche avec suggestions ; outils Sélection d'objets (cibles adaptées au champ et à la nuit, filtres, bande étroite), Courbe de hauteur et Étoiles de collimation (étoiles brillantes et isolées, pointages annoncés au plugin Pianeta).\n\nCrédits : étoiles HYG v4.1 (David Nash, CC BY-SA 4.0), Voie lactée d3-celestial (Olaf Frohn, BSD-3-Clause), météo : Open-Meteo.com (CC BY 4.0), images satellite : EUMETSAT (CC BY 4.0), seeing : 7Timer!, radar : RainViewer, calculs d'après Jean Meeus et Paul Schlyter.")]

[assembly: ComVisible(false)]
