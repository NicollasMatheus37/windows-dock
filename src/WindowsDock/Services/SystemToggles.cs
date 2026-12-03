using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>
/// Luz noturna. O Windows não tem API pública para ela: o estado fica em blobs do CloudStore
/// do usuário, que o próprio Windows observa e aplica quando mudam. Há um blob geral
/// (default$...bluelightreductionstate) e, nas versões recentes, um por monitor
/// ({guid}$...bluelightreductionstateperdevice), que é o que vale; a dock grava todos.
///
/// Formato: 43 42 01 00 | 0A 02 01 00 2A 06 | carimbo de tempo (varint, segundos Unix) |
/// 2A 2B 0E | tamanho do conteúdo | 43 42 01 00 | [10 00 se ligada] | resto. O carimbo
/// precisa ser o horário atual para o Windows aceitar a mudança.
/// </summary>
public sealed class NightLightService : ObservableObject
{
    private const string StoreKey = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current";
    private const string StateName = "windows.data.bluelightreduction.bluelightreductionstate";
    private const string PerDeviceName = "windows.data.bluelightreduction.bluelightreductionstateperdevice";

    private static readonly byte[] Magic = { 0x43, 0x42, 0x01, 0x00 };
    private static readonly byte[] OnMarker = { 0x10, 0x00 };

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private bool _isOn;
    public bool IsOn { get => _isOn; private set => Set(ref _isOn, value); }

    public NightLightService() => Refresh();

    /// <summary>Um blob de estado: onde fica e as posições que interessam.</summary>
    private sealed record Blob(string KeyPath, string ValueKey, byte[] Data, int TimeStart, int TimeEnd, int LengthIndex, int ContentStart, bool PerDevice)
    {
        public bool IsOn => Data.Length >= ContentStart + 2 && Data[ContentStart] == OnMarker[0] && Data[ContentStart + 1] == OnMarker[1];
        public long Time => ReadVarint(Data, TimeStart);
    }

    /// <summary>Blobs de estado da Luz noturna: os por monitor primeiro, o geral por último.</summary>
    private static List<Blob> ReadBlobs()
    {
        var blobs = new List<Blob>();
        using var store = Registry.CurrentUser.OpenSubKey(StoreKey);
        if (store is null)
            return blobs;

        foreach (string name in store.GetSubKeyNames())
        {
            bool perDevice = name.EndsWith("$" + PerDeviceName, StringComparison.OrdinalIgnoreCase);
            if (!perDevice && !name.EndsWith("$" + StateName, StringComparison.OrdinalIgnoreCase))
                continue;

            string valueKey = perDevice ? PerDeviceName : StateName;
            using var key = store.OpenSubKey($@"{name}\{valueKey}");
            if (key?.GetValue("Data") is byte[] data && Parse($@"{StoreKey}\{name}\{valueKey}", valueKey, data, perDevice) is { } blob)
                blobs.Add(blob);
        }
        return blobs.OrderByDescending(b => b.PerDevice).ToList();
    }

    private static Blob? Parse(string keyPath, string valueKey, byte[] data, bool perDevice)
    {
        // 43 42 01 00 0A 02 01 00 2A 06 <varint> 2A 2B 0E <len> 43 42 01 00 ...
        if (data.Length < 24 || !StartsWith(data, 0, Magic) || data[8] != 0x2A || data[9] != 0x06)
            return null;
        int timeEnd = 10;
        while (timeEnd < data.Length && (data[timeEnd] & 0x80) != 0)
            timeEnd++;
        timeEnd++; // último byte do varint
        int lengthIndex = timeEnd + 3;
        int contentStart = lengthIndex + 1 + Magic.Length;
        if (contentStart + 2 > data.Length || data[timeEnd] != 0x2A || data[timeEnd + 1] != 0x2B || data[timeEnd + 2] != 0x0E ||
            !StartsWith(data, lengthIndex + 1, Magic))
        {
            Log.Info($"Luz noturna: formato desconhecido em {valueKey}");
            return null;
        }
        return new Blob(keyPath, valueKey, data, 10, timeEnd, lengthIndex, contentStart, perDevice);
    }

    public void Refresh()
    {
        try
        {
            var blobs = ReadBlobs();
            IsAvailable = blobs.Count > 0;
            // Vale o estado gravado por último.
            IsOn = blobs.Count > 0 && blobs.MaxBy(b => b.Time)!.IsOn;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a Luz noturna", ex);
            IsAvailable = false;
        }
    }

    public void Toggle()
    {
        try
        {
            var blobs = ReadBlobs();
            if (blobs.Count == 0)
                return;

            bool turnOn = !blobs.MaxBy(b => b.Time)!.IsOn;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var blob in blobs)
            {
                using var key = Registry.CurrentUser.OpenSubKey(blob.KeyPath, writable: true);
                key?.SetValue("Data", Rewrite(blob, turnOn, now), RegistryValueKind.Binary);
            }
            IsOn = turnOn;
            Log.Info($"Luz noturna {(turnOn ? "ligada" : "desligada")} ({blobs.Count} blob(s))");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao alternar a Luz noturna", ex);
        }
    }

    private static byte[] Rewrite(Blob blob, bool turnOn, long now)
    {
        var bytes = new List<byte>(blob.Data);
        if (turnOn && !blob.IsOn)
        {
            bytes.InsertRange(blob.ContentStart, OnMarker);
            bytes[blob.LengthIndex] = (byte)(bytes[blob.LengthIndex] + OnMarker.Length);
        }
        else if (!turnOn && blob.IsOn)
        {
            bytes.RemoveRange(blob.ContentStart, OnMarker.Length);
            bytes[blob.LengthIndex] = (byte)(bytes[blob.LengthIndex] - OnMarker.Length);
        }

        // Carimbo de tempo novo (pode mudar de tamanho; o resto se desloca junto).
        bytes.RemoveRange(blob.TimeStart, blob.TimeEnd - blob.TimeStart);
        bytes.InsertRange(blob.TimeStart, WriteVarint(now));
        return bytes.ToArray();
    }

    private static bool StartsWith(byte[] data, int index, byte[] prefix)
    {
        if (index + prefix.Length > data.Length)
            return false;
        for (int i = 0; i < prefix.Length; i++)
        {
            if (data[index + i] != prefix[i])
                return false;
        }
        return true;
    }

    private static long ReadVarint(byte[] data, int index)
    {
        long value = 0;
        for (int shift = 0; index < data.Length; shift += 7, index++)
        {
            value |= (long)(data[index] & 0x7F) << shift;
            if ((data[index] & 0x80) == 0)
                break;
        }
        return value;
    }

    private static byte[] WriteVarint(long value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(b | 0x80) : b);
        } while (value != 0);
        return bytes.ToArray();
    }
}

/// <summary>Hotspot móvel: compartilha a conexão de internet atual (NetworkOperatorTetheringManager).</summary>
public sealed class HotspotService : ObservableObject
{
    private readonly Dispatcher _dispatcher;

    public HotspotService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Refresh();
        NetworkInformation.NetworkStatusChanged += _ => _dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
    }

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private bool _isOn;
    public bool IsOn { get => _isOn; private set => Set(ref _isOn, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }

    private string? _detail;
    /// <summary>Nome da rede do hotspot e quantos aparelhos estão conectados.</summary>
    public string? Detail { get => _detail; private set => Set(ref _detail, value); }

    private static NetworkOperatorTetheringManager? CreateManager()
    {
        var profile = NetworkInformation.GetInternetConnectionProfile();
        if (profile is null ||
            NetworkOperatorTetheringManager.GetTetheringCapabilityFromConnectionProfile(profile) != TetheringCapability.Enabled)
        {
            return null;
        }
        return NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
    }

    public void Refresh()
    {
        if (IsBusy)
            return;
        try
        {
            var manager = CreateManager();
            IsAvailable = manager is not null;
            var state = manager?.TetheringOperationalState;
            if (state != _lastState)
            {
                Log.Info($"Hotspot móvel: estado {state?.ToString() ?? "indisponível"}");
                _lastState = state;
            }
            IsOn = state == TetheringOperationalState.On;
            Detail = manager is null ? null
                : IsOn ? $"{manager.GetCurrentAccessPointConfiguration().Ssid} · {manager.ClientCount} conectado(s)"
                : manager.GetCurrentAccessPointConfiguration().Ssid;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o Hotspot móvel", ex);
            IsAvailable = false;
            IsOn = false;
        }
    }

    public async Task ToggleAsync()
    {
        if (IsBusy)
            return;
        bool turnOn = !IsOn;
        IsBusy = true;
        try
        {
            var manager = CreateManager();
            if (manager is null)
                return;
            IsOn = turnOn; // resposta imediata; o Refresh abaixo confirma
            var result = turnOn ? await manager.StartTetheringAsync() : await manager.StopTetheringAsync();
            if (result.Status != TetheringOperationStatus.Success)
                Log.Info($"Hotspot móvel: {result.Status} {result.AdditionalErrorMessage}");
            else
                Log.Info($"Hotspot móvel {(turnOn ? "ligado" : "desligado")}");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao alternar o Hotspot móvel", ex);
        }
        finally
        {
            IsBusy = false;
        }

        // O estado passa por "em transição" por alguns segundos; confere até assentar.
        for (int i = 0; i < 8; i++)
        {
            await Task.Delay(1000);
            Refresh();
            if (_lastState is not TetheringOperationalState.InTransition)
                break;
        }
    }

    private TetheringOperationalState? _lastState;
}

/// <summary>
/// Compartilhamento por proximidade: só mostra o estado. Ele fica em HKCU\...\CDP\SettingsPage
/// (e em HKCU\...\CDP), mas gravar ali não muda nada enquanto o Windows roda: o serviço guarda o
/// estado na memória e só as Configurações conseguem avisá-lo. Por isso o botão abre a página
/// das Configurações, como o da Economia de energia.
/// </summary>
public sealed class NearbySharingService : ObservableObject
{
    private const string SettingsPageKey = @"Software\Microsoft\Windows\CurrentVersion\CDP\SettingsPage";
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CDP";
    private const string NearShare = "NearShareChannelUserAuthzPolicy";

    public const string SettingsUri = "ms-settings:crossdevice";

    public NearbySharingService() => Refresh();

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private int _mode;
    /// <summary>0 = desligado, 1 = somente meus dispositivos, 2 = todos por perto.</summary>
    public int Mode
    {
        get => _mode;
        private set
        {
            if (Set(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsOn));
                OnPropertyChanged(nameof(Description));
            }
        }
    }

    public bool IsOn => Mode != 0;

    public string Description => Mode switch
    {
        1 => "Somente meus dispositivos",
        2 => "Todos nas proximidades",
        _ => "Desativado",
    };

    public void Refresh()
    {
        try
        {
            using var page = Registry.CurrentUser.OpenSubKey(SettingsPageKey);
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            object? value = page?.GetValue(NearShare) ?? key?.GetValue(NearShare);
            IsAvailable = page is not null || key is not null;
            Mode = value is int mode ? Math.Clamp(mode, 0, 2) : 0;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o Compartilhamento por proximidade", ex);
            IsAvailable = false;
        }
    }
}

/// <summary>
/// Atualizações do Windows à espera de reinício, como o ícone que o Windows 11 mostra na
/// bandeja. Consulta o Windows Update Agent (e as chaves de reinício pendente) a cada 10 min.
/// WINDOWSDOCK_FAKE_UPDATE=1 força o indicador (útil para testar).
/// </summary>
public sealed class WindowsUpdateService : ObservableObject
{
    private const string AutoUpdateKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired";
    private const string ServicingKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending";

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;

    public WindowsUpdateService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(10) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    private bool _rebootRequired;
    public bool RebootRequired { get => _rebootRequired; private set => Set(ref _rebootRequired, value); }

    public string ToolTip => "Atualizações do Windows: reinicie para concluir a instalação";

    public async Task RefreshAsync()
    {
        bool required = await Task.Run(Check);
        await _dispatcher.InvokeAsync(() =>
        {
            if (required != RebootRequired)
                Log.Info($"Windows Update: {(required ? "reinício pendente" : "nada pendente")}");
            RebootRequired = required;
        });
    }

    private static bool Check()
    {
        if (Environment.GetEnvironmentVariable("WINDOWSDOCK_FAKE_UPDATE") == "1")
            return true;

        try
        {
            using var autoUpdate = Registry.LocalMachine.OpenSubKey(AutoUpdateKey);
            using var servicing = Registry.LocalMachine.OpenSubKey(ServicingKey);
            if (autoUpdate is not null || servicing is not null)
                return true;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o reinício pendente no registro", ex);
        }

        try
        {
            // Microsoft.Update.SystemInfo.RebootRequired (Windows Update Agent, COM).
            if (Type.GetTypeFromProgID("Microsoft.Update.SystemInfo") is { } type &&
                Activator.CreateInstance(type) is { } info)
            {
                try
                {
                    return (bool)((dynamic)info).RebootRequired;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FinalReleaseComObject(info);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao consultar o Windows Update", ex);
        }
        return false;
    }
}
