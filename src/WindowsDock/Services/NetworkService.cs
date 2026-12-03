using System.Collections.ObjectModel;
using System.Windows.Threading;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;
using WindowsDock.Dock;

namespace WindowsDock.Services;

public enum WifiNetworkState { Idle, Connecting, NeedsPassword, Failed }

public sealed class WifiNetwork : ObservableObject
{
    public WifiNetwork(WiFiAvailableNetwork network)
    {
        Network = network;
        Ssid = network.Ssid;
        SignalBars = network.SignalBars;
        IsSecure = network.SecuritySettings.NetworkAuthenticationType is not
            (NetworkAuthenticationType.Open80211 or NetworkAuthenticationType.None);
    }

    public WiFiAvailableNetwork Network { get; }
    public string Ssid { get; }
    public byte SignalBars { get; }
    public bool IsSecure { get; }
    public string Glyph => NetworkService.WifiGlyph(SignalBars);

    private bool _isConnected;
    public bool IsConnected { get => _isConnected; set { if (Set(ref _isConnected, value)) OnPropertyChanged(nameof(Status)); } }

    private bool _isExpanded;
    /// <summary>Mostra os botões Conectar/Desconectar e a senha.</summary>
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }

    private WifiNetworkState _state;
    public WifiNetworkState State { get => _state; set { if (Set(ref _state, value)) OnPropertyChanged(nameof(Status)); } }

    private string? _error;
    public string? Error { get => _error; set { if (Set(ref _error, value)) OnPropertyChanged(nameof(Status)); } }

    public string Status => State switch
    {
        WifiNetworkState.Connecting => "Conectando…",
        WifiNetworkState.NeedsPassword => "Digite a senha da rede",
        WifiNetworkState.Failed => Error ?? "Não foi possível conectar",
        _ => IsConnected ? "Conectado" : IsSecure ? "Protegida" : "Aberta",
    };
}

/// <summary>Conexão atual (para o ícone da barra) e redes Wi-Fi disponíveis.</summary>
public sealed class NetworkService : ObservableObject
{
    public enum ConnectionKind { None, Wifi, Ethernet, Cellular }

    private readonly Dispatcher _dispatcher;
    private WiFiAdapter? _adapter;
    private bool _scanning;

    public NetworkService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        NetworkInformation.NetworkStatusChanged += _ => _dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);
        Refresh();
    }

    public ObservableCollection<WifiNetwork> Networks { get; } = new();

    private ConnectionKind _kind;
    public ConnectionKind Kind { get => _kind; private set => Set(ref _kind, value); }

    private bool _hasInternet;
    public bool HasInternet { get => _hasInternet; private set => Set(ref _hasInternet, value); }

    private string? _ssid;
    /// <summary>Rede Wi-Fi conectada (nulo se não for Wi-Fi).</summary>
    public string? Ssid { get => _ssid; private set => Set(ref _ssid, value); }

    private byte _signalBars;
    public byte SignalBars { get => _signalBars; private set => Set(ref _signalBars, value); }

    private string _glyph = "\uF384";
    public string Glyph { get => _glyph; private set => Set(ref _glyph, value); }

    private string _description = "";
    public string Description { get => _description; private set => Set(ref _description, value); }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }

    private string? _scanMessage;
    /// <summary>Aviso exibido no lugar da lista (sem adaptador, sem permissão...).</summary>
    public string? ScanMessage { get => _scanMessage; private set => Set(ref _scanMessage, value); }

    public static string WifiGlyph(byte bars) => bars switch
    {
        <= 1 => "\uE872",
        2 => "\uE873",
        3 => "\uE874",
        _ => "\uE701",
    };

    /// <summary>Relê a conexão com a internet.</summary>
    public void Refresh()
    {
        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            var level = profile?.GetNetworkConnectivityLevel() ?? NetworkConnectivityLevel.None;
            HasInternet = level == NetworkConnectivityLevel.InternetAccess;

            if (profile is null || level == NetworkConnectivityLevel.None)
            {
                Kind = ConnectionKind.None;
                Ssid = null;
            }
            else if (profile.IsWlanConnectionProfile)
            {
                Kind = ConnectionKind.Wifi;
                Ssid = profile.WlanConnectionProfileDetails.GetConnectedSsid();
                SignalBars = profile.GetSignalBars() ?? 4;
            }
            else if (profile.IsWwanConnectionProfile)
            {
                Kind = ConnectionKind.Cellular;
                Ssid = null;
                SignalBars = profile.GetSignalBars() ?? 4;
            }
            else
            {
                Kind = ConnectionKind.Ethernet;
                Ssid = null;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a conexão de rede", ex);
            Kind = ConnectionKind.None;
        }

        Glyph = Kind switch
        {
            ConnectionKind.Wifi when HasInternet => WifiGlyph(SignalBars),
            ConnectionKind.Ethernet when HasInternet => "\uE839",
            ConnectionKind.Cellular when HasInternet => "\uEC3B",
            _ => "\uF384",
        };
        Description = Kind switch
        {
            ConnectionKind.Wifi => HasInternet ? Ssid ?? "Wi-Fi" : $"{Ssid} (sem internet)",
            ConnectionKind.Ethernet => HasInternet ? "Ethernet" : "Ethernet (sem internet)",
            ConnectionKind.Cellular => HasInternet ? "Celular" : "Celular (sem internet)",
            _ => "Sem internet",
        };

        foreach (var network in Networks)
            network.IsConnected = network.Ssid == Ssid;
    }

    /// <summary>Procura as redes Wi-Fi próximas.</summary>
    public async Task ScanAsync()
    {
        if (_scanning)
            return;
        _scanning = true;
        IsScanning = true;
        try
        {
            if (_adapter is null)
            {
                var access = await WiFiAdapter.RequestAccessAsync();
                if (access != WiFiAccessStatus.Allowed)
                {
                    ScanMessage = "O Windows não permitiu que a dock acesse o Wi-Fi.";
                    return;
                }
                var adapters = await WiFiAdapter.FindAllAdaptersAsync();
                _adapter = adapters.FirstOrDefault();
                if (_adapter is null)
                {
                    ScanMessage = "Nenhum adaptador Wi-Fi encontrado.";
                    return;
                }
            }

            await _adapter.ScanAsync();
            var found = _adapter.NetworkReport.AvailableNetworks
                .Where(n => !string.IsNullOrEmpty(n.Ssid))
                .GroupBy(n => n.Ssid)
                .Select(g => g.OrderByDescending(n => n.NetworkRssiInDecibelMilliwatts).First())
                .Select(n => new WifiNetwork(n) { IsConnected = n.Ssid == Ssid })
                .OrderByDescending(n => n.IsConnected)
                .ThenByDescending(n => n.Network.NetworkRssiInDecibelMilliwatts)
                .ToList();

            // Mantém o que o usuário estava fazendo (senha digitada, item aberto).
            var expanded = Networks.FirstOrDefault(n => n.IsExpanded)?.Ssid;
            Networks.Clear();
            foreach (var network in found)
            {
                network.IsExpanded = network.Ssid == expanded;
                Networks.Add(network);
            }

            ScanMessage = Networks.Count > 0 ? null
                : "Nenhuma rede encontrada. No Windows 11, a lista só aparece se o acesso à localização " +
                  "estiver permitido para apps da área de trabalho (Configurações › Privacidade › Localização).";
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao procurar redes Wi-Fi", ex);
            ScanMessage = "Não foi possível procurar redes Wi-Fi.";
        }
        finally
        {
            _scanning = false;
            IsScanning = false;
        }
    }

    /// <summary>Conecta; sem senha, usa o perfil salvo (se houver).</summary>
    public async Task ConnectAsync(WifiNetwork network, string? password)
    {
        if (_adapter is null)
            return;

        network.State = WifiNetworkState.Connecting;
        try
        {
            WiFiConnectionResult result = string.IsNullOrEmpty(password)
                ? await _adapter.ConnectAsync(network.Network, WiFiReconnectionKind.Automatic)
                : await _adapter.ConnectAsync(network.Network, WiFiReconnectionKind.Automatic,
                    new PasswordCredential { Password = password });

            switch (result.ConnectionStatus)
            {
                case WiFiConnectionStatus.Success:
                    network.State = WifiNetworkState.Idle;
                    network.IsExpanded = false;
                    break;
                case WiFiConnectionStatus.InvalidCredential when string.IsNullOrEmpty(password) && network.IsSecure:
                case WiFiConnectionStatus.UnspecifiedFailure when string.IsNullOrEmpty(password) && network.IsSecure:
                    // Sem perfil salvo: pede a senha.
                    network.State = WifiNetworkState.NeedsPassword;
                    break;
                case WiFiConnectionStatus.InvalidCredential:
                    network.Error = "Senha incorreta";
                    network.State = WifiNetworkState.Failed;
                    break;
                default:
                    network.Error = $"Não foi possível conectar ({result.ConnectionStatus})";
                    network.State = WifiNetworkState.Failed;
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao conectar em {network.Ssid}", ex);
            network.Error = "Não foi possível conectar";
            network.State = WifiNetworkState.Failed;
        }
        Refresh();
    }

    public void Disconnect()
    {
        try
        {
            _adapter?.Disconnect();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao desconectar do Wi-Fi", ex);
        }
        Refresh();
    }
}
