using NINA.Equipment.Interfaces.ViewModel;
using NINA.Profile.Interfaces;
using NINA.WPF.Base.ViewModel;
using Planitario.Core;
using Planitario.Views;
using System;
using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Input;

namespace Planitario.Dockables {

    /// <summary>Panneau "Planitario" de l'onglet Imagerie : ouvre la fenêtre et affiche l'état.</summary>
    [Export(typeof(IDockableVM))]
    public class PlanitarioDockableVM : DockableVM {

        [ImportingConstructor]
        public PlanitarioDockableVM(IProfileService profileService) : base(profileService) {
            Title = "Planitario";

            // Icône du panneau : voûte céleste (coupole sur l'horizon et trois étoiles), comme sur le bouton
            var dome = new System.Windows.Media.GeometryGroup();
            dome.Children.Add(System.Windows.Media.Geometry.Parse(DomeData));
            dome.Freeze();
            ImageGeometry = dome;

            OpenCommand = new SimpleCommand(_ => PlanitarioWindowManager.Show(), _ => PlanitarioPlugin.Current?.UseIntegratedPlanetarium == true);

            PlanitarioState.Instance.Changed += (s, e) => RaisePropertyChanged(nameof(LastImportText));
            PlanitarioPlugin.StatusChanged += OnPluginStatusChanged;
        }

        /// <summary>Même dessin que la ressource Planitario_DomeGeometry de Dockables.xaml.</summary>
        private const string DomeData =
            "M1,12 A7,7 0 0 1 15,12 L13.6,12 A5.6,5.6 0 0 0 2.4,12 Z M0,12.6 H16 V13.8 H0 Z " +
            "M8,5.2 L8.9,6.6 L8,8 L7.1,6.6 Z M4.6,9 L5.3,9.8 L4.6,10.6 L3.9,9.8 Z M11.3,8.1 L12,8.9 L11.3,9.7 L10.6,8.9 Z";

        public ICommand OpenCommand { get; }

        /// <summary>Ouvrir Planitario au démarrage de NINA (réglage partagé avec la page d'options du plugin).</summary>
        public bool OpenOnStartup {
            get => PlanitarioPlugin.Current?.OpenOnStartup ?? false;
            set {
                var plugin = PlanitarioPlugin.Current;
                if (plugin == null || plugin.OpenOnStartup == value) return;
                plugin.OpenOnStartup = value;
                RaisePropertyChanged();
            }
        }

        public string StatusText => PlanitarioPlugin.Current?.StatusText ?? "Plugin non initialisé.";

        public string LastImportText {
            get {
                var t = PlanitarioState.Instance.LastImportRequest;
                return t.HasValue ? $"Dernier Import : {t.Value:HH:mm:ss}" : "Aucun Import reçu pour l'instant.";
            }
        }

        private void OnPluginStatusChanged(object sender, EventArgs e) {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => {
                RaisePropertyChanged(nameof(StatusText));
                RaisePropertyChanged(nameof(OpenOnStartup));
                CommandManager.InvalidateRequerySuggested();
            }));
        }
    }

    /// <summary>Commande minimale, pour ne pas dépendre de la bibliothèque MVVM interne de NINA.</summary>
    public class SimpleCommand : ICommand {
        private readonly Action<object> execute;
        private readonly Func<object, bool> canExecute;

        public SimpleCommand(Action<object> execute, Func<object, bool> canExecute = null) {
            this.execute = execute;
            this.canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => canExecute?.Invoke(parameter) ?? true;

        public void Execute(object parameter) => execute(parameter);
    }
}
