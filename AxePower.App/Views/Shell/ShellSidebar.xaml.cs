using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace AxePower.App.Views.Shell;

/// <summary>The navigation sidebar: branding, the four navigation groups, Settings and the profile entry.</summary>
public partial class ShellSidebar : UserControl
{
    public ShellSidebar()
    {
        InitializeComponent();
    }

    private void OnAuthorLinkClick(object sender, RoutedEventArgs e)
    {
        const string url = "https://www.mrabhimanyu.com/";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            try
            {
                Process.Start(new ProcessStartInfo("cmd", $"/c start \"\" \"{url}\"") { CreateNoWindow = true, UseShellExecute = false });
            }
            catch (Exception) { /* Best-effort browser launch for author credit link. */ }
        }
        e.Handled = true;
    }

    private void OnAuthorLinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception) { /* Best-effort browser launch for author credit link. */ }
        e.Handled = true;
    }
}
