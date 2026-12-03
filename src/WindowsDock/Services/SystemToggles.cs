using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>
/// Luz noturna, pelo mesmo controle que o botão das configurações rápidas do Windows usa
/// (SystemSettings_Display_BlueLight_ManualToggleQuickAction, em SettingsHandlers_Display.dll).
/// Gravar o estado no CloudStore do registro não funciona nas versões recentes: o Windows
/// guarda o estado num serviço e nem relê o registro.
/// </summary>
public sealed class NightLightService : ObservableObject
{
    private const string SettingId = "SystemSettings_Display_BlueLight_ManualToggleQuickAction";

    private readonly Dispatcher _dispatcher;
    private readonly WindowsSettingItem? _setting;

    public NightLightService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _setting = WindowsSettingItem.TryCreate(SettingId);
        if (_setting is not null && _setting.Type != 3)
        {
            Log.Info($"Luz noturna: tipo inesperado ({_setting.Type}); botão desativado");
            _setting = null;
        }
        IsAvailable = _setting is not null;
        // O item ainda está carregando; o valor certo aparece em seguida.
        RefreshLater(TimeSpan.FromSeconds(1));
    }

    private bool _isAvailable;
    public bool IsAvailable { get => _isAvailable; private set => Set(ref _isAvailable, value); }

    private bool _isOn;
    public bool IsOn { get => _isOn; private set => Set(ref _isOn, value); }

    public void Refresh()
    {
        if (_setting is null || _setting.IsUpdating)
            return;
        try
        {
            if (_setting.GetBool() is bool on)
                IsOn = on;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a Luz noturna", ex);
        }
    }

    public void Toggle()
    {
        if (_setting is null)
            return;
        try
        {
            bool turnOn = !(_setting.GetBool() ?? IsOn);
            if (_setting.SetBool(turnOn))
            {
                IsOn = turnOn;
                Log.Info($"Luz noturna {(turnOn ? "ligada" : "desligada")}");
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao alternar a Luz noturna", ex);
        }
        RefreshLater(TimeSpan.FromSeconds(1.5));
    }

    private void RefreshLater(TimeSpan delay)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Refresh();
        };
        timer.Start();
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
