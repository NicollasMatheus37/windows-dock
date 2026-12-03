using Microsoft.Win32;

namespace WindowsDock.Shell;

/// <summary>Início com o Windows pela chave Run do usuário (sem precisar de administrador).</summary>
internal static class Autostart
{
    public const string Argument = "--autostart";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WindowsDock";

    private static string Command => $"\"{Environment.ProcessPath}\" {Argument}";

    /// <summary>Ligado se a chave Run aponta para algum executável da dock.</summary>
    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string { Length: > 0 };
        }
    }

    /// <summary>Caminho registrado, para mostrar quando for diferente deste executável.</summary>
    public static string? RegisteredCommand
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) as string;
        }
    }

    public static bool PointsToThisExe =>
        RegisteredCommand?.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase) == true;

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, Command);
            Log.Info($"Início com o Windows ligado: {Command}");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
            Log.Info("Início com o Windows desligado");
        }
    }

    /// <summary>
    /// No logon o Explorer pode ainda estar montando a taskbar: espera ela existir (até 30 s)
    /// para a dock ocultá-la e registrar a bandeja sem disputa.
    /// </summary>
    public static void WaitForExplorer()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null) == IntPtr.Zero)
            Thread.Sleep(500);
        Thread.Sleep(2000); // deixa o Explorer terminar de carregar a bandeja
    }
}
