using System;
using System.Reflection;

namespace Planitario.Core {

    /// <summary>
    /// Choix du menu Affichage. Chaque propriété est enregistrée dans le profil NINA (options du plugin)
    /// sous la clé "Display.NomDeLaPropriété".
    /// </summary>
    public sealed class DisplaySettings {

        // Étoiles
        public bool Stars { get; set; } = true;
        public bool StarNames { get; set; } = true;
        public double StarMagnitudeOffset { get; set; }

        // Couleur et luminosité du ciel selon la hauteur du Soleil (jour, crépuscules, nuit)
        public bool Atmosphere { get; set; } = true;

        // Soleil, Lune et planètes
        public bool SolarSystem { get; set; } = true;

        // Voie lactée (intensité : 0,5 discrète, 1 normale, 1,6 marquée)
        public bool MilkyWay { get; set; } = true;
        public double MilkyWayIntensity { get; set; } = 1.0;

        // Couverture nuageuse projetée sur le ciel (image satellite) : remplace la Voie lactée quand elle est choisie
        public bool CloudCover { get; set; }

        // Champ de la caméra de guidage (cadre bleu), mesuré par Outils > Champ du guidage
        public bool GuideField { get; set; } = true;

        // Ciel profond
        public bool Galaxies { get; set; } = true;
        public bool Nebulae { get; set; } = true;
        public bool PlanetaryNebulae { get; set; } = true;
        public bool Clusters { get; set; } = true;
        public bool DarkNebulae { get; set; } = true;
        public bool DeepSkyNames { get; set; } = true;
        public double DeepSkyMagnitudeOffset { get; set; }

        // Sol et horizon
        public bool Ground { get; set; } = true;
        public bool CustomHorizon { get; set; } = true;
        public bool HideBelowHorizon { get; set; } = true;
        public bool CardinalPoints { get; set; } = true;
        public bool Refraction { get; set; } = true;

        // Lignes
        public bool Meridian { get; set; } = true;
        public bool Equator { get; set; }
        public bool Ecliptic { get; set; }
        public bool EquatorialGrid { get; set; }
        public bool AltAzGrid { get; set; }
        public bool Constellations { get; set; }            // figures des constellations
        public bool ConstellationNames { get; set; } = true; // noms (affichés avec les figures)

        // Trajectoire de la nuit de l'objet sélectionné
        public bool Trajectory { get; set; } = true;
        public bool MeridianFlip { get; set; } = true;   // créneau de retournement (réglages NINA) sur la trajectoire

        // Instruments
        public bool CameraFrame { get; set; } = true;
        public bool TelescopeReticle { get; set; } = true;
        public bool CameraShot { get; set; } = true;        // dernière prise de vue incrustée après un centrage
        public bool FramePreview { get; set; } = true;      // image du cache Sky Survey dans le cadre quand on zoome dessus

        public event EventHandler Changed;

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

        /// <summary>Le ciel profond de cette famille (voir DsoCatalog.Family) est-il affiché ?</summary>
        public bool ShowFamily(int family) {
            switch (family) {
                case 0: return Galaxies;
                case 1: return Nebulae;
                case 2: return PlanetaryNebulae;
                case 4: return DarkNebulae;
                default: return Clusters;
            }
        }

        public bool AnyDeepSky => Galaxies || Nebulae || PlanetaryNebulae || Clusters || DarkNebulae;

        public void Load(Func<string, bool, bool> getBool, Func<string, double, double> getDouble) {
            foreach (var p in typeof(DisplaySettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
                if (!p.CanWrite) continue;
                if (p.PropertyType == typeof(bool)) p.SetValue(this, getBool("Display." + p.Name, (bool)p.GetValue(this)));
                else if (p.PropertyType == typeof(double)) p.SetValue(this, getDouble("Display." + p.Name, (double)p.GetValue(this)));
            }
        }

        public void Save(Action<string, bool> setBool, Action<string, double> setDouble) {
            foreach (var p in typeof(DisplaySettings).GetProperties(BindingFlags.Public | BindingFlags.Instance)) {
                if (!p.CanWrite) continue;
                if (p.PropertyType == typeof(bool)) setBool("Display." + p.Name, (bool)p.GetValue(this));
                else if (p.PropertyType == typeof(double)) setDouble("Display." + p.Name, (double)p.GetValue(this));
            }
        }
    }
}
