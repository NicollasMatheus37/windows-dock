using System.Management;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>
/// Brilho do monitor principal (onde fica a dock): por DDC/CI em monitores externos, ou pelo
/// WMI na tela interna do notebook. As duas vias são lentas, então tudo roda fora da interface
/// e só o último valor pedido é aplicado.
/// </summary>
public sealed class BrightnessService : ObservableObject, IDisposable
{
    private enum Backend { None, Ddc, Wmi }

    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();   // estado da fila de escrita
    private readonly object _ioGate = new(); // acesso ao monitor (lento)
    private Backend _backend;
    private IntPtr _physicalMonitor;
    private int _ddcMin, _ddcMax = 100;
    private int? _pendingWrite;
    private bool _writerRunning;
    private bool _suppressWrite;

    public BrightnessService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private double _brightness;

    /// <summary>Brilho de 0 a 100 (escrever aqui muda o brilho do monitor).</summary>
    public double Brightness
    {
        get => _brightness;
        set
        {
            value = Math.Clamp(Math.Round(value), 0, 100);
            if (!Set(ref _brightness, value) || _suppressWrite)
                return;
            QueueWrite((int)value);
        }
    }

    /// <summary>Relê o brilho atual (ao abrir o pop-up).</summary>
    public void Refresh()
    {
        Task.Run(() =>
        {
            int? value = null;
            lock (_ioGate)
            {
                try
                {
                    if (_backend == Backend.None || !TryRead(out int current))
                    {
                        Detect();
                        value = _backend != Backend.None && TryRead(out current) ? current : null;
                    }
                    else
                    {
                        value = current;
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Falha ao ler o brilho", ex);
                }
            }

            _dispatcher.BeginInvoke(() =>
            {
                IsAvailable = value is not null;
                if (value is { } v)
                {
                    _suppressWrite = true;
                    Brightness = v;
                    _suppressWrite = false;
                }
            });
        });
    }

    private void Detect()
    {
        ReleaseMonitor();
        _backend = Backend.None;

        // 1) DDC/CI no monitor principal.
        IntPtr monitor = MonitorFromPoint(new POINT(), MONITOR_DEFAULTTOPRIMARY);
        if (GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, out uint count) && count > 0)
        {
            var monitors = new PHYSICAL_MONITOR[count];
            if (GetPhysicalMonitorsFromHMONITOR(monitor, count, monitors))
            {
                _physicalMonitor = monitors[0].hPhysicalMonitor;
                for (int i = 1; i < monitors.Length; i++)
                    DestroyPhysicalMonitor(monitors[i].hPhysicalMonitor);

                if (GetMonitorBrightness(_physicalMonitor, out uint min, out _, out uint max) && max > min)
                {
                    _ddcMin = (int)min;
                    _ddcMax = (int)max;
                    _backend = Backend.Ddc;
                    Log.Info($"Brilho via DDC/CI ({monitors[0].szPhysicalMonitorDescription})");
                    return;
                }
                ReleaseMonitor();
            }
        }

        // 2) Tela interna (WMI).
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
            using var results = searcher.Get();
            if (results.Count > 0)
            {
                _backend = Backend.Wmi;
                Log.Info("Brilho via WMI (tela interna)");
            }
        }
        catch (ManagementException)
        {
            // sem tela interna
        }

        if (_backend == Backend.None)
            Log.Info("Brilho: nenhum monitor com controle de brilho");
    }

    private bool TryRead(out int value)
    {
        value = 0;
        switch (_backend)
        {
            case Backend.Ddc:
                if (!GetMonitorBrightness(_physicalMonitor, out _, out uint current, out _))
                    return false;
                value = (int)Math.Round((current - _ddcMin) * 100.0 / (_ddcMax - _ddcMin));
                return true;

            case Backend.Wmi:
                try
                {
                    using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness");
                    using var results = searcher.Get();
                    foreach (ManagementObject item in results)
                    {
                        using (item)
                        {
                            value = Convert.ToInt32(item["CurrentBrightness"]);
                            return true;
                        }
                    }
                }
                catch (ManagementException)
                {
                }
                return false;

            default:
                return false;
        }
    }

    private void QueueWrite(int value)
    {
        lock (_gate)
        {
            _pendingWrite = value;
            if (_writerRunning)
                return;
            _writerRunning = true;
        }

        Task.Run(() =>
        {
            while (true)
            {
                int target;
                lock (_gate)
                {
                    if (_pendingWrite is not { } next)
                    {
                        _writerRunning = false;
                        return;
                    }
                    target = next;
                    _pendingWrite = null;
                }

                lock (_ioGate)
                {
                    try
                    {
                        Write(target);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Falha ao mudar o brilho", ex);
                    }
                }
            }
        });
    }

    private void Write(int value)
    {
        switch (_backend)
        {
            case Backend.Ddc:
                uint raw = (uint)Math.Round(_ddcMin + value * (_ddcMax - _ddcMin) / 100.0);
                if (!SetMonitorBrightness(_physicalMonitor, raw))
                    Log.Info($"DDC/CI recusou o brilho {value}");
                break;

            case Backend.Wmi:
                using (var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject item in results)
                    {
                        using (item)
                            item.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)value });
                    }
                }
                break;
        }
    }

    private void ReleaseMonitor()
    {
        if (_physicalMonitor != IntPtr.Zero)
        {
            DestroyPhysicalMonitor(_physicalMonitor);
            _physicalMonitor = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_ioGate)
            ReleaseMonitor();
    }

    // ── P/Invoke ────────────────────────────────────────────────────────────

    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitor(IntPtr monitor);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr monitor, uint brightness);
}
