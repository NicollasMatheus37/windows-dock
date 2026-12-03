namespace WindowsDock;

internal static class AppPaths
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsDock");

    public static string LogFile => Path.Combine(DataDir, "dock.log");

    /// <summary>Estado original da taskbar, salvo enquanto a dock a mantém oculta.</summary>
    public static string TaskbarStateFile => Path.Combine(DataDir, "taskbar-state.txt");

    public static void EnsureDataDir() => Directory.CreateDirectory(DataDir);
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                AppPaths.EnsureDataDir();
                var info = new FileInfo(AppPaths.LogFile);
                if (info.Exists && info.Length > 1_000_000)
                    info.Delete();

                File.AppendAllText(AppPaths.LogFile,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {level} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // log nunca pode derrubar a dock
        }
    }
}
