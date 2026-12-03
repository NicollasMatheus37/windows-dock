using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindowsDock.QuickSettings;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>Pop-up de configurações rápidas: botões, brilho, volume e páginas com listas.</summary>
public partial class QuickSettingsFlyout : Flyout
{
    private readonly QuickSettingsModel _model;

    public QuickSettingsFlyout(QuickSettingsModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        model.Refresh();
        Closed += (_, _) => model.IsEditing = false;
    }

    // ── Páginas ─────────────────────────────────────────────────────────────

    private void ShowPage(QuickPage page)
    {
        MainPage.Visibility = page == QuickPage.Main ? Visibility.Visible : Visibility.Collapsed;
        WifiPage.Visibility = page == QuickPage.Wifi ? Visibility.Visible : Visibility.Collapsed;
        BluetoothPage.Visibility = page == QuickPage.Bluetooth ? Visibility.Visible : Visibility.Collapsed;
        AccessibilityPage.Visibility = page == QuickPage.Accessibility ? Visibility.Visible : Visibility.Collapsed;
        AudioOutputPage.Visibility = page == QuickPage.AudioOutput ? Visibility.Visible : Visibility.Collapsed;

        switch (page)
        {
            case QuickPage.Wifi:
                if (_model.Radios.WifiOn)
                    _ = _model.Network.ScanAsync();
                break;
            case QuickPage.Bluetooth:
                _ = _model.Bluetooth.RefreshAsync();
                break;
            case QuickPage.Accessibility:
                _model.Accessibility.Refresh();
                break;
            case QuickPage.AudioOutput:
                _model.Audio.Refresh();
                break;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ShowPage(QuickPage.Main);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.FocusedElement is not PasswordBox)
        {
            if (MainPage.Visibility == Visibility.Visible)
                CloseSafely();
            else
                ShowPage(QuickPage.Main);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ── Botões ──────────────────────────────────────────────────────────────

    private static T? ContextOf<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<QuickTile>(sender) is not { } tile)
            return;
        if (tile.ToggleOpensPage)
        {
            ShowPage(tile.Page);
        }
        else if (tile.ClosesFlyout)
        {
            // O painel do Windows (Transmitir, Projetar) abre depois que o pop-up some.
            CloseSafely();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, tile.Toggle);
        }
        else
        {
            tile.Toggle();
        }
    }

    private void TileChevron_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<QuickTile>(sender) is { HasPage: true } tile)
            ShowPage(tile.Page);
    }

    private void TileEditBadge_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<QuickTile>(sender) is { } tile)
            tile.IsHidden = !tile.IsHidden;
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        _model.IsEditing = !_model.IsEditing;
        EditGlyph.Text = _model.IsEditing ? "\uE73E" : "\uE70F"; // Concluído / Editar
        EditButton.ToolTip = _model.IsEditing ? "Concluído" : "Editar configurações rápidas";
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:");

    private void Battery_Click(object sender, RoutedEventArgs e) => OpenAndClose("ms-settings:batterysaver");

    private void SettingsLink_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string uri)
            OpenAndClose(uri);
    }

    private void OpenAndClose(string uri)
    {
        CloseSafely();
        QuickSettingsModel.OpenSettings(uri);
    }

    // ── Volume ──────────────────────────────────────────────────────────────

    private void Mute_Click(object sender, RoutedEventArgs e) => _model.Audio.ToggleMute();

    private void AudioOutput_Click(object sender, RoutedEventArgs e) => ShowPage(QuickPage.AudioOutput);

    private void AudioOutputItem_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<AudioOutput>(sender) is { } output)
            _model.Audio.SetDefault(output);
    }

    // ── Wi-Fi ───────────────────────────────────────────────────────────────

    private async void WifiSwitch_Click(object sender, RoutedEventArgs e)
    {
        bool on = !_model.Radios.WifiOn;
        await _model.Radios.SetWifiAsync(on);
        if (on)
        {
            await Task.Delay(1500); // o adaptador leva um instante para começar a ver redes
            _ = _model.Network.ScanAsync();
        }
    }

    private void WifiRescan_Click(object sender, RoutedEventArgs e) => _ = _model.Network.ScanAsync();

    private void WifiNetwork_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<WifiNetwork>(sender) is not { } network)
            return;
        bool expand = !network.IsExpanded;
        foreach (var other in _model.Network.Networks)
            other.IsExpanded = false;
        network.IsExpanded = expand;
        if (!expand && network.State is WifiNetworkState.NeedsPassword or WifiNetworkState.Failed)
            network.State = WifiNetworkState.Idle;
    }

    private void WifiConnect_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<WifiNetwork>(sender) is { } network)
            _ = ConnectAsync(network, (DependencyObject)sender);
    }

    private void WifiPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ContextOf<WifiNetwork>(sender) is { } network)
        {
            _ = ConnectAsync(network, (DependencyObject)sender);
            e.Handled = true;
        }
    }

    private async Task ConnectAsync(WifiNetwork network, DependencyObject source)
    {
        var passwordBox = FindPasswordBox(source);
        string? password = passwordBox?.Visibility == Visibility.Visible ? passwordBox.Password : null;
        await _model.Network.ConnectAsync(network, password);

        if (network.State is WifiNetworkState.NeedsPassword or WifiNetworkState.Failed && passwordBox is not null)
        {
            await Dispatcher.InvokeAsync(() =>
            {
                passwordBox.Focus();
                passwordBox.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    /// <summary>O campo de senha do mesmo item da lista.</summary>
    private static PasswordBox? FindPasswordBox(DependencyObject source)
    {
        DependencyObject? row = source;
        while (row is not null && row is not ContentPresenter)
            row = VisualTreeHelper.GetParent(row);
        return row is null ? null : FindChild<PasswordBox>(row);
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            if (FindChild<T>(child) is { } nested)
                return nested;
        }
        return null;
    }

    private void WifiDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ContextOf<WifiNetwork>(sender) is { } network)
            network.IsExpanded = false;
        _model.Network.Disconnect();
    }

    // ── Bluetooth e acessibilidade ──────────────────────────────────────────

    private async void BluetoothSwitch_Click(object sender, RoutedEventArgs e)
    {
        await _model.Radios.SetBluetoothAsync(!_model.Radios.BluetoothOn);
        await _model.Bluetooth.RefreshAsync();
    }

    private void AccessibilityFeature_Click(object sender, RoutedEventArgs e) =>
        ContextOf<AccessibilityFeature>(sender)?.Toggle();
}
