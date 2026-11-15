using System;

namespace Planitario.Core {

    /// <summary>
    /// État partagé entre la fenêtre du planétarium et le faux serveur Stellarium.
    /// Coordonnées en degrés, J2000.
    /// </summary>
    public sealed class PlanitarioState {

        public static PlanitarioState Instance { get; } = new PlanitarioState();

        private readonly object sync = new object();

        private PlanitarioState() { }

        // Objet sélectionné (clic gauche dans le planétarium)
        public bool HasSelection { get; private set; }
        public string SelectedName { get; private set; } = string.Empty;
        public string SelectedType { get; private set; } = string.Empty;
        public double SelectedRaDeg { get; private set; }
        public double SelectedDecDeg { get; private set; }

        // Centre du cadre caméra (ce que NINA importera si le cadre est affiché)
        public double FrameRaDeg { get; private set; }
        public double FrameDecDeg { get; private set; }

        /// <summary>Rotation du cadre dans la convention NINA (degrés, sens inverse des aiguilles d'une montre).</summary>
        public double FrameRotationDeg { get; private set; }

        /// <summary>Équivalent de "Oculars.enableCCD" dans Stellarium.</summary>
        public bool FrameVisible { get; private set; }

        // Centre de la vue du planétarium (importé quand rien n'est sélectionné, comme Stellarium)
        public double ViewRaDeg { get; private set; }
        public double ViewDecDeg { get; private set; }

        public void SetViewCenter(double raDeg, double decDeg) {
            lock (sync) {
                ViewRaDeg = raDeg;
                ViewDecDeg = decDeg;
            }
            // pas d'événement : appelé à chaque déplacement de la vue
        }

        /// <summary>Dernière requête reçue du bouton Import (pour l'affichage d'état).</summary>
        public DateTime? LastImportRequest { get; private set; }

        public event EventHandler Changed;

        public void SetSelection(string name, string type, double raDeg, double decDeg) {
            lock (sync) {
                HasSelection = true;
                SelectedName = name ?? string.Empty;
                SelectedType = type ?? string.Empty;
                SelectedRaDeg = raDeg;
                SelectedDecDeg = decDeg;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void ClearSelection() {
            lock (sync) { HasSelection = false; }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void SetFrame(double raDeg, double decDeg, double rotationDeg, bool visible) {
            lock (sync) {
                FrameRaDeg = raDeg;
                FrameDecDeg = decDeg;
                FrameRotationDeg = rotationDeg;
                FrameVisible = visible;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public void MarkImportRequest() {
            lock (sync) { LastImportRequest = DateTime.Now; }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Copie cohérente de l'état, lue par le serveur.</summary>
        public Snapshot TakeSnapshot() {
            lock (sync) {
                return new Snapshot {
                    HasSelection = HasSelection,
                    SelectedName = SelectedName,
                    SelectedType = SelectedType,
                    SelectedRaDeg = SelectedRaDeg,
                    SelectedDecDeg = SelectedDecDeg,
                    FrameRaDeg = FrameRaDeg,
                    FrameDecDeg = FrameDecDeg,
                    FrameRotationDeg = FrameRotationDeg,
                    FrameVisible = FrameVisible,
                    ViewRaDeg = ViewRaDeg,
                    ViewDecDeg = ViewDecDeg
                };
            }
        }

        public sealed class Snapshot {
            public bool HasSelection;
            public string SelectedName;
            public string SelectedType;
            public double SelectedRaDeg;
            public double SelectedDecDeg;
            public double FrameRaDeg;
            public double FrameDecDeg;
            public double FrameRotationDeg;
            public bool FrameVisible;
            public double ViewRaDeg;
            public double ViewDecDeg;
        }
    }
}
