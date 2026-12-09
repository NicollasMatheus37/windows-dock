using System.Windows;
using System.Windows.Threading;
using ManagedShell;
using ManagedShell.Common.Enums;
using WindowsDock.Shell;
using WindowsDock.Theming;

namespace WindowsDock;

public partial class App : Application
{
    private ShellManager? _shell;
    private DockWindow? _dock;
    private DispatcherTimer? _taskbarGuard;
    private int _shuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Task com exceção não observada", args.Exception);
            args.SetObserved();
        };

        if (TaskbarController.HasSavedState)
            Log.Info("A execução anterior não restaurou a taskbar; o estado original salvo será mantido");

        ThemeManager.Initialize(Resources);

        // Padrão: abrir junto com o Windows (só na primeira execução; depois manda o painel).
        if (!Settings.DockSettings.Current.AutostartConfigured)
        {
            try
            {
                Autostart.Set(true);
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao ligar o início com o Windows", ex);
            }
            Settings.DockSettings.Current.AutostartConfigured = true;
            Settings.DockSettings.Current.Save();
        }

        var config = ShellManager.DefaultShellConfig;
        config.TaskIconSize = IconSize.Large;
        _shell = new ShellManager(config);

        // Oculta a taskbar antes de registrar a AppBar para a dock já nascer na base da tela.
        TaskbarController.EnsureHidden();

        _dock = new DockWindow(_shell);
        _dock.ExitRequested += (_, _) => ExitDock();
        _dock.SourceInitialized += (_, _) =>
        {
            Watchdog.Launch(_dock.Handle);
            StartTaskbarGuard();
            ScheduleTrayReRegistration();
        };
        _dock.Show();
    }

    /// <summary>
    /// A bandeja do ManagedShell pede os ícones aos apps uma vez só, ao abrir. No logon muitos apps
    /// ainda estão subindo e registram o ícone na taskbar oculta do Explorer, então a dock repete o
    /// pedido algumas vezes nos primeiros minutos (ícones repetidos são só atualizados).
    /// </summary>
    private static void ScheduleTrayReRegistration()
    {
        foreach (int seconds in new[] { 10, 30, 60, 120 })
        {
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                TaskbarController.BroadcastTaskbarCreated();
            };
            timer.Start();
        }
    }

    /// <summary>O Explorer volta a mostrar a taskbar em vários casos (tecla Win, reinício); oculta de novo.</summary>
    private void StartTaskbarGuard()
    {
        _taskbarGuard = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        _taskbarGuard.Tick += (_, _) =>
        {
            try
            {
                TaskbarController.EnsureHidden();
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao ocultar a taskbar", ex);
            }
        };
        _taskbarGuard.Start();
    }

    public void ExitDock(int exitCode = 0)
    {
        if (Interlocked.Exchange(ref _shuttingDown, 1) == 1)
            return;

        Log.Info("Encerrando a dock");
        _taskbarGuard?.Stop();
        SafeRestoreTaskbar();

        try
        {
            _dock?.FlushSettings();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao salvar o layout", ex);
        }

        try
        {
            Flyouts.Flyout.CloseCurrent();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao fechar o pop-up", ex);
        }

        try
        {
            if (_dock is not null)
            {
                _dock.AllowClose = true;
                _dock.Close();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao fechar a janela da dock", ex);
        }

        try
        {
            // Desliga a bandeja do ManagedShell e avisa os apps para devolverem os ícones ao Explorer.
            _shell?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao liberar o ManagedShell", ex);
        }

        Shutdown(exitCode);
    }

    private static void SafeRestoreTaskbar()
    {
        try
        {
            TaskbarController.Restore(forgetSavedState: true);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao restaurar a taskbar", ex);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Logoff/desligamento: devolve a taskbar para o próximo login não começar sem ela.
        Log.Info($"Sessão encerrando ({e.ReasonSessionEnding})");
        _taskbarGuard?.Stop();
        SafeRestoreTaskbar();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (TaskbarController.HasSavedState)
            SafeRestoreTaskbar();
        base.OnExit(e);
    }

    private readonly Queue<DateTime> _recentUiErrors = new();

    /// <summary>
    /// Um erro isolado na interface (num widget, num pop-up) é registrado e a dock segue.
    /// Uma rajada de erros indica estado quebrado: a dock encerra e devolve a taskbar.
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Exceção não tratada na interface", e.Exception);
        e.Handled = true;

        DateTime now = DateTime.UtcNow;
        _recentUiErrors.Enqueue(now);
        while (_recentUiErrors.Count > 0 && now - _recentUiErrors.Peek() > TimeSpan.FromSeconds(30))
            _recentUiErrors.Dequeue();
        if (_recentUiErrors.Count < 5)
            return;

        Log.Error("Erros demais em pouco tempo; encerrando a dock");
        try
        {
            ExitDock(1);
        }
        catch
        {
            SafeRestoreTaskbar();
            Environment.Exit(1);
        }
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        Log.Error("Exceção fatal", e.ExceptionObject as Exception);
        SafeRestoreTaskbar();
    }
}
