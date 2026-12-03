using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>
/// Liga/desliga pelo mesmo controle que o botão das configurações rápidas do Windows usa
/// (um item "...QuickAction" das Configurações; veja <see cref="WindowsSettingItem"/>).
/// Usado na Luz noturna e no Compartilhamento por proximidade: gravar o estado deles no
/// registro não funciona, porque o Windows o guarda num serviço e não relê o registro.
/// </summary>
public sealed class SettingToggleService : ObservableObject
{
    public const string NightLightId = "SystemSettings_Display_BlueLight_ManualToggleQuickAction";
    public const string NearbySharingId = "SystemSettings_SharedExperiences_NearShareQuickAction";

    private readonly string _name;
    private readonly Dispatcher _dispatcher;
    private readonly WindowsSettingItem? _setting;

    public SettingToggleService(string settingId, string name, Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _name = name;
        _setting = WindowsSettingItem.TryCreate(settingId);
        if (_setting is not null && _setting.Type != 3)
        {
            Log.Info($"{name}: tipo inesperado ({_setting.Type}); botão desativado");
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
            Log.Error($"Falha ao ler: {_name}", ex);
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
                Log.Info($"{_name}: {(turnOn ? "ligado" : "desligado")}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao alternar: {_name}", ex);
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
/// Modo do Compartilhamento por proximidade (só para a dica do botão): Somente meus
/// dispositivos ou Todos nas proximidades, como as Configurações guardam em
/// HKCU\...\CDP\SettingsPage. Ligar e desligar é pelo <see cref="SettingToggleService"/>.
/// </summary>
public static class NearbySharingMode
{
    private const string SettingsPageKey = @"Software\Microsoft\Windows\CurrentVersion\CDP\SettingsPage";
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\CDP";
    private const string NearShare = "NearShareChannelUserAuthzPolicy";

    public static string Describe(bool isOn)
    {
        if (!isOn)
            return "Desativado";
        try
        {
            using var page = Registry.CurrentUser.OpenSubKey(SettingsPageKey);
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return (page?.GetValue(NearShare) ?? key?.GetValue(NearShare)) switch
            {
                1 => "Somente meus dispositivos",
                2 => "Todos nas proximidades",
                _ => "Ativado",
            };
        }
        catch (Exception)
        {
            return "Ativado";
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
