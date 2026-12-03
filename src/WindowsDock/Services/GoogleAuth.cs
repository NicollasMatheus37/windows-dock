using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WindowsDock.Services;

/// <summary>A conexão com o Google expirou ou foi revogada: é preciso conectar de novo.</summary>
public sealed class GoogleAuthExpiredException(string message) : Exception(message);

/// <summary>
/// OAuth do Google para app de computador, com a credencial do próprio usuário no Google Cloud.
/// O login abre no navegador e volta por uma porta local (loopback + PKCE).
/// Credencial do app e token de atualização ficam no Gerenciador de Credenciais do Windows.
/// </summary>
internal sealed class GoogleAuth
{
    private const string ClientTarget = "WindowsDock:GoogleClient";
    private const string TokenTarget = "WindowsDock:GoogleToken";
    private const string CalendarScope = "https://www.googleapis.com/auth/calendar.readonly";
    private const string Scopes = "openid email " + CalendarScope;

    public const string MissingScopeMessage =
        "A permissão para ver a agenda não foi concedida. Conecte de novo e marque a caixa da agenda na tela do Google.";
    private const string AuthEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(5);

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private (string Id, string Secret)? _client;
    private string? _refreshToken;
    private string? _accessToken;
    private DateTime _accessExpires;

    public GoogleAuth(HttpClient http)
    {
        _http = http;
        _client = LoadClient();
        _refreshToken = CredentialStore.Read(TokenTarget);
        Account = _refreshToken is null ? null : ReadAccount();
    }

    public bool HasClient => _client is not null;
    public bool IsSignedIn => _refreshToken is not null;

    /// <summary>E-mail da conta conectada.</summary>
    public string? Account { get; private set; }

    // ── Credencial do app (client_secret_….json do Google Cloud) ────────────

    private static (string, string)? LoadClient()
    {
        string? json = CredentialStore.Read(ClientTarget);
        if (json is null)
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return (doc.RootElement.GetProperty("id").GetString()!, doc.RootElement.GetProperty("secret").GetString()!);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lê o JSON baixado do Google Cloud e guarda a credencial. Lança com mensagem amigável se for inválido.</summary>
    public void ImportClient(string path)
    {
        string id, secret;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (!doc.RootElement.TryGetProperty("installed", out var installed))
            {
                throw new InvalidDataException(doc.RootElement.TryGetProperty("web", out _)
                    ? "Essa credencial é do tipo \"Aplicativo da Web\". Crie uma do tipo \"App para computador\"."
                    : "Esse arquivo não é uma credencial OAuth do Google Cloud.");
            }
            id = installed.GetProperty("client_id").GetString() ?? "";
            secret = installed.GetProperty("client_secret").GetString() ?? "";
        }
        catch (JsonException)
        {
            throw new InvalidDataException("Esse arquivo não é uma credencial OAuth do Google Cloud.");
        }
        catch (KeyNotFoundException)
        {
            throw new InvalidDataException("A credencial está incompleta (faltam client_id ou client_secret).");
        }
        if (id.Length == 0 || secret.Length == 0)
            throw new InvalidDataException("A credencial está incompleta (faltam client_id ou client_secret).");

        string json = JsonSerializer.Serialize(new { id, secret });
        CredentialStore.Write(ClientTarget, id, json);

        // Credencial nova invalida o login anterior (o token pertence ao app antigo).
        if (_client?.Id != id)
            ForgetToken();
        _client = (id, secret);
        Log.Info("Credencial do Google importada");
    }

    // ── Login ───────────────────────────────────────────────────────────────

    /// <summary>Abre o consentimento no navegador e espera a volta na porta local.</summary>
    public async Task SignInAsync(CancellationToken cancel)
    {
        if (_client is not { } client)
            throw new InvalidOperationException("Sem credencial do Google.");

        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = $"http://127.0.0.1:{port}/";
            string url = AuthEndpoint +
                         $"?client_id={Uri.EscapeDataString(client.Id)}" +
                         $"&redirect_uri={Uri.EscapeDataString(redirect)}" +
                         "&response_type=code" +
                         $"&scope={Uri.EscapeDataString(Scopes)}" +
                         $"&code_challenge={challenge}&code_challenge_method=S256" +
                         $"&state={state}" +
                         "&access_type=offline&prompt=consent";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(LoginTimeout);
            string code = await WaitForCodeAsync(listener, state, timeout.Token);

            using var response = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = client.Id,
                ["client_secret"] = client.Secret,
                ["redirect_uri"] = redirect,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = verifier,
            }), cancel);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"O Google recusou o login: {ErrorText(doc.RootElement)}");

            var root = doc.RootElement;
            // O Google deixa desmarcar permissões na tela de consentimento.
            string granted = root.TryGetProperty("scope", out var scope) ? scope.GetString() ?? "" : "";
            if (!granted.Contains(CalendarScope, StringComparison.Ordinal))
            {
                await RevokeAsync(root.TryGetProperty("refresh_token", out var unused) ? unused.GetString() : null);
                throw new InvalidOperationException(MissingScopeMessage);
            }
            if (!root.TryGetProperty("refresh_token", out var refresh))
                throw new InvalidOperationException("O Google não devolveu o token de acesso contínuo. Tente conectar de novo.");

            _refreshToken = refresh.GetString();
            _accessToken = root.GetProperty("access_token").GetString();
            _accessExpires = DateTime.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32() - 60);
            Account = root.TryGetProperty("id_token", out var idToken) ? EmailFromIdToken(idToken.GetString()) : null;
            CredentialStore.Write(TokenTarget, Account ?? "google", _refreshToken!);
            Log.Info("Conectado ao Google Agenda");
        }
        finally
        {
            listener.Stop();
        }
    }

    /// <summary>Espera o navegador voltar com ?code=… (ignora outras requisições, como o favicon).</summary>
    private static async Task<string> WaitForCodeAsync(TcpListener listener, string state, CancellationToken cancel)
    {
        while (true)
        {
            using TcpClient tcp = await listener.AcceptTcpClientAsync(cancel);
            using NetworkStream stream = tcp.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);

            string? requestLine = await reader.ReadLineAsync(cancel);
            // GET /?state=…&code=…&scope=… HTTP/1.1
            string? target = requestLine?.Split(' ') is { Length: >= 2 } parts ? parts[1] : null;
            var query = ParseQuery(target);

            if (!query.ContainsKey("code") && !query.ContainsKey("error"))
            {
                await RespondAsync(stream, 404, "", cancel);
                continue;
            }

            if (query.TryGetValue("error", out string? error))
            {
                await RespondAsync(stream, 200, Page("Conexão cancelada", "Você pode fechar esta aba."), cancel);
                throw new InvalidOperationException(error == "access_denied"
                    ? "Acesso negado no Google."
                    : $"O Google devolveu um erro: {error}");
            }
            if (!query.TryGetValue("state", out string? returned) || returned != state)
            {
                await RespondAsync(stream, 400, Page("Resposta inválida", "Tente conectar de novo pela dock."), cancel);
                throw new InvalidOperationException("Resposta do Google não confere (state).");
            }

            await RespondAsync(stream, 200, Page("Google Agenda conectado", "Pode fechar esta aba e voltar para a dock."), cancel);
            return query["code"];
        }
    }

    private static Dictionary<string, string> ParseQuery(string? target)
    {
        var result = new Dictionary<string, string>();
        int q = target?.IndexOf('?') ?? -1;
        if (q < 0)
            return result;
        foreach (string pair in target![(q + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]);
            string value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result[key] = value;
        }
        return result;
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string html, CancellationToken cancel)
    {
        byte[] body = Encoding.UTF8.GetBytes(html);
        string reason = status switch { 200 => "OK", 400 => "Bad Request", _ => "Not Found" };
        string header = $"HTTP/1.1 {status} {reason}\r\nContent-Type: text/html; charset=utf-8\r\n" +
                        $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(header), cancel);
        await stream.WriteAsync(body, cancel);
    }

    private static string Page(string title, string message) =>
        "<!DOCTYPE html><html lang=\"pt-BR\"><head><meta charset=\"utf-8\"><title>Windows Dock</title>" +
        "<style>body{font-family:'Segoe UI',sans-serif;display:flex;align-items:center;justify-content:center;" +
        "height:100vh;margin:0;background:#202020;color:#fff}div{text-align:center}p{color:#bbb}</style></head>" +
        $"<body><div><h2>{WebUtility.HtmlEncode(title)}</h2><p>{WebUtility.HtmlEncode(message)}</p></div></body></html>";

    // ── Token de acesso ─────────────────────────────────────────────────────

    /// <summary>Token de acesso válido, renovado quando preciso.</summary>
    public async Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancel)
    {
        await _tokenGate.WaitAsync(cancel);
        try
        {
            if (!forceRefresh && _accessToken is not null && DateTime.UtcNow < _accessExpires)
                return _accessToken;
            if (_client is not { } client || _refreshToken is not { } refresh)
                throw new GoogleAuthExpiredException("Conecte sua conta do Google.");

            using var response = await _http.PostAsync(TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = client.Id,
                ["client_secret"] = client.Secret,
                ["refresh_token"] = refresh,
                ["grant_type"] = "refresh_token",
            }), cancel);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            var root = doc.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                string error = root.TryGetProperty("error", out var e) ? e.GetString() ?? "" : "";
                if (error is "invalid_grant" or "unauthorized_client" or "invalid_client")
                {
                    Log.Info($"Token do Google recusado ({error}); é preciso conectar de novo");
                    ForgetToken();
                    throw new GoogleAuthExpiredException("A conexão com o Google expirou. Conecte de novo.");
                }
                throw new HttpRequestException($"Falha ao renovar o acesso: {ErrorText(root)}");
            }

            _accessToken = root.GetProperty("access_token").GetString();
            _accessExpires = DateTime.UtcNow.AddSeconds(root.GetProperty("expires_in").GetInt32() - 60);
            return _accessToken!;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    /// <summary>Revoga o acesso no Google (melhor esforço) e apaga o token local.</summary>
    public async Task SignOutAsync()
    {
        string? token = _refreshToken;
        ForgetToken();
        await RevokeAsync(token);
        Log.Info("Desconectado do Google Agenda");
    }

    private async Task RevokeAsync(string? token)
    {
        if (token is null)
            return;
        try
        {
            using var response = await _http.PostAsync(RevokeEndpoint,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }));
        }
        catch (Exception ex)
        {
            Log.Info($"Não foi possível revogar o token do Google: {ex.Message}");
        }
    }

    private void ForgetToken()
    {
        _refreshToken = null;
        _accessToken = null;
        Account = null;
        CredentialStore.Delete(TokenTarget);
    }

    // ── Utilidades ──────────────────────────────────────────────────────────

    private static string? ReadAccount()
    {
        // O e-mail é guardado como "usuário" da credencial do token.
        try
        {
            return CredentialStore.ReadUserName(TokenTarget);
        }
        catch
        {
            return null;
        }
    }

    private static string? EmailFromIdToken(string? idToken)
    {
        string[]? parts = idToken?.Split('.');
        if (parts is not { Length: >= 2 })
            return null;
        try
        {
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var doc = JsonDocument.Parse(Convert.FromBase64String(payload));
            return doc.RootElement.TryGetProperty("email", out var email) ? email.GetString() : null;
        }
        catch
        {
            return null;
        }
    }

    internal static string ErrorText(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return "erro desconhecido";
        if (root.TryGetProperty("error_description", out var description))
            return description.GetString() ?? "";
        if (root.TryGetProperty("error", out var error))
        {
            if (error.ValueKind == JsonValueKind.String)
                return error.GetString() ?? "";
            if (error.TryGetProperty("message", out var message))
                return message.GetString() ?? "";
        }
        return "erro desconhecido";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
