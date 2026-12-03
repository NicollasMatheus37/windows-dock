using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>Um recurso de acessibilidade que liga e desliga.</summary>
public abstract class AccessibilityFeature : ObservableObject
{
    protected AccessibilityFeature(string name, string glyph)
    {
        Name = name;
        Glyph = glyph;
    }

    public string Name { get; }
    public string Glyph { get; }

    private bool _isOn;
    public bool IsOn { get => _isOn; protected set => Set(ref _isOn, value); }

    public abstract void Refresh();

    public void Toggle()
    {
        try
        {
            SetState(!IsOn);
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao alternar {Name}", ex);
        }
    }

    protected abstract void SetState(bool on);
}

/// <summary>Recurso que é um programa do Windows: ligado = processo aberto.</summary>
public sealed class ProcessFeature : AccessibilityFeature
{
    private readonly string _exe;

    public ProcessFeature(string name, string glyph, string exe) : base(name, glyph) => _exe = exe;

    private string ProcessName => Path.GetFileNameWithoutExtension(_exe);

    public override void Refresh()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        IsOn = processes.Length > 0;
        foreach (var process in processes)
            process.Dispose();
    }

    protected override void SetState(bool on)
    {
        if (on)
        {
            string path = Path.Combine(Environment.SystemDirectory, _exe);
            Process.Start(new ProcessStartInfo(File.Exists(path) ? path : _exe) { UseShellExecute = true })?.Dispose();
            IsOn = true; // o processo leva um instante para aparecer
            return;
        }

        IsOn = false;
        string exe = _exe;
        Task.Run(() =>
        {
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            {
                using (process)
                {
                    try
                    {
                        // Pede para fechar como o usuário faria; se não fechar, encerra.
                        if (!process.CloseMainWindow() || !process.WaitForExit(1500))
                            process.Kill();
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Falha ao fechar {exe}", ex);
                    }
                }
            }
        });
    }
}

/// <summary>Teclas de aderência (SystemParametersInfo).</summary>
public sealed class StickyKeysFeature : AccessibilityFeature
{
    public StickyKeysFeature() : base("Teclas de aderência", "\uE765")
    {
    }

    public override void Refresh()
    {
        var keys = new STICKYKEYS { cbSize = (uint)Marshal.SizeOf<STICKYKEYS>() };
        if (SystemParametersInfo(SPI_GETSTICKYKEYS, keys.cbSize, ref keys, 0))
            IsOn = (keys.dwFlags & SKF_STICKYKEYSON) != 0;
    }

    protected override void SetState(bool on)
    {
        var keys = new STICKYKEYS { cbSize = (uint)Marshal.SizeOf<STICKYKEYS>() };
        if (!SystemParametersInfo(SPI_GETSTICKYKEYS, keys.cbSize, ref keys, 0))
            return;
        keys.dwFlags = on ? keys.dwFlags | SKF_STICKYKEYSON : keys.dwFlags & ~SKF_STICKYKEYSON;
        SystemParametersInfo(SPI_SETSTICKYKEYS, keys.cbSize, ref keys, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        Refresh();
    }

    private const uint SPI_GETSTICKYKEYS = 0x003A;
    private const uint SPI_SETSTICKYKEYS = 0x003B;
    private const uint SKF_STICKYKEYSON = 0x00000001;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    [StructLayout(LayoutKind.Sequential)]
    private struct STICKYKEYS
    {
        public uint cbSize;
        public uint dwFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref STICKYKEYS value, uint winIni);
}

public sealed class AccessibilityService
{
    public ObservableCollection<AccessibilityFeature> Features { get; } = new()
    {
        new ProcessFeature("Lupa", "\uE71E", "magnify.exe"),
        new ProcessFeature("Narrador", "\uE7F5", "narrator.exe"),
        new ProcessFeature("Teclado virtual", "\uE765", "osk.exe"),
        new StickyKeysFeature(),
    };

    /// <summary>Legendas ao vivo (tem botão próprio nas configurações rápidas).</summary>
    public ProcessFeature LiveCaptions { get; } = new("Legendas ao vivo", "\uED1E", "LiveCaptions.exe");

    public void Refresh()
    {
        foreach (var feature in Features)
            SafeRefresh(feature);
        SafeRefresh(LiveCaptions);
    }

    private static void SafeRefresh(AccessibilityFeature feature)
    {
        try
        {
            feature.Refresh();
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao ler {feature.Name}", ex);
        }
    }
}
