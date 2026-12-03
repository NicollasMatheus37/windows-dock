using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using WindowsDock.Dock;
using WindowsDock.Services;
using WindowsDock.Settings;

namespace WindowsDock.QuickSettings;

/// <summary>Página do pop-up de configurações rápidas.</summary>
public enum QuickPage { Main, Wifi, Bluetooth, Accessibility, AudioOutput }

/// <summary>Botão das configurações rápidas (Wi-Fi, Bluetooth...).</summary>
public sealed class QuickTile : ObservableObject
{
    private readonly Action _toggle;

    public QuickTile(string id, string glyph, Action toggle, QuickPage page = QuickPage.Main, bool toggleOpensPage = false)
    {
        Id = id;
        Glyph = glyph;
        _toggle = toggle;
        Page = page;
        ToggleOpensPage = toggleOpensPage;
    }

    public string Id { get; }
    public string Glyph { get; }

    /// <summary>Página aberta pela seta (Main = sem seta).</summary>
    public QuickPage Page { get; }
    public bool HasPage => Page != QuickPage.Main;

    /// <summary>O botão inteiro abre a página (Acessibilidade).</summary>
    public bool ToggleOpensPage { get; }

    private string _label = "";
    public string Label { get => _label; set => Set(ref _label, value); }

    private string? _toolTip;
    public string? ToolTip { get => _toolTip; set => Set(ref _toolTip, value); }

    private bool _isOn;
    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }

    private bool _isAvailable = true;
    public bool IsAvailable { get => _isAvailable; set { if (Set(ref _isAvailable, value)) OnPropertyChanged(nameof(IsShown)); } }

    private bool _isHidden;
    public bool IsHidden { get => _isHidden; set { if (Set(ref _isHidden, value)) OnPropertyChanged(nameof(IsShown)); } }

    private bool _isEditing;
    public bool IsEditing { get => _isEditing; set { if (Set(ref _isEditing, value)) OnPropertyChanged(nameof(IsShown)); } }

    /// <summary>Aparece na grade: disponível e não oculto (no modo Editar, os ocultos também).</summary>
    public bool IsShown => IsAvailable && (!IsHidden || IsEditing);

    public void Toggle() => _toggle();
}

/// <summary>
/// Estado das configurações rápidas: serviços do sistema, botões e ícones da barra.
/// Vive enquanto a dock roda; o pop-up só o exibe.
/// </summary>
public sealed class QuickSettingsModel : ObservableObject, IDisposable
{
    public QuickSettingsModel(Dispatcher dispatcher)
    {
        Audio = new AudioService(dispatcher);
        Brightness = new BrightnessService(dispatcher);
        Radios = new RadioService(dispatcher);
        Network = new NetworkService(dispatcher);
        Bluetooth = new BluetoothService();
        Power = new PowerService(dispatcher);
        Accessibility = new AccessibilityService();

        WifiTile = new QuickTile("wifi", "\uE701", () => _ = Radios.SetWifiAsync(!Radios.WifiOn), QuickPage.Wifi);
        BluetoothTile = new QuickTile("bluetooth", "\uE702", () => _ = Radios.SetBluetoothAsync(!Radios.BluetoothOn), QuickPage.Bluetooth)
            { Label = "Bluetooth" };
        AirplaneTile = new QuickTile("airplane", "\uE709", () => Radios.SetAirplane(!Radios.AirplaneOn))
            { Label = "Modo avião" };
        AccessibilityTile = new QuickTile("accessibility", "\uE776", () => { }, QuickPage.Accessibility, toggleOpensPage: true)
            { Label = "Acessibilidade" };
        EnergySaverTile = new QuickTile("energysaver", "\uE8BE", () => OpenSettings("ms-settings:batterysaver"))
        {
            Label = "Economia de energia",
            ToolTip = "Abre a Economia de energia nas Configurações (o Windows não permite ligá-la por outros apps)",
        };
        LiveCaptionsTile = new QuickTile("livecaptions", "\uED1E", () => Accessibility.LiveCaptions.Toggle())
            { Label = "Legendas ao vivo" };

        Tiles = new ObservableCollection<QuickTile>
        {
            WifiTile, BluetoothTile, AirplaneTile, AccessibilityTile, EnergySaverTile, LiveCaptionsTile,
        };
        foreach (var tile in Tiles)
            tile.IsHidden = DockSettings.Current.HiddenQuickSettings.Contains(tile.Id);

        Radios.PropertyChanged += (_, _) => UpdateTiles();
        Network.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NetworkService.Glyph) or nameof(NetworkService.Description) or nameof(NetworkService.Ssid))
            {
                UpdateTiles();
                OnPropertyChanged(nameof(BarToolTip));
            }
        };
        Power.PropertyChanged += (_, _) =>
        {
            UpdateTiles();
            OnPropertyChanged(nameof(BarToolTip));
        };
        Audio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AudioService.Volume) or nameof(AudioService.IsMuted) or nameof(AudioService.DeviceName))
                OnPropertyChanged(nameof(BarToolTip));
        };
        Accessibility.LiveCaptions.PropertyChanged += (_, _) => UpdateTiles();
        foreach (var feature in Accessibility.Features)
            feature.PropertyChanged += (_, _) => UpdateTiles();

        UpdateTiles();
    }

    public AudioService Audio { get; }
    public BrightnessService Brightness { get; }
    public RadioService Radios { get; }
    public NetworkService Network { get; }
    public BluetoothService Bluetooth { get; }
    public PowerService Power { get; }
    public AccessibilityService Accessibility { get; }

    public ObservableCollection<QuickTile> Tiles { get; }
    public QuickTile WifiTile { get; }
    public QuickTile BluetoothTile { get; }
    public QuickTile AirplaneTile { get; }
    public QuickTile AccessibilityTile { get; }
    public QuickTile EnergySaverTile { get; }
    public QuickTile LiveCaptionsTile { get; }

    /// <summary>Ícone de rede da barra; no Modo avião, o avião.</summary>
    public string NetworkGlyph => Radios.AirplaneOn && Network.Kind == NetworkService.ConnectionKind.None ? "\uE709" : Network.Glyph;

    public string BarToolTip
    {
        get
        {
            var lines = new List<string> { Network.Description };
            lines.Add(Audio.HasDevice ? $"{Audio.DeviceName}: {(Audio.IsMuted ? "mudo" : $"{Audio.Volume:0}%")}" : Audio.DeviceName);
            if (Power.HasBattery)
                lines.Add($"Bateria: {Power.Summary}");
            return string.Join(Environment.NewLine, lines);
        }
    }

    private bool _isEditing;
    /// <summary>Modo Editar: mostra todos os botões, com opção de ocultar/mostrar.</summary>
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (!Set(ref _isEditing, value))
                return;
            foreach (var tile in Tiles)
                tile.IsEditing = value;
            if (!value)
            {
                DockSettings.Current.HiddenQuickSettings = Tiles.Where(t => t.IsHidden).Select(t => t.Id).ToList();
                DockSettings.Current.Save();
            }
        }
    }

    /// <summary>Relê o que não tem evento de mudança (ao abrir o pop-up).</summary>
    public void Refresh()
    {
        Radios.UpdateStates();
        Network.Refresh();
        Power.Refresh();
        Brightness.Refresh();
        Accessibility.Refresh();
        UpdateTiles();
    }

    private void UpdateTiles()
    {
        WifiTile.IsAvailable = Radios.WifiAvailable;
        WifiTile.IsOn = Radios.WifiOn;
        WifiTile.Label = Radios.WifiOn && Network.Ssid is { Length: > 0 } ssid ? ssid : "Wi-Fi";
        BluetoothTile.IsAvailable = Radios.BluetoothAvailable;
        BluetoothTile.IsOn = Radios.BluetoothOn;
        AirplaneTile.IsAvailable = Radios.AirplaneAvailable;
        AirplaneTile.IsOn = Radios.AirplaneOn;
        AccessibilityTile.IsOn = Accessibility.Features.Any(f => f.IsOn);
        EnergySaverTile.IsOn = Power.EnergySaverOn;
        LiveCaptionsTile.IsOn = Accessibility.LiveCaptions.IsOn;
        OnPropertyChanged(nameof(NetworkGlyph));
    }

    public static void OpenSettings(string uri = "ms-settings:")
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao abrir {uri}", ex);
        }
    }

    public void Dispose()
    {
        Audio.Dispose();
        Brightness.Dispose();
    }
}
