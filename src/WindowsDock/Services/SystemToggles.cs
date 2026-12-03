using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>
/// Luz noturna. O Windows não tem API pública para ela: o estado fica num blob do CloudStore
/// do usuário, que o próprio Windows observa e aplica quando muda. Ligada, o byte 18 vale
/// 0x15 e há dois bytes extras (10 00) a partir do 23; desligada, 0x13 e sem esses bytes.
/// Os bytes 10–14 são um carimbo de tempo que precisa avançar para a mudança valer.
/// </summary>
public sealed class NightLightService : ObservableObject
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\" +
        @"default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private bool _isOn;
    public bool IsOn { get => _isOn; private set => Set(ref _isOn, value); }

    public NightLightService() => Refresh();

    private static byte[]? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue("Data") as byte[];
    }

    public void Refresh()
    {
        try
        {
            var data = Read();
            IsAvailable = data is { Length: > 24 };
            IsOn = IsAvailable && data![18] == 0x15;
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
            var data = Read();
            if (data is not { Length: > 24 })
                return;

            bool on = data[18] == 0x15;
            byte[] updated;
            if (on)
            {
                // Tira os bytes 10 00 da posição 23.
                updated = new byte[data.Length - 2];
                Array.Copy(data, 0, updated, 0, 23);
                Array.Copy(data, 25, updated, 23, data.Length - 25);
                updated[18] = 0x13;
            }
            else
            {
                updated = new byte[data.Length + 2];
                Array.Copy(data, 0, updated, 0, 23);
                updated[23] = 0x10;
                updated[24] = 0x00;
                Array.Copy(data, 23, updated, 25, data.Length - 23);
                updated[18] = 0x15;
            }

            for (int i = 10; i < 15; i++)
            {
                if (updated[i] != 0xFF)
                {
                    updated[i]++;
                    break;
                }
            }

            using var key = Registry.CurrentUser.OpenSubKey(Key, writable: true);
            key?.SetValue("Data", updated, RegistryValueKind.Binary);
            IsOn = !on;
            Log.Info($"Luz noturna {(IsOn ? "ligada" : "desligada")}");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao alternar a Luz noturna", ex);
        }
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
/// Compartilhamento por proximidade. Como nas configurações rápidas do Windows, o botão alterna
/// entre desligado e o último modo usado (Somente meus dispositivos ou Todos por perto). O
/// estado fica em HKCU\...\CDP, que é onde as Configurações do Windows o guardam.
/// </summary>
public sealed class NearbySharingService : ObservableObject
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CDP";
    private const string NearShare = "NearShareChannelUserAuthzPolicy";
    private const string Session = "CdpSessionUserAuthzPolicy";

    private int _lastOnMode = 1;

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
        2 => "Todos por perto",
        _ => "Desligado",
    };

    public void Refresh()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            IsAvailable = key is not null;
            Mode = key?.GetValue(NearShare) is int mode ? Math.Clamp(mode, 0, 2) : 0;
            if (Mode != 0)
                _lastOnMode = Mode;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o Compartilhamento por proximidade", ex);
            IsAvailable = false;
        }
    }

    public void Toggle()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key, writable: true);
            int mode = IsOn ? 0 : _lastOnMode;
            key.SetValue(NearShare, mode, RegistryValueKind.DWord);
            // Ligado, os aparelhos também precisam poder se descobrir (Compartilhar entre dispositivos).
            if (mode != 0 && (key.GetValue(Session) is not int session || session < mode))
                key.SetValue(Session, mode, RegistryValueKind.DWord);
            Mode = mode;
            Log.Info($"Compartilhamento por proximidade: {Description}");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao alternar o Compartilhamento por proximidade", ex);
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
