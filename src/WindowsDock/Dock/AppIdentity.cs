using System.Runtime.InteropServices;
using System.Text;
using ManagedShell.WindowsTasks;

namespace WindowsDock.Dock;

/// <summary>
/// Como o Windows identifica um app: pelo AppUserModelID (AUMID) quando existe, senão pelo
/// executável. É o que permite juntar janelas abertas a um app fixado.
/// </summary>
public sealed record AppIdentity(string? Aumid, string? ExePath)
{
    /// <summary>Chave para agrupar janelas de apps não fixados.</summary>
    public string Key => !string.IsNullOrEmpty(Aumid)
        ? "aumid:" + Aumid.ToLowerInvariant()
        : "path:" + (ExePath ?? "").ToLowerInvariant();

    private static readonly Dictionary<IntPtr, AppIdentity> Cache = new();

    public static AppIdentity For(ApplicationWindow window)
    {
        if (Cache.TryGetValue(window.Handle, out var cached))
            return cached;

        string? aumid = Normalize(window.AppUserModelID);
        string? exe = Normalize(window.WinFileName);

        // Apps empacotados (MSIX/Store) nem sempre marcam a janela: pergunta ao processo.
        if (aumid is null && window.ProcId is uint pid)
            aumid = PackagedAumid(pid);

        var identity = new AppIdentity(aumid, exe);
        Cache[window.Handle] = identity;
        Log.Info($"Janela identificada: aumid={aumid ?? "-"} exe={exe ?? "-"}");
        return identity;
    }

    public static void Forget(IntPtr handle) => Cache.Remove(handle);

    /// <summary>
    /// Pontuação de quanto a identidade de uma janela corresponde a um app:
    /// 2 = mesmo AUMID, 1 = mesmo executável, 0 = não corresponde.
    /// </summary>
    public static int Match(string? appAumid, string? appExe, AppIdentity window)
    {
        if (!string.IsNullOrEmpty(appAumid) && !string.IsNullOrEmpty(window.Aumid))
            return string.Equals(appAumid, window.Aumid, StringComparison.OrdinalIgnoreCase) ? 2 : 0;

        return ExeMatches(appExe, window.ExePath) ? 1 : 0;
    }

    /// <summary>
    /// Mesmo executável, ou mesmo nome de executável numa subpasta da pasta do app
    /// (apps "Squirrel", como o Discord, rodam de ...\Discord\app-1.2.3\Discord.exe).
    /// </summary>
    private static bool ExeMatches(string? appExe, string? windowExe)
    {
        if (string.IsNullOrEmpty(appExe) || string.IsNullOrEmpty(windowExe))
            return false;

        if (string.Equals(appExe, windowExe, StringComparison.OrdinalIgnoreCase))
            return true;

        string? appDir = Path.GetDirectoryName(appExe);
        return appDir is not null &&
               string.Equals(Path.GetFileName(appExe), Path.GetFileName(windowExe), StringComparison.OrdinalIgnoreCase) &&
               windowExe.StartsWith(appDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(IntPtr hProcess, ref uint length, StringBuilder? buffer);

    private static string? PackagedAumid(uint pid)
    {
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero)
            return null;
        try
        {
            uint length = 0;
            GetApplicationUserModelId(process, ref length, null);
            if (length == 0)
                return null;
            var buffer = new StringBuilder((int)length);
            return GetApplicationUserModelId(process, ref length, buffer) == 0 ? Normalize(buffer.ToString()) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }
}
