using System.Windows;
using GlassDock.Native;

namespace GlassDock.UI.Dialogs;

public partial class FirstRunAutoStartDialog : Window
{
    public bool AllowAutoStart { get; private set; }

    public FirstRunAutoStartDialog()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
    }

    private void Allow_Click(object sender, RoutedEventArgs e)
    {
        AllowAutoStart = true;
        DialogResult = true;
        Close();
    }

    private void Decline_Click(object sender, RoutedEventArgs e)
    {
        AllowAutoStart = false;
        DialogResult = false;
        Close();
    }
}
