using System.Threading;

namespace TunnelDesk.UI;

public partial class App : System.Windows.Application
{
    private Mutex? single;
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        single = new Mutex(true, @"Global\TunnelDesk.Client.v1", out var created);
        if (!created) { System.Windows.MessageBox.Show("TunnelDesk уже запущен. Проверьте системный трей."); Shutdown(); return; }
        var window = new MainWindow(); MainWindow = window; window.Show();
        SessionEnding += (_, _) =>
        {
            try { Task.Run(window.Engine.DisconnectAsync).Wait(TimeSpan.FromSeconds(7)); } catch { }
            window.Engine.EmergencyStop();
        };
    }
    protected override void OnExit(System.Windows.ExitEventArgs e)
    {
        if (MainWindow is MainWindow window) window.Engine.EmergencyStop();
        single?.Dispose(); base.OnExit(e);
    }
}
