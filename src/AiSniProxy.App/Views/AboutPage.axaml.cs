using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AiSniProxy.App.ViewModels;

namespace AiSniProxy.App.Views;

public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
    }

    [SupportedOSPlatform("windows")]
    private void OnOpenOriginal(object? sender, RoutedEventArgs e)
    {
        var url = (DataContext as AboutViewModel)?.OriginalProjectUrl;
        if (string.IsNullOrEmpty(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? url : "xdg-open",
                Arguments = OperatingSystem.IsWindows() ? string.Empty : url,
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
        }
    }
}
