using System.Diagnostics;
using static WindowsDock.Shell.Native;

namespace WindowsDock.Shell;

/// <summary>
/// Processo separado que vigia a dock e devolve a taskbar do Windows se ela:
/// <list type="bullet">
/// <item>fechar sem restaurar (crash, "Finalizar tarefa", exceção não tratada);</item>
/// <item>travar (janela sem responder por <see cref="HangThreshold"/>): a dock é encerrada
/// e a taskbar volta.</item>
/// </list>
/// Iniciado pela dock como <c>WindowsDock.exe --watchdog &lt;pid&gt; &lt;hwnd&gt;</c>.
/// </summary>
internal static class Watchdog
{
    public const string Argument = "--watchdog";

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HangThreshold = TimeSpan.FromSeconds(10);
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

        using (dock)
        {
            while (!dock.WaitForExit(PollInterval))
            {
                if (dockHwnd == IntPtr.Zero || !IsWindow(dockHwnd))
                    continue;

                if (IsResponsive(dockHwnd))
                {
                    unresponsiveSince = null;
                    continue;
                }

                unresponsiveSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - unresponsiveSince >= HangThreshold)
                {
                    // Não dá para só mostrar a taskbar com a dock viva e travada: o
                    // SHAppBarMessage é entregue primeiro à janela Shell_TrayWnd do
                    // ManagedShell, que pertence à dock, e ficaria bloqueado junto.
                    Log.Info($"Dock sem responder há {HangThreshold.TotalSeconds:0} s; encerrando-a para devolver a taskbar");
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
        return 0;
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
