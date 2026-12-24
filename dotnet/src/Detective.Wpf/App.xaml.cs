using System;
using System.IO;
using System.Windows;
using Detective.ViewModels;

namespace Detective.Wpf;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var viewModel = new DetectiveViewModel
        {
            RepoPathInput = e.Args.Length > 0 ? e.Args[0] : Directory.GetCurrentDirectory(),
        };

        new MainWindow { DataContext = viewModel }.Show();
    }
}
