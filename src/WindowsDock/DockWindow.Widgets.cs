using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using WindowsDock.Dock;
using WindowsDock.Flyouts;

namespace WindowsDock;

/// <summary>Widgets da barra: mídia, clima, desempenho, configurações rápidas e agenda.</summary>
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

    private void WeatherButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(WeatherButton, () => new WeatherFlyout(Weather));

    private void PerformanceButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(PerformanceButton, () => new PerformanceFlyout(Performance));

    private void ClockButton_Click(object sender, RoutedEventArgs e) =>
        ToggleFlyout(ClockButton, () => new CalendarFlyout(Calendar));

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
        var apps = Model.Items
            .SelectMany(item => item switch
            {
                AppItem app => new[] { app },
                FolderItem folder => folder.Apps.ToArray(),
                _ => Array.Empty<AppItem>(),
            })
            .ToList();

        bool Matches(AppItem app) =>
            string.Equals(app.Aumid, id, StringComparison.OrdinalIgnoreCase) ||
            (app.ExePath is { } exe &&
             (string.Equals(Path.GetFileName(exe), id, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(Path.GetFileNameWithoutExtension(exe), id, StringComparison.OrdinalIgnoreCase)));

        return apps.FirstOrDefault(a => a.IsRunning && Matches(a)) ?? apps.FirstOrDefault(Matches);
    }
}
