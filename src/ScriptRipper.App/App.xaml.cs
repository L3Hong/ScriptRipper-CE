using System.Windows;

namespace ScriptRipper.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow();
        MainWindow = window;
        window.Show();
        if (e.Args.Length == 2 && e.Args[0] == "--session")
            await window.OpenCollectionAsync(e.Args[1]);
    }
}
