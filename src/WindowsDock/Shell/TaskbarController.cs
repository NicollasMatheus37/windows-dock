using System.Diagnostics;
using System.Runtime.InteropServices;
using static WindowsDock.Shell.Native;

namespace WindowsDock.Shell;

/// <summary>
/// Oculta e restaura a taskbar do Windows (Shell_TrayWnd do Explorer).
///
/// Para a área de trabalho não ficar reservada pela taskbar oculta, ela é posta em
/// "ocultar automaticamente" — uma configuração persistente do Explorer. Por isso o
/// estado original é gravado em disco antes da primeira mudança e só é apagado depois
/// da restauração. Se a dock morrer sem restaurar, o watchdog, a próxima execução da
/// dock ou <c>WindowsDock.exe --restore-taskbar</c> usam esse arquivo para desfazer.
///
/// Esta classe não depende de WPF: é usada também pelo processo watchdog.
/// </summary>
internal static class TaskbarController
{
    private const string PrimaryTrayClass = "Shell_TrayWnd";
    private const string SecondaryTrayClass = "Shell_SecondaryTrayWnd";

    private static IntPtr _cachedTray;

    /// <summary>
    /// Garante que a taskbar principal está oculta. Barato o bastante para rodar em timer:
    /// só age quando o Explorer a mostrou de novo (tecla Win, reinício do Explorer etc.).
    /// </summary>
    public static void EnsureHidden()
    {
        if (_cachedTray == IntPtr.Zero || !IsWindow(_cachedTray))
            _cachedTray = FindExplorerWindow(PrimaryTrayClass);

        IntPtr tray = _cachedTray;
        if (tray == IntPtr.Zero || !IsWindowVisible(tray))
            return;

        int state = GetState(tray);
        SaveOriginalStateIfMissing(state);

        if ((state & ABS_AUTOHIDE) == 0)
            SetState(tray, (state & ABS_ALWAYSONTOP) | ABS_AUTOHIDE);

        SetWindowPos(tray, HWND_BOTTOM, 0, 0, 0, 0,
            SWP_HIDEWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// Mostra a taskbar e devolve o estado original (ou "sempre visível" se não houver
    /// estado salvo).
    /// </summary>
    /// <param name="forgetSavedState">Apaga o estado salvo (restauração definitiva).</param>
    /// <param name="reRegisterTrayIcons">
    /// Avisa os apps para registrarem de novo seus ícones de bandeja no Explorer. Necessário
    /// quando a dock morreu sem desligar a própria bandeja.
    /// </param>
    public static void Restore(bool forgetSavedState, bool reRegisterTrayIcons = false)
    {
        int? saved = LoadSavedState();
        int target = saved ?? ABS_ALWAYSONTOP;

        IntPtr tray = FindExplorerWindow(PrimaryTrayClass);
        if (tray != IntPtr.Zero)
        {
            if (GetState(tray) != target)
                SetState(tray, target);

            SetWindowPos(tray, IntPtr.Zero, 0, 0, 0, 0,
                SWP_SHOWWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        }

        foreach (IntPtr secondary in FindExplorerWindows(SecondaryTrayClass))
        {
            SetWindowPos(secondary, IntPtr.Zero, 0, 0, 0, 0,
                SWP_SHOWWINDOW | SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOZORDER);
        }

        if (reRegisterTrayIcons)
            BroadcastTaskbarCreated();

        if (forgetSavedState)
            DeleteSavedState();

        Log.Info($"Taskbar restaurada (estado {target}, salvo={saved?.ToString() ?? "nenhum"}, explorer={(tray != IntPtr.Zero)})");
    }

    /// <summary>
    /// Avisa todos os apps de que a bandeja "renasceu": cada um registra os ícones de novo na
    /// janela Shell_TrayWnd que estiver no topo (a da dock, enquanto ela roda).
    /// </summary>
    public static void BroadcastTaskbarCreated()
    {
        uint taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        if (taskbarCreated != 0)
            SendNotifyMessage(HWND_BROADCAST, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
    }

    public static bool HasSavedState => File.Exists(AppPaths.TaskbarStateFile);

    private static int GetState(IntPtr tray)
    {
        var abd = new APPBARDATA { cbSize = (uint)Marshal.SizeOf<APPBARDATA>(), hWnd = tray };
        return (int)SHAppBarMessage(ABM_GETSTATE, ref abd).ToUInt32();
    }

    private static void SetState(IntPtr tray, int state)
    {
        var abd = new APPBARDATA
        {
            cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
            hWnd = tray,
            lParam = new IntPtr(state),
        };
        SHAppBarMessage(ABM_SETSTATE, ref abd);
    }

    private static void SaveOriginalStateIfMissing(int currentState)
    {
        if (HasSavedState)
            return; // já salvo (inclusive de uma execução anterior que caiu): não sobrescrever

        AppPaths.EnsureDataDir();
        File.WriteAllText(AppPaths.TaskbarStateFile, currentState.ToString());
        Log.Info($"Estado original da taskbar salvo: {currentState}");
    }

    private static int? LoadSavedState()
    {
        try
        {
            if (HasSavedState && int.TryParse(File.ReadAllText(AppPaths.TaskbarStateFile).Trim(), out int state))
                return state;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler estado salvo da taskbar", ex);
        }
        return null;
    }

    private static void DeleteSavedState()
    {
        try
        {
            File.Delete(AppPaths.TaskbarStateFile);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao apagar estado salvo da taskbar", ex);
        }
    }

    private static IntPtr FindExplorerWindow(string className) =>
        FindExplorerWindows(className).FirstOrDefault();

    /// <summary>
    /// Janelas do Explorer com a classe dada. O ManagedShell cria a própria janela
    /// Shell_TrayWnd (para receber ícones de bandeja), então filtramos pelo processo.
    /// </summary>
    private static IEnumerable<IntPtr> FindExplorerWindows(string className)
    {
        IntPtr hwnd = IntPtr.Zero;
        while ((hwnd = FindWindowEx(IntPtr.Zero, hwnd, className, null)) != IntPtr.Zero)
        {
            if (IsExplorerWindow(hwnd))
                yield return hwnd;
        }
    }

    private static bool IsExplorerWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return false;

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return string.Equals(process.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
