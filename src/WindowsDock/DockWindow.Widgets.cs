using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using WindowsDock.Dock;
using WindowsDock.Flyouts;

namespace WindowsDock;

/// <summary>Widgets da barra: mídia, clima, desempenho, configurações rápidas, agenda e uso do Claude.</summary>
public partial class DockWindow
{
    // ── Configurações rápidas ───────────────────────────────────────────────

    /// <summary>Abre o pop-up do botão, a menos que este mesmo clique tenha acabado de fechá-lo.</summary>
    private void ToggleFlyout(FrameworkElement anchor, Func<Flyout> create)
    {
        if (ReferenceEquals(_flyoutClosedByClickOn, anchor))
        {
            _flyoutClosedByClickOn = null; // o clique só fechou o pop-up
            return;
        }
        create().ShowAbove(anchor, Bar);
    }

    private void QuickSettingsButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(QuickSettingsButton, () => new QuickSettingsFlyout(QuickSettings));

    private void UpdateButton_Click(object sender, RoutedEventArgs e) =>
        WindowsDock.QuickSettings.QuickSettingsModel.OpenSettings("ms-settings:windowsupdate");

    private void WeatherButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(WeatherButton, () => new WeatherFlyout(Weather));

    private void PerformanceButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(PerformanceButton, () => new PerformanceFlyout(Performance));

    private void ClaudeButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(ClaudeButton, () => new ClaudeUsageFlyout(ClaudeUsage, Model));

    private void ClockButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(ClockButton, () => new CalendarFlyout(Calendar));

    // ── Configurações da dock ──────────────────────────────────────────────

    /// <summary>Mostra/oculta os widgets conforme o painel de configurações.</summary>
    public void ApplyWidgetSettings()
    {
        var widgets = Settings.DockSettings.Current.Widgets;
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        MediaHost.Visibility = Show(widgets.Media);
        WeatherButton.Visibility = Show(widgets.Weather);
        PerformanceButton.Visibility = Show(widgets.Performance);
        ClaudeButton.Visibility = Show(widgets.ClaudeUsage);
        NextEventHost.Visibility = Show(widgets.NextEvent);
        ClaudeUsage.IsActive = widgets.ClaudeUsage;
    }

    private void SettingsMenuItem_Click(object sender, RoutedEventArgs e) => SettingsWindow.ShowFor(this);

    /// <summary>Abre o pop-up do clima direto na escolha do local.</summary>
    public void OpenWeatherLocation() => new WeatherFlyout(Weather, showLocation: true).ShowAbove(WeatherButton, Bar);

    public void OpenCalendar() => new CalendarFlyout(Calendar).ShowAbove(ClockButton, Bar);

    /// <summary>Pede para sair (restaurando a taskbar).</summary>
    public void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Rolar o mouse sobre os ícones muda o volume, como na taskbar do Windows.</summary>
    private void QuickSettingsButton_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        // 2% por "dente" da rodinha (120); touchpads mandam frações.
        double step = Math.Clamp(e.Delta / 120.0 * 2, -10, 10);
        QuickSettings.Audio.Volume += step > 0 ? Math.Max(1, step) : Math.Min(-1, step);
        e.Handled = true;
    }

    // ── Mídia ───────────────────────────────────────────────────────────────

    private void MediaPrevious_Click(object sender, RoutedEventArgs e) => Media.Previous();

    private void MediaPlayPause_Click(object sender, RoutedEventArgs e) => Media.PlayPause();

    private void MediaNext_Click(object sender, RoutedEventArgs e) => Media.Next();

    /// <summary>Traz o app que está tocando para a frente (ou o abre).</summary>
    private void MediaOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Media.SourceAppId is not { Length: > 0 } id)
            return;

        if (FindMediaApp(id) is { } app)
        {
            app.Show();
            return;
        }

        try
        {
            // Apps da Store/PWAs: o ID é um AppUserModelID.
            Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + id) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao abrir o player {id}", ex);
        }
    }

    /// <summary>
    /// O ID da sessão de mídia é o AppUserModelID do app (ex.: "Chrome", "SpotifyAB.SpotifyMusic_…!Spotify")
    /// ou, em apps sem ID, o nome do executável (ex.: "Spotify.exe").
    /// </summary>
    private AppItem? FindMediaApp(string id)
    {
        var apps = Model.AllApps().ToList();

        bool Matches(AppItem app) =>
            string.Equals(app.Aumid, id, StringComparison.OrdinalIgnoreCase) ||
            (app.ExePath is { } exe &&
             (string.Equals(Path.GetFileName(exe), id, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Path.GetFileNameWithoutExtension(exe), id, StringComparison.OrdinalIgnoreCase)));

        return apps.FirstOrDefault(a => a.IsRunning && Matches(a)) ?? apps.FirstOrDefault(Matches);
    }
}
