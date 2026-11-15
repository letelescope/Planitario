using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Planitario.Views {

    /// <summary>Petite fenêtre de confirmation aux couleurs du thème NINA, avec deux boutons nommés.</summary>
    public sealed class ConfirmDialog : Window {

        private ConfirmDialog(string message, string details, string ok, string cancel) {
            Title = "Planitario";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.ToolWindow;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            SetResourceReference(BackgroundProperty, "BackgroundBrush");

            var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 16), MaxWidth = 460 };
            var text = new TextBlock { Text = message, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            text.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
            panel.Children.Add(text);
            if (!string.IsNullOrEmpty(details)) {
                var d = new TextBlock { Text = details, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.8, TextWrapping = TextWrapping.Wrap };
                d.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
                panel.Children.Add(d);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var okButton = new Button { Content = ok, Width = 100, Height = 30, IsDefault = true };
            okButton.Click += (s, e) => { DialogResult = true; };
            var cancelButton = new Button { Content = cancel, Width = 100, Height = 30, Margin = new Thickness(10, 0, 0, 0), IsCancel = true };
            buttons.Children.Add(okButton);
            buttons.Children.Add(cancelButton);
            panel.Children.Add(buttons);
            Content = panel;
        }

        /// <summary>Affiche la question ; true si l'utilisateur confirme.</summary>
        public static bool Ask(Window owner, string message, string details, string ok = "Confirmer", string cancel = "Annuler") {
            var dlg = new ConfirmDialog(message, details, ok, cancel) { Owner = owner };
            return dlg.ShowDialog() == true;
        }
    }
}
