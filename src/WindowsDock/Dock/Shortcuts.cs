using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ManagedShell.ShellFolders;

namespace WindowsDock.Dock;

/// <summary>Leitura de atalhos (.lnk) e importação dos apps fixados na taskbar do Windows.</summary>
internal static partial class Shortcuts
{
    private static string TaskbarPinsFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");

    /// <summary>Cópias dos atalhos importados, usadas para abrir os apps.</summary>
    public static string ShortcutsFolder => Path.Combine(AppPaths.DataDir, "Atalhos");

    /// <summary>Apps fixados na taskbar do Windows, na ordem em que foram fixados.</summary>
    public static List<AppItem> ImportTaskbarPins()
    {
        var result = new List<AppItem>();
        if (!Directory.Exists(TaskbarPinsFolder))
            return result;

        // Copia os atalhos para a pasta da dock: se forem desafixados da taskbar do Windows,
        // o Windows apaga os originais.
        Directory.CreateDirectory(ShortcutsFolder);

        foreach (var file in new DirectoryInfo(TaskbarPinsFolder).GetFiles("*.lnk").OrderBy(f => f.CreationTimeUtc))
        {
            try
            {
                string copy = Path.Combine(ShortcutsFolder, file.Name);
                file.CopyTo(copy, overwrite: true);
                result.Add(FromShortcut(copy));
            }
            catch (Exception ex)
            {
                Log.Error($"Não foi possível importar o atalho {file.Name}", ex);
            }
        }

        Log.Info($"Importados {result.Count} apps fixados da taskbar do Windows");
        return result;
    }

    public static AppItem FromShortcut(string lnkPath)
    {
        var (target, arguments) = ReadTarget(lnkPath);
        string? aumid = ReadAumid(lnkPath);
        string? exe = string.IsNullOrWhiteSpace(target) ? null : target;

        // Apps "Squirrel" (Discord etc.): o atalho aponta para Update.exe --processStart App.exe.
        var squirrel = ProcessStartRegex().Match(arguments ?? "");
        if (exe is not null && squirrel.Success)
            exe = Path.Combine(Path.GetDirectoryName(exe)!, squirrel.Groups[1].Value.Trim('"'));

        // O atalho do Explorador de Arquivos não tem caminho de destino.
        if (exe is null && string.Equals(aumid, "Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        string name = Path.GetFileNameWithoutExtension(lnkPath);
        return new AppItem(name, aumid, exe, lnkPath, isPinned: true);
    }

    /// <summary>
    /// Se há um app no menu Iniciar com este AUMID (UWP, PWA, a maioria dos apps modernos),
    /// devolve o caminho para abri-lo por ele.
    /// </summary>
    public static string? AppsFolderPath(string? aumid)
    {
        if (string.IsNullOrEmpty(aumid))
            return null;

        string path = @"shell:AppsFolder\" + aumid;
        try
        {
            using var item = new ShellItem(path);
            return item.Loaded ? path : null;
        }
        catch
        {
            return null;
        }
    }

    [GeneratedRegex(@"--processStart\s+(""[^""]+""|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ProcessStartRegex();

    private static (string? Target, string? Arguments) ReadTarget(string lnkPath)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0);
            var buffer = new char[1024];
            link.GetPath(buffer, buffer.Length, IntPtr.Zero, 0);
            string target = new string(buffer).TrimEnd('\0');
            Array.Clear(buffer);
            link.GetArguments(buffer, buffer.Length);
            string arguments = new string(buffer).TrimEnd('\0');
            return (target, arguments);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    private static string? ReadAumid(string path)
    {
        var iid = typeof(IPropertyStore).GUID;
        try
        {
            SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0 /* GPS_DEFAULT */, ref iid, out var store);
            try
            {
                var key = AppUserModelIdKey;
                store.GetValue(ref key, out var value);
                try
                {
                    return value.vt == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.pointer) : null;
                }
                finally
                {
                    PropVariantClear(ref value);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(store);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao ler o AUMID de {path}", ex);
            return null;
        }
    }

    // ── COM ─────────────────────────────────────────────────────────────────

    private static PROPERTYKEY AppUserModelIdKey => new()
    {
        fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        pid = 5,
    };

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
        [FieldOffset(16)] public IntPtr padding;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PROPERTYKEY key);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
        void SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
        void Commit();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray)] char[] file, int max, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray)] char[] name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray)] char[] dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray)] char[] args, int max);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHGetPropertyStoreFromParsingName(string path, IntPtr bindCtx, int flags,
        ref Guid iid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PROPVARIANT value);
}
