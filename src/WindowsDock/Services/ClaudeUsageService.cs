using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using ManagedShell.ShellFolders;
using Microsoft.Web.WebView2.Core;
using WindowsDock.Dock;

namespace WindowsDock.Services;

public enum ClaudeUsageState
{
    /// <summary>Ainda não buscou nada.</summary>
    Unknown,
    /// <summary>Sem login no claude.ai.</summary>
    NotSignedIn,
    Ok,
    /// <summary>O site não respondeu como esperado (fora do ar, mudou, sem internet).</summary>
    Unavailable,
}

/// <summary>Uma janela de limite: porcentagem usada e quando renova.</summary>
public sealed record UsageLimit(string Label, double Percent, string Resets);

/// <summary>
/// Uso do plano Pro/Max pela conta logada no claude.ai. Não há API oficial: os dados vêm do
/// mesmo endpoint da página claude.ai/settings/usage, lido por um WebView2 oculto que usa o
/// login feito na janela "Entrar no Claude". Se o site mudar, o widget mostra "indisponível".
/// </summary>
public sealed class ClaudeUsageService : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(20);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const string ClaudeAumid = "Claude_pzs8sxrjxfjjc!Claude";

    private static Task<CoreWebView2Environment>? _environment;

    private readonly Dispatcher _dispatcher;
    private readonly Func<IntPtr> _hostWindow;
    private readonly DispatcherTimer _timer;
    private bool _refreshing;
    private DateTime _lastRefresh;
    private string? _orgId;
    private ShellItem? _claudeApp;

    public ClaudeUsageService(Dispatcher dispatcher, Func<IntPtr> hostWindow)
    {
        _dispatcher = dispatcher;
        _hostWindow = hostWindow;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = RefreshInterval };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        LoadAppIcon();

        // A primeira busca espera a barra estar de pé (o WebView2 oculto precisa da janela dela).
        var first = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(3) };
        first.Tick += (_, _) =>
        {
            first.Stop();
            _ = RefreshAsync();
        };
        first.Start();
    }

    /// <summary>Perfil do WebView2 (cookies do claude.ai) em %LOCALAPPDATA%\WindowsDock\WebView2.</summary>
    internal static Task<CoreWebView2Environment> Environment =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataDir, "WebView2"));

    // ── Estado ──────────────────────────────────────────────────────────────

    private ClaudeUsageState _state;
    public ClaudeUsageState State { get => _state; private set => Set(ref _state, value); }

    private bool _isLoading;
    public bool IsLoading { get => _isLoading; private set => Set(ref _isLoading, value); }

    private string? _error;
    public string? Error { get => _error; private set => Set(ref _error, value); }

    private string? _plan;
    /// <summary>"Max", "Pro" ou nulo.</summary>
    public string? Plan { get => _plan; private set => Set(ref _plan, value); }

    private UsageLimit? _session;
    /// <summary>Sessão atual (janela de 5 horas).</summary>
    public UsageLimit? Session { get => _session; private set => Set(ref _session, value); }

    private UsageLimit? _week;
    /// <summary>Limite semanal de todos os modelos.</summary>
    public UsageLimit? Week { get => _week; private set => Set(ref _week, value); }

    private IReadOnlyList<UsageLimit> _modelLimits = [];
    /// <summary>Limites semanais por modelo (Opus, Sonnet), quando o plano tem.</summary>
    public IReadOnlyList<UsageLimit> ModelLimits { get => _modelLimits; private set => Set(ref _modelLimits, value); }

    private string _updatedAt = "";
    public string UpdatedAt
    {
        get => _updatedAt;
        private set
        {
            if (Set(ref _updatedAt, value))
                OnPropertyChanged(nameof(Footer));
        }
    }

    public string Footer => _updatedAt.Length == 0
        ? "Dados: claude.ai (não oficial)"
        : $"{_updatedAt} · Dados: claude.ai (não oficial)";

    /// <summary>Textos da barra: "12%" ou "—".</summary>
    public string BarSession => Session is { } s ? $"{s.Percent:0}%" : "—";
    public string BarWeek => Week is { } w ? $"{w.Percent:0}%" : "—";

    public string ToolTip => State switch
    {
        ClaudeUsageState.Ok =>
            $"Uso do Claude{(Plan is null ? "" : $" ({Plan})")}\nSessão: {BarSession} · {Session?.Resets}\nSemana: {BarWeek} · {Week?.Resets}",
        ClaudeUsageState.NotSignedIn => "Uso do Claude: entre na sua conta do claude.ai",
        ClaudeUsageState.Unavailable => "Uso do Claude indisponível",
        _ => "Uso do Claude",
    };

    private ImageSource? _appIcon;
    /// <summary>Ícone do app do Claude, se instalado.</summary>
    public ImageSource? AppIcon { get => _appIcon; private set => Set(ref _appIcon, value); }

    private void RaiseBar()
    {
        OnPropertyChanged(nameof(BarSession));
        OnPropertyChanged(nameof(BarWeek));
        OnPropertyChanged(nameof(ToolTip));
    }

    // ── Atualização ─────────────────────────────────────────────────────────

    private bool _isActive = true;
    /// <summary>Falso quando o widget está oculto: não busca nada (o WebView2 é pesado).</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
                return;
            _isActive = value;
            if (value)
                _ = RefreshAsync();
        }
    }

    public void RefreshIfStale()
    {
        if (DateTime.Now - _lastRefresh > TimeSpan.FromMinutes(1))
            _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_refreshing || !IsActive)
            return;
        _refreshing = true;
        IsLoading = true;
        try
        {
            await FetchAsync();
            _lastRefresh = DateTime.Now;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o uso do Claude", ex);
            SetUnavailable("Não foi possível ler o uso agora.");
        }
        finally
        {
            _refreshing = false;
            IsLoading = false;
            RaiseBar();
        }
    }

    private async Task FetchAsync()
    {
        IntPtr host = _hostWindow();
        if (host == IntPtr.Zero)
            return;

        var env = await Environment;
        var controller = await env.CreateCoreWebView2ControllerAsync(host);
        try
        {
            controller.IsVisible = false;
            var web = controller.CoreWebView2;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.IsScriptEnabled = true;

            var orgs = await GetJsonAsync(web, "https://claude.ai/api/organizations");
            if (orgs.Status is 401 or 403 && orgs.Json is not null)
            {
                SetNotSignedIn();
                return;
            }
            if (orgs.Json is not { ValueKind: JsonValueKind.Array } orgList)
            {
                SetUnavailable(orgs.Status == 0 ? "Sem conexão com o claude.ai." : "O claude.ai não respondeu como esperado.");
                return;
            }

            // A organização do plano pessoal (a que tem chat).
            JsonElement? org = null;
            foreach (var item in orgList.EnumerateArray())
            {
                var caps = Capabilities(item);
                if (caps.Contains("claude_max") || caps.Contains("claude_pro"))
                {
                    org = item;
                    break;
                }
                if (org is null && caps.Contains("chat"))
                    org = item;
            }
            if (org is not { } chosen || chosen.TryGetProperty("uuid", out var uuid) is false)
            {
                SetUnavailable("Nenhuma organização com chat nesta conta.");
                return;
            }
            _orgId = uuid.GetString();
            var capabilities = Capabilities(chosen);
            Plan = capabilities.Contains("claude_max") ? "Max" : capabilities.Contains("claude_pro") ? "Pro" : null;

            var usage = await GetJsonAsync(web, $"https://claude.ai/api/organizations/{_orgId}/usage");
            if (usage.Status is 401 or 403 && usage.Json is not null)
            {
                SetNotSignedIn();
                return;
            }
            if (usage.Json is not { ValueKind: JsonValueKind.Object } root)
            {
                SetUnavailable("O claude.ai não respondeu como esperado.");
                return;
            }

            Apply(root);
        }
        finally
        {
            controller.Close();
        }
    }

    private void Apply(JsonElement root)
    {
        DateTime now = DateTime.Now;
        Session = Limit(root, "five_hour", "Sessão atual", now, sessionStyle: true);
        Week = Limit(root, "seven_day", "Semana · todos os modelos", now, sessionStyle: false);

        var models = new List<UsageLimit>();
        foreach (var property in root.EnumerateObject())
        {
            // seven_day_opus, seven_day_sonnet…
            if (!property.Name.StartsWith("seven_day_", StringComparison.Ordinal) || property.Name.Contains("oauth"))
                continue;
            string model = property.Name["seven_day_".Length..];
            string label = $"Semana · {char.ToUpper(model[0], PtBr)}{model[1..]}";
            if (Limit(root, property.Name, label, now, sessionStyle: false) is { } limit)
                models.Add(limit);
        }
        ModelLimits = models;

        if (Session is null && Week is null)
        {
            Log.Info($"Uso do Claude em formato desconhecido: campos {string.Join(", ", root.EnumerateObject().Select(p => p.Name))}");
            SetUnavailable("O claude.ai mudou o formato dos dados de uso.");
            return;
        }

        State = ClaudeUsageState.Ok;
        Error = null;
        UpdatedAt = $"Atualizado às {now:HH:mm}";
    }

    private static UsageLimit? Limit(JsonElement root, string name, string label, DateTime now, bool sessionStyle)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("utilization", out var utilization) || utilization.ValueKind != JsonValueKind.Number)
            return null;

        double percent = Math.Clamp(utilization.GetDouble(), 0, 100);
        DateTime? resets = element.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String &&
                           DateTimeOffset.TryParse(r.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at.LocalDateTime
            : null;
        return new UsageLimit(label, percent, ResetText(resets, now, sessionStyle));
    }

    /// <summary>"Renova em 2 h 15 min (às 18:30)" ou "Renova qui, 10/12 às 09:00".</summary>
    internal static string ResetText(DateTime? resets, DateTime now, bool sessionStyle)
    {
        if (resets is not { } at)
            return sessionStyle ? "Começa na próxima mensagem" : "Ainda sem uso nesta semana";
        if (at <= now)
            return "Renovando…";

        TimeSpan left = at - now;
        if (sessionStyle || left < TimeSpan.FromHours(24))
        {
            int minutes = (int)Math.Ceiling(left.TotalMinutes);
            string span = minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min" : $"{minutes} min";
            return $"Renova em {span} (às {at:HH:mm})";
        }
        return $"Renova {at.ToString("ddd, dd/MM 'às' HH:mm", PtBr)}";
    }

    private void SetNotSignedIn()
    {
        State = ClaudeUsageState.NotSignedIn;
        Error = null;
        Session = Week = null;
        ModelLimits = [];
        Plan = null;
    }

    private void SetUnavailable(string message)
    {
        State = ClaudeUsageState.Unavailable;
        Error = message;
    }

    private static HashSet<string> Capabilities(JsonElement org) =>
        org.TryGetProperty("capabilities", out var caps) && caps.ValueKind == JsonValueKind.Array
            ? caps.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToHashSet()
            : [];

    // ── WebView2 ────────────────────────────────────────────────────────────

    private readonly record struct PageResult(int Status, JsonElement? Json);

    /// <summary>
    /// Abre a URL no WebView2 oculto e lê o corpo como JSON. Se cair na verificação do
    /// Cloudflare, espera ela se resolver sozinha (até o tempo limite).
    /// </summary>
    private static async Task<PageResult> GetJsonAsync(CoreWebView2 web, string url)
    {
        var deadline = DateTime.UtcNow + PageTimeout;
        var completed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) =>
            completed.TrySetResult(e.IsSuccess || e.HttpStatusCode != 0 ? e.HttpStatusCode : 0);

        web.NavigationCompleted += OnCompleted;
        try
        {
            web.Navigate(url);
            while (true)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || await Task.WhenAny(completed.Task, Task.Delay(remaining)) != completed.Task)
                    return new PageResult(-1, null);

                int status = completed.Task.Result;
                string body = JsonSerializer.Deserialize<string>(
                    await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''")) ?? "";
                if (TryParse(body) is { } json)
                    return new PageResult(status, json);

                // Página de verificação: espera a próxima navegação (o desafio recarrega a página).
                completed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (status == 0)
                    return new PageResult(0, null);
            }
        }
        finally
        {
            web.NavigationCompleted -= OnCompleted;
        }
    }

    private static JsonElement? TryParse(string body)
    {
        body = body.Trim();
        if (body.Length == 0 || (body[0] != '{' && body[0] != '['))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Apaga os cookies do claude.ai (sair da conta na dock).</summary>
    public async Task SignOutAsync()
    {
        IntPtr host = _hostWindow();
        if (host == IntPtr.Zero)
            return;
        var env = await Environment;
        var controller = await env.CreateCoreWebView2ControllerAsync(host);
        try
        {
            controller.IsVisible = false;
            controller.CoreWebView2.CookieManager.DeleteAllCookies();
        }
        finally
        {
            controller.Close();
        }
        _orgId = null;
        SetNotSignedIn();
        RaiseBar();
        Log.Info("Saiu da conta do claude.ai");
    }

    // ── App do Claude ───────────────────────────────────────────────────────

    private void LoadAppIcon()
    {
        try
        {
            _claudeApp = new ShellItem(@"shell:AppsFolder\" + ClaudeAumid);
            ((INotifyPropertyChanged)_claudeApp).PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ShellItem.SmallIcon))
                    AppIcon = _claudeApp.SmallIcon;
            };
            AppIcon = _claudeApp.SmallIcon;
        }
        catch (Exception ex)
        {
            Log.Info($"App do Claude não encontrado: {ex.Message}");
            _claudeApp = null;
        }
    }

    /// <summary>Traz o app do Claude para a frente, abre-o, ou abre o claude.ai no navegador.</summary>
    public void OpenClaude(DockModel model)
    {
        var app = model.AllApps().FirstOrDefault(a =>
            a.Aumid?.StartsWith("Claude_", StringComparison.OrdinalIgnoreCase) == true);
        if (app is not null)
        {
            app.Show();
            return;
        }
        try
        {
            string target = _claudeApp is { Loaded: true } ? @"shell:AppsFolder\" + ClaudeAumid : "https://claude.ai";
            Process.Start(new ProcessStartInfo(target == "https://claude.ai" ? target : "explorer.exe")
            {
                Arguments = target == "https://claude.ai" ? "" : target,
                UseShellExecute = true,
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao abrir o Claude", ex);
        }
    }
}
