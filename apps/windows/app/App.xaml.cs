using Microsoft.UI.Xaml;

namespace Noren;

public partial class App : Application
{
    private MainWindow? window;
    public App() => InitializeComponent();
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        window = new MainWindow();
#if NOREN_LOCAL
        if (Local.Checks.Requested)
        {
            if (Local.Checks.HandRequested) window.Activate();
            else window.AppWindow.Show(false);
            _ = Local.Checks.Run(window);
            return;
        }
#endif
        window.Activate();
    }
}
