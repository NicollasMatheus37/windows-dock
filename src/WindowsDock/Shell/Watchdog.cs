using System.Diagnostics;
using static WindowsDock.Shell.Native;

namespace WindowsDock.Shell;

/// <summary>
/// Processo separado que vigia a dock e devolve a taskbar do Windows se ela:
/// <list type="bullet">
/// <item>fechar sem restaurar (crash, "Finalizar tarefa", exceção não tratada);</item>
/// <item>travar (janela sem responder por <see cref="HangThreshold"/>): a dock é encerrada,
/// a taskbar volta e a dock é aberta de novo.</item>
/// </list>
/// Logo depois de o PC voltar da suspensão o Windows reorganiza áudio, rede e telas, e a dock
/// pode ficar ocupada por vários segundos: nesse período o limite de travamento é maior.
/// Iniciado pela dock como <c>WindowsDock.exe --watchdog &lt;pid&gt; &lt;hwnd&gt;</c>.
/// </summary>
internal static class Watchdog
{
    public const string Argument = "--watchdog";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HangThreshold = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan HangThresholdAfterResume = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ResumeGrace = TimeSpan.FromMinutes(2);
    /// <summary>Intervalo entre duas voltas do laço que só se explica pelo PC ter dormido.</summary>
    private static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(15);
    /// <summary>A dock só é reaberta se tinha rodado pelo menos isso: evita laço de travar ao abrir.</summary>
    private static readonly TimeSpan MinUptimeToRelaunch = TimeSpan.FromMinutes(2);
    private const uint PingTimeoutMs = 2000;

    /// <summary>Dispara o watchdog para o processo atual.</summary>
    public static void Launch(IntPtr dockHwnd)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath indisponível");
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(Argument);
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add(dockHwnd.ToInt64().ToString());
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível iniciar o watchdog", ex);
        }
    }

    public static int Run(string[] args)
    {
        if (args.Length < 2 || !int.TryParse(args[1], out int pid))
            return 2;

        IntPtr dockHwnd = args.Length >= 3 && long.TryParse(args[2], out long h) ? new IntPtr(h) : IntPtr.Zero;

        Process dock;
        try
        {
            dock = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            // a dock já saiu antes de começarmos
            RestoreIfDockLeftItHidden();
            return 0;
        }

        Log.Info($"Watchdog vigiando a dock (pid {pid})");

        DateTime? unresponsiveSince = null;
        DateTime lastLoop = DateTime.UtcNow;
        DateTime graceUntil = DateTime.MinValue;
        bool relaunch = false, killedForHang = false;

        using (dock)
        {
            while (!dock.WaitForExit(PollInterval))
            {
                DateTime now = DateTime.UtcNow;
                if (now - lastLoop > SleepGap)
                {
                    Log.Info("PC voltou da suspensão; tolerando a dock ocupada por mais tempo");
                    graceUntil = now + ResumeGrace;
                    unresponsiveSince = null;
                }
                lastLoop = now;

                if (dockHwnd == IntPtr.Zero || !IsWindow(dockHwnd))
                    continue;

                if (IsResponsive(dockHwnd))
                {
                    unresponsiveSince = null;
                    continue;
                }

                unresponsiveSince ??= DateTime.UtcNow;
                TimeSpan threshold = DateTime.UtcNow < graceUntil ? HangThresholdAfterResume : HangThreshold;
                if (DateTime.UtcNow - unresponsiveSince >= threshold)
                {
                    // Não dá para só mostrar a taskbar com a dock viva e travada: o
                    // SHAppBarMessage é entregue primeiro à janela Shell_TrayWnd do
                    // ManagedShell, que pertence à dock, e ficaria bloqueado junto.
                    Log.Info($"Dock sem responder há {threshold.TotalSeconds:0} s; encerrando-a para devolver a taskbar");
                    killedForHang = true;
                    relaunch = Uptime(dock) >= MinUptimeToRelaunch;
                    try
                    {
                        dock.Kill();
                        dock.WaitForExit(5000);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Falha ao encerrar a dock travada", ex);
                    }
                    break;
                }
            }

            Log.Info($"Dock encerrou (código {SafeExitCode(dock)})");
        }

        RestoreIfDockLeftItHidden();
        if (relaunch)
            Relaunch();
        else if (killedForHang)
            Log.Info("A dock travou logo depois de abrir; não será reaberta automaticamente");
        return 0;
    }

    private static TimeSpan Uptime(Process p)
    {
        try { return DateTime.Now - p.StartTime; }
        catch { return TimeSpan.Zero; }
    }

    private static void Relaunch()
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("ProcessPath indisponível");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose();
            Log.Info("Dock reaberta depois do travamento");
        }
        catch (Exception ex)
        {
            Log.Error("Não foi possível reabrir a dock", ex);
        }
    }

    private static void RestoreIfDockLeftItHidden()
    {
        // Saída limpa: a dock já restaurou e apagou o estado salvo.
        if (TaskbarController.HasSavedState)
        {
            Log.Info("Dock saiu sem restaurar a taskbar; restaurando");
            TaskbarController.Restore(forgetSavedState: true, reRegisterTrayIcons: true);
        }
    }

    private static bool IsResponsive(IntPtr hwnd) =>
        SendMessageTimeout(hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero,
            SMTO_ABORTIFHUNG | SMTO_BLOCK, PingTimeoutMs, out _) != IntPtr.Zero;

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); }
        catch { return "?"; }
    }
}
