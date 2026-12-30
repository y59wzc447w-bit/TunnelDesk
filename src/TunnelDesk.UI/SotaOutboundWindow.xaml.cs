using System.Windows;
using TunnelDesk.Core;

namespace TunnelDesk.UI;

public partial class SotaOutboundWindow : Window
{
    public SotaOutboundWindow(IReadOnlyList<ServerProfile> profiles)
    {
        InitializeComponent();
        Outbounds.ItemsSource = profiles;
        Outbounds.SelectedIndex = 0;
    }

    public ServerProfile? Selection => Outbounds.SelectedItem as ServerProfile;
    private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = Selection is not null;
}
