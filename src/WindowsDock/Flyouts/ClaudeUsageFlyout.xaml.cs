using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using WindowsDock.Dock;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>Uso do plano do Claude (sessão e semana) e atalho para abrir o Claude.</summary>
public partial class ClaudeUsageFlyout : Flyout
{
    private readonly ClaudeUsageService _usage;
    private readonly DockModel _model;

    public ClaudeUsageFlyout(ClaudeUsageService usage, DockModel model)
    {
        _usage = usage;
        _model = model;
        InitializeComponent();
        DataContext = usage;

        usage.PropertyChanged += Usage_PropertyChanged;
        Closed += (_, _) => usage.PropertyChanged -= Usage_PropertyChanged;
        UpdatePage();
        usage.RefreshIfStale();
    }

    private void Usage_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ClaudeUsageService.State) or nameof(ClaudeUsageService.IsLoading))
            UpdatePage();
    }

    private void UpdatePage()
    {
        var state = _usage.State;
        SignInPage.Visibility = state == ClaudeUsageState.NotSignedIn ? Visibility.Visible : Visibility.Collapsed;
        UnavailablePage.Visibility = state == ClaudeUsageState.Unavailable ? Visibility.Visible : Visibility.Collapsed;
        UsagePage.Visibility = state == ClaudeUsageState.Ok ? Visibility.Visible : Visibility.Collapsed;
        LoadingText.Visibility = state == ClaudeUsageState.Unknown || (_usage.IsLoading && state != ClaudeUsageState.Ok)
            ? Visibility.Visible : Visibility.Collapsed;
        SignOutItem.Visibility = state == ClaudeUsageState.NotSignedIn ? Visibility.Collapsed : Visibility.Visible;
        SignInItem.Visibility = state == ClaudeUsageState.NotSignedIn ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSafely();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private void SignIn_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        var usage = _usage;
        ClaudeLoginWindow.ShowLogin(() => _ = usage.RefreshAsync());
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e) => await _usage.SignOutAsync();

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = _usage.RefreshAsync();

    private void OpenClaude_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        _usage.OpenClaude(_model);
    }

    private void OpenUsagePage_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        try
        {
            Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao abrir a página de uso", ex);
        }
    }

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreButton.ContextMenu.PlacementTarget = MoreButton;
        MoreButton.ContextMenu.IsOpen = true;
    }
}
