using System.ComponentModel.Composition;
using System.Windows;

namespace Planitario.Resources {

    [Export(typeof(ResourceDictionary))]
    public partial class Dockables : ResourceDictionary {

        public Dockables() {
            InitializeComponent();
        }
    }
}
