using System.Windows;
using Microsoft.Web.WebView2.Core;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>
/// Login no claude.ai dentro do WebView2 da dock. Os cookies ficam no perfil dela
/// (%LOCALAPPDATA%\WindowsDock\WebView2) e são usados para ler o uso do plano.
/// </summary>
public partial class ClaudeLoginWindow : Window
{
    private static ClaudeLoginWindow? _open;
    private readonly Action _signedIn;
    private bool _done;

    private ClaudeLoginWindow(Action signedIn)
    {
        _signedIn = signedIn;
        InitializeComponent();
        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => _open = null;
    }

    /// <summary>Abre a janela (ou traz para a frente, se já estiver aberta).</summary>
    public static void ShowLogin(Action signedIn)
    {
        if (_open is not null)
        {
            _open.Activate();
            return;
        }
        _open = new ClaudeLoginWindow(signedIn);
        _open.Show();
        _open.Activate();
    }

    private async Task InitializeAsync()
    {
        try
        {
            await Browser.EnsureCoreWebView2Async(await ClaudeUsageService.Environment);
            Browser.CoreWebView2.NavigationCompleted += async (_, e) =>
            {
                Message.Visibility = Visibility.Collapsed;
                if (Browser.Source is { } url)
                    Log.Info($"Login do Claude: {url.Host}{url.AbsolutePath} (sucesso={e.IsSuccess}, status={e.HttpStatusCode})");
                await CheckSignedInAsync();
            };
            // Pop-ups (como o "Continuar com o Google") abrem na janela padrão do WebView2, que mantém
            // o vínculo com esta página: é por ele que o Google devolve o login. Mesmo perfil, mesmos cookies.
            Browser.CoreWebView2.Navigate("https://claude.ai/login");
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao abrir o WebView2", ex);
            Message.Text = "Não foi possível abrir o navegador embutido (WebView2). Verifique se o WebView2 Runtime está instalado.";
        }
    }

    /// <summary>Login concluído quando existe o cookie de sessão e a página saiu do /login.</summary>
    private async Task CheckSignedInAsync()
    {
        if (_done)
            return;
        var source = Browser.Source;
        if (source is null || !source.Host.EndsWith("claude.ai", StringComparison.OrdinalIgnoreCase) ||
            source.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase) ||
            source.AbsolutePath.StartsWith("/magic-link", StringComparison.OrdinalIgnoreCase))
            return;

        List<CoreWebView2Cookie> cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync("https://claude.ai");
        if (!cookies.Any(c => c.Name == "sessionKey"))
            return;

        _done = true;
        Log.Info("Login no claude.ai concluído");
        _signedIn();
        Close();
    }
}
