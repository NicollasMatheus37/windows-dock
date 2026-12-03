using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>Uma linha da lista "apps mais pesados".</summary>
public sealed record ProcessUsage(string Name, ImageSource? Icon, string Cpu, string Memory);

/// <summary>
/// CPU, RAM, GPU, disco, rede e apps mais pesados, pelos contadores do Windows (a cada 2 s).
/// CPU e RAM são lidos sempre (botão da barra); o resto só com o pop-up aberto.
/// </summary>
public sealed class PerformanceService : ObservableObject, IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly object _gate = new();
    private readonly PdhQuery _baseQuery;
    private readonly IntPtr? _cpuUtility;
    private readonly IntPtr? _cpuPerformance;
    private readonly double _baseMhz;

    private PdhQuery? _detailQuery;
    private IntPtr? _gpuEngine, _gpuMemory, _diskIdle, _netReceived, _netSent, _procCpu, _procMemory, _procId;
    private bool _sampling;
    private int _detailUsers;

    // Nome e ícone por processo (o executável é lido uma vez).
    private readonly Dictionary<string, (string Name, string? Path)> _processInfo = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);

    private (string Name, double TotalGb)? _gpuInfo;

    public PerformanceService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _baseQuery = new PdhQuery();
        _cpuUtility = _baseQuery.Add(@"\Processor Information(_Total)\% Processor Utility")
                      ?? _baseQuery.Add(@"\Processor(_Total)\% Processor Time");
        _cpuPerformance = _baseQuery.Add(@"\Processor Information(_Total)\% Processor Performance");
        _baseQuery.Collect();
        _baseMhz = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0) is int mhz ? mhz : 0;

        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = Interval };
        _timer.Tick += (_, _) => Sample();
        _timer.Start();
    }

    // ── Valores ─────────────────────────────────────────────────────────────

    private double _cpu;
    public double Cpu { get => _cpu; private set => Set(ref _cpu, value); }

    private string _cpuDetail = "";
    public string CpuDetail { get => _cpuDetail; private set => Set(ref _cpuDetail, value); }

    private double _ram;
    public double Ram { get => _ram; private set => Set(ref _ram, value); }

    private string _ramDetail = "";
    public string RamDetail { get => _ramDetail; private set => Set(ref _ramDetail, value); }

    private double? _gpu;
    public double? Gpu { get => _gpu; private set => Set(ref _gpu, value); }

    private string _gpuDetail = "";
    public string GpuDetail { get => _gpuDetail; private set => Set(ref _gpuDetail, value); }

    private double? _disk;
    public double? Disk { get => _disk; private set => Set(ref _disk, value); }

    private string _diskDetail = "";
    public string DiskDetail { get => _diskDetail; private set => Set(ref _diskDetail, value); }

    private string _network = "";
    public string Network { get => _network; private set => Set(ref _network, value); }

    public ObservableCollection<ProcessUsage> TopApps { get; } = new();

    public string ToolTip => $"CPU {Cpu:0}% · RAM {Ram:0}% ({RamDetail})";

    // ── Detalhes (pop-up aberto) ────────────────────────────────────────────

    /// <summary>Liga a leitura de GPU, disco, rede e processos; devolve o que a desliga.</summary>
    public IDisposable BeginDetails()
    {
        lock (_gate)
        {
            if (_detailUsers++ == 0)
            {
                _detailQuery = new PdhQuery();
                _gpuEngine = _detailQuery.Add(@"\GPU Engine(*)\Utilization Percentage");
                _gpuMemory = _detailQuery.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
                _diskIdle = _detailQuery.Add(@"\PhysicalDisk(*)\% Idle Time");
                _netReceived = _detailQuery.Add(@"\Network Interface(*)\Bytes Received/sec");
                _netSent = _detailQuery.Add(@"\Network Interface(*)\Bytes Sent/sec");
                _procCpu = _detailQuery.Add(@"\Process(*)\% Processor Time");
                _procMemory = _detailQuery.Add(@"\Process(*)\Working Set - Private");
                _procId = _detailQuery.Add(@"\Process(*)\ID Process");
                _detailQuery.Collect();
            }
        }

        // Primeira leitura logo (as taxas precisam de duas coletas).
        _dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            await Task.Delay(700);
            Sample();
        });
        return new DetailsLease(this);
    }

    private void EndDetails()
    {
        lock (_gate)
        {
            if (--_detailUsers > 0)
                return;
            _detailQuery?.Dispose();
            _detailQuery = null;
        }
    }

    private sealed class DetailsLease : IDisposable
    {
        private PerformanceService? _owner;

        public DetailsLease(PerformanceService owner) => _owner = owner;

        public void Dispose()
        {
            _owner?.EndDetails();
            _owner = null;
        }
    }

    // ── Coleta ──────────────────────────────────────────────────────────────

    private sealed class Snapshot
    {
        public double Cpu;
        public double? CpuGhz;
        public double RamUsedGb, RamTotalGb, RamPercent;
        public bool Detailed;
        public double? Gpu, GpuUsedGb;
        public double? Disk;
        public double NetDown, NetUp;
        public List<(string Name, string Path, double Cpu, double Memory)> Top = new();
    }

    private void Sample()
    {
        if (_sampling)
            return;
        _sampling = true;
        Task.Run(Collect).ContinueWith(task =>
        {
            _sampling = false;
            if (task.IsFaulted)
            {
                Log.Error("Falha ao ler o desempenho", task.Exception);
                return;
            }
            _dispatcher.BeginInvoke(() => Apply(task.Result));
        });
    }

    private Snapshot Collect()
    {
        var s = new Snapshot();

        lock (_gate)
        {
            _baseQuery.Collect();
            s.Cpu = Math.Clamp(_baseQuery.Value(_cpuUtility) ?? 0, 0, 100);
            if (_baseMhz > 0 && _baseQuery.Value(_cpuPerformance) is { } perf)
                s.CpuGhz = _baseMhz * perf / 100 / 1000;

            if (_detailQuery is { } detail && detail.Collect())
            {
                s.Detailed = true;
                s.Gpu = GpuUtilization(detail.Values(_gpuEngine));
                var gpuMemory = detail.Values(_gpuMemory);
                s.GpuUsedGb = gpuMemory.Count > 0 ? gpuMemory.Max(v => v.Value) / (1L << 30) : null;

                var disks = detail.Values(_diskIdle).Where(d => d.Instance != "_Total").ToList();
                s.Disk = disks.Count > 0 ? Math.Clamp(100 - disks.Min(d => d.Value), 0, 100) : null;

                s.NetDown = detail.Values(_netReceived).Where(n => IsPhysicalAdapter(n.Instance)).Sum(n => n.Value);
                s.NetUp = detail.Values(_netSent).Where(n => IsPhysicalAdapter(n.Instance)).Sum(n => n.Value);

                s.Top = TopProcesses(detail);
            }
        }

        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref memory))
        {
            s.RamTotalGb = memory.ullTotalPhys / (double)(1L << 30);
            s.RamUsedGb = (memory.ullTotalPhys - memory.ullAvailPhys) / (double)(1L << 30);
            s.RamPercent = memory.dwMemoryLoad;
        }

        if (s.Detailed)
            _gpuInfo ??= ReadGpuInfo();

        return s;
    }

    /// <summary>Como o Gerenciador de Tarefas: soma por motor (3D, cópia, vídeo...) e pega o maior.</summary>
    private static double? GpuUtilization(List<(string Instance, double Value)> engines)
    {
        if (engines.Count == 0)
            return null;
        var perEngine = engines
            .GroupBy(e =>
            {
                // pid_1234_luid_0x..._0x..._phys_0_eng_3_engtype_3D → luid_..._phys_0_eng_3
                int start = e.Instance.IndexOf("luid_", StringComparison.Ordinal);
                int end = e.Instance.IndexOf("_engtype_", StringComparison.Ordinal);
                return start >= 0 && end > start ? e.Instance[start..end] : e.Instance;
            })
            .Select(g => g.Sum(e => e.Value));
        return Math.Clamp(perEngine.DefaultIfEmpty(0).Max(), 0, 100);
    }

    private static bool IsPhysicalAdapter(string name) =>
        !(name.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("isatap", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("Teredo", StringComparison.OrdinalIgnoreCase) ||
          name.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Os 3 apps que mais usam CPU, somando os processos de mesmo nome (ex.: abas do Chrome).
    /// Componentes do Windows (executáveis na pasta do Windows ou inacessíveis) ficam de fora.
    /// </summary>
    private List<(string Name, string Path, double Cpu, double Memory)> TopProcesses(PdhQuery query)
    {
        // As instâncias se chamam "chrome", "chrome#1", "chrome#2"...
        static string BaseName(string instance)
        {
            int hash = instance.IndexOf('#');
            return hash >= 0 ? instance[..hash] : instance;
        }

        var memory = new Dictionary<string, double>();
        foreach (var (instance, value) in query.Values(_procMemory))
            memory.TryAdd(instance, value);
        var ids = new Dictionary<string, int>();
        foreach (var (instance, value) in query.Values(_procId))
            ids.TryAdd(instance, (int)value);
        int cores = Environment.ProcessorCount;

        return query.Values(_procCpu)
            .Where(v => v.Instance is not ("_Total" or "Idle" or "System" or "Memory Compression" or "Registry"))
            .GroupBy(v => BaseName(v.Instance), StringComparer.OrdinalIgnoreCase)
            .Select(g => (
                Process: g.Key,
                Cpu: g.Sum(v => v.Value) / cores,
                Memory: g.Sum(v => memory.GetValueOrDefault(v.Instance)),
                Pid: g.Select(v => ids.GetValueOrDefault(v.Instance)).FirstOrDefault(pid => pid > 0)))
            .OrderByDescending(p => p.Cpu)
            .ThenByDescending(p => p.Memory)
            .Select(p => (Info: ProcessInfo(p.Process, p.Pid), p.Cpu, p.Memory))
            .Where(p => p.Info.Path is { } path && !path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase))
            .Take(3)
            .Select(p => (p.Info.Name, p.Info.Path!, p.Cpu, p.Memory))
            .ToList();
    }

    private void Apply(Snapshot s)
    {
        Cpu = s.Cpu;
        CpuDetail = s.CpuGhz is { } ghz ? $"{ghz.ToString("0.00", PtBr)} GHz" : "";
        Ram = s.RamPercent;
        RamDetail = $"{s.RamUsedGb.ToString("0.0", PtBr)} de {s.RamTotalGb.ToString("0", PtBr)} GB";

        if (s.Detailed)
        {
            Gpu = s.Gpu;
            var info = _gpuInfo;
            string memory = s.GpuUsedGb is { } used
                ? info is { TotalGb: > 0 } i ? $"{used.ToString("0.0", PtBr)} de {i.TotalGb.ToString("0", PtBr)} GB" : $"{used.ToString("0.0", PtBr)} GB"
                : "";
            GpuDetail = string.Join(" · ", new[] { memory, info?.Name ?? "" }.Where(x => x.Length > 0));

            Disk = s.Disk;
            DiskDetail = SystemDriveDetail();
            Network = $"↓ {FormatRate(s.NetDown)}   ↑ {FormatRate(s.NetUp)}";

            TopApps.Clear();
            foreach (var (name, path, cpu, bytes) in s.Top)
            {
                TopApps.Add(new ProcessUsage(name, IconFor(path), $"{cpu.ToString("0.0", PtBr)}%", FormatBytes(bytes)));
            }
        }

        OnPropertyChanged(nameof(ToolTip));
    }

    private static string SystemDriveDetail()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            double total = drive.TotalSize / (double)(1L << 30);
            double used = total - drive.AvailableFreeSpace / (double)(1L << 30);
            return $"{drive.Name.TrimEnd('\\')} {used.ToString("0", PtBr)} de {total.ToString("0", PtBr)} GB usados";
        }
        catch
        {
            return "";
        }
    }

    private static string FormatRate(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1 << 20 => $"{(bytesPerSecond / (1 << 20)).ToString("0.0", PtBr)} MB/s",
        >= 1 << 10 => $"{(bytesPerSecond / (1 << 10)).ToString("0", PtBr)} KB/s",
        _ => $"{bytesPerSecond:0} B/s",
    };

    private static string FormatBytes(double bytes) => bytes >= 1L << 30
        ? $"{(bytes / (1L << 30)).ToString("0.0", PtBr)} GB"
        : $"{(bytes / (1 << 20)).ToString("0", PtBr)} MB";

    // ── GPU: nome e memória total (registro do driver de vídeo) ─────────────

    private static (string Name, double TotalGb)? ReadGpuInfo()
    {
        try
        {
            using var display = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (display is null)
                return null;

            (string Name, double TotalGb)? best = null;
            foreach (string sub in display.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
            {
                using var key = display.OpenSubKey(sub);
                if (key?.GetValue("HardwareInformation.qwMemorySize") is not long bytes)
                    continue;
                string name = key.GetValue("DriverDesc") as string ?? "GPU";
                double gb = bytes / (double)(1L << 30);
                if (best is null || gb > best.Value.TotalGb)
                    best = (name, gb);
            }
            return best;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler as informações da GPU", ex);
            return null;
        }
    }

    // ── Processos ───────────────────────────────────────────────────────────

    private (string Name, string? Path) ProcessInfo(string process, int pid)
    {
        if (_processInfo.TryGetValue(process, out var info))
            return info;

        string? path = ProcessPath(pid);
        string name = process;
        if (path is not null)
        {
            try
            {
                string? description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                if (!string.IsNullOrWhiteSpace(description))
                    name = description.Trim();
            }
            catch
            {
                // sem descrição
            }
        }

        info = (name, path);
        _processInfo[process] = info;
        return info;
    }

    private ImageSource? IconFor(string? path)
    {
        if (path is null)
            return null;
        if (_icons.TryGetValue(path, out var icon))
            return icon;
        icon = null;
        var info = new SHFILEINFO();
        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), SHGFI_ICON | SHGFI_SMALLICON) != IntPtr.Zero &&
            info.hIcon != IntPtr.Zero)
        {
            try
            {
                var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(info.hIcon, System.Windows.Int32Rect.Empty,
                    System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                icon = bitmap;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
        _icons[path] = icon;
        return icon;
    }

    private static string? ProcessPath(int pid)
    {
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return null;
        try
        {
            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        lock (_gate)
        {
            _detailQuery?.Dispose();
            _baseQuery.Dispose();
        }
    }

    // ── P/Invoke ────────────────────────────────────────────────────────────

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint SHGFI_ICON = 0x100;
    private const uint SHGFI_SMALLICON = 0x1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
