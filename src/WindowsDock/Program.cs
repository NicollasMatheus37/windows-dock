using System.Diagnostics;
using WindowsDock.Shell;

namespace WindowsDock;

public static class Program
{
    public const string RestoreTaskbarArgument = "--restore-taskbar";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == Watchdog.Argument)
            return Watchdog.Run(args);

        if (args.Contains(RestoreTaskbarArgument, StringComparer.OrdinalIgnoreCase))
            return EmergencyRestore();

        using var instance = new Mutex(true, @"Local\WindowsDock.Instance", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            Log.Info("Outra instância já está rodando; saindo");
            return 0;
        }

        Log.Info($"Dock iniciando (v{typeof(Program).Assembly.GetName().Version})");
        if (args.Contains(Autostart.Argument, StringComparer.OrdinalIgnoreCase))
            Autostart.WaitForExplorer();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    /// <summary>
    /// Saída de emergência: encerra qualquer dock (inclusive travada) e devolve a taskbar.
    /// </summary>
    private static int EmergencyRestore()
    {
        Log.Info("Restauração de emergência da taskbar solicitada");

        using var self = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName(self.ProcessName))
        {
            using (process)
            {
                if (process.Id == self.Id)
                    continue;
                try
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                catch (Exception ex)
                {
                    Log.Error($"Não foi possível encerrar o processo {process.Id}", ex);
                }
            }
        }

        TaskbarController.Restore(forgetSavedState: true, reRegisterTrayIcons: true);
        return 0;
    }
}
