using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using WindowsDock.Dock;

namespace WindowsDock.Services;

public enum CalendarState
{
    /// <summary>Falta a credencial do Google Cloud.</summary>
    NotConfigured,
    /// <summary>Tem credencial, falta conectar a conta.</summary>
    NotConnected,
    /// <summary>Esperando o login no navegador.</summary>
    Connecting,
    Connected,
}

/// <summary>Um evento já convertido para o fuso local.</summary>
public sealed class CalendarEvent
{
    public required string Title { get; init; }
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public required bool IsAllDay { get; init; }
    public required Brush Color { get; init; }
    public required string CalendarName { get; init; }
    public string? Location { get; init; }
    public string? Link { get; init; }
    public string? MeetingLink { get; init; }

    /// <summary>Preenchido para o dia exibido: "09:00" / "10:30", ou "Dia todo".</summary>
    public string StartText { get; set; } = "";
    public string EndText { get; set; } = "";
    public bool IsPast { get; set; }

    /// <summary>Local ou, na falta dele, o nome da agenda.</summary>
    public string Subtitle => string.IsNullOrWhiteSpace(Location) ? CalendarName : $"{Location} · {CalendarName}";
}

/// <summary>Eventos do Google Agenda (somente leitura) das agendas visíveis na conta.</summary>
public sealed class CalendarService : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");
    private const string Api = "https://www.googleapis.com/calendar/v3";

    // Cores de evento do Google Agenda (colorId 1–11).
    private static readonly string[] EventColors =
    [
        "#7986CB", "#33B679", "#8E24AA", "#E67C73", "#F6BF26", "#F4511E",
        "#039BE5", "#616161", "#3F51B5", "#0B8043", "#D50000",
    ];

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly GoogleAuth _auth;
    private CancellationTokenSource? _signIn;
    private bool _refreshing;
    private DateTime _lastRefresh;
    private DateTime _today = DateTime.Today;

    public CalendarService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _auth = new GoogleAuth(Http);
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = RefreshInterval };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        UpdateState();
        _ = RefreshAsync();
    }

    // ── Estado ──────────────────────────────────────────────────────────────

    private CalendarState _state;
    public CalendarState State { get => _state; private set => Set(ref _state, value); }

    private string? _account;
    public string? Account { get => _account; private set => Set(ref _account, value); }

    private string? _error;
    public string? Error { get => _error; private set => Set(ref _error, value); }

    private IReadOnlyList<CalendarEvent> _todayEvents = [];
    /// <summary>Eventos de hoje, ordenados (dia todo primeiro).</summary>
    public IReadOnlyList<CalendarEvent> TodayEvents { get => _todayEvents; private set => Set(ref _todayEvents, value); }

    private CalendarEvent? _nextEvent;
    /// <summary>Evento em andamento ou o próximo de hoje (sem os de dia todo); nulo se não houver.</summary>
    public CalendarEvent? NextEvent { get => _nextEvent; private set => Set(ref _nextEvent, value); }

    private string _nextEventWhen = "";
    /// <summary>"Agora · até 15:00", "em 25 min" ou "às 15:00".</summary>
    public string NextEventWhen { get => _nextEventWhen; private set => Set(ref _nextEventWhen, value); }

    private void UpdateState()
    {
        State = _signIn is not null ? CalendarState.Connecting
            : !_auth.HasClient ? CalendarState.NotConfigured
            : !_auth.IsSignedIn ? CalendarState.NotConnected
            : CalendarState.Connected;
        Account = _auth.Account;
        if (State != CalendarState.Connected)
        {
            TodayEvents = [];
            UpdateNextEvent();
        }
    }

    // ── Configuração e conexão ──────────────────────────────────────────────

    /// <summary>Importa o client_secret_….json. Devolve a mensagem de erro, ou nulo se deu certo.</summary>
    public string? ImportCredentials(string path)
    {
        try
        {
            _auth.ImportClient(path);
            Error = null;
            UpdateState();
            return null;
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao importar a credencial do Google", ex);
            return "Não foi possível ler esse arquivo.";
        }
    }

    public async Task ConnectAsync()
    {
        if (_signIn is not null || !_auth.HasClient)
            return;
        _signIn = new CancellationTokenSource();
        Error = null;
        UpdateState();
        try
        {
            await _auth.SignInAsync(_signIn.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelado pelo usuário ou pelo tempo limite.
            Error = _signIn.IsCancellationRequested ? null : "O tempo para entrar acabou. Tente de novo.";
        }
        catch (InvalidOperationException ex)
        {
            // Recusa do Google (acesso negado, credencial inválida): mensagem para o usuário, sem stack trace.
            Log.Info($"Conexão com o Google não concluída: {ex.Message}");
            Error = ex.Message;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao conectar ao Google", ex);
            Error = ex is HttpRequestException ? "Sem conexão com o Google. Verifique a internet." : ex.Message;
        }
        finally
        {
            _signIn.Dispose();
            _signIn = null;
            UpdateState();
        }
        if (State == CalendarState.Connected)
            await RefreshAsync();
    }

    public void CancelConnect() => _signIn?.Cancel();

    public async Task DisconnectAsync()
    {
        await _auth.SignOutAsync();
        Error = null;
        UpdateState();
    }

    // ── Atualização ─────────────────────────────────────────────────────────

    /// <summary>Atualiza se os dados tiverem mais de um minuto (ao abrir o pop-up).</summary>
    public void RefreshIfStale()
    {
        if (DateTime.Now - _lastRefresh > TimeSpan.FromMinutes(1))
            _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_refreshing || State != CalendarState.Connected)
            return;
        _refreshing = true;
        try
        {
            DateTime today = DateTime.Today;
            var events = await GetEventsAsync(today);
            _today = today;
            TodayEvents = events;
            Error = null;
            _lastRefresh = DateTime.Now;
            UpdateNextEvent();
        }
        catch (Exception ex)
        {
            Error = FriendlyError(ex);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Chamado a cada minuto pelo relógio: recalcula o próximo evento e troca de dia à meia-noite.</summary>
    public void Tick()
    {
        if (DateTime.Today != _today)
        {
            _today = DateTime.Today;
            TodayEvents = [];
            _ = RefreshAsync();
        }
        UpdateNextEvent();
    }

    private void UpdateNextEvent()
    {
        DateTime now = DateTime.Now;
        foreach (var e in TodayEvents)
            e.IsPast = e.End <= now;

        var next = TodayEvents.Where(e => !e.IsAllDay && e.End > now).MinBy(e => e.Start);
        NextEvent = next;
        if (next is null)
        {
            NextEventWhen = "";
            return;
        }

        if (next.Start <= now)
        {
            NextEventWhen = $"Agora · até {next.End:HH:mm}";
        }
        else
        {
            int minutes = (int)Math.Ceiling((next.Start - now).TotalMinutes);
            NextEventWhen = minutes <= 60 ? $"em {minutes} min" : $"às {next.Start:HH:mm}";
        }
    }

    private string FriendlyError(Exception ex)
    {
        switch (ex)
        {
            case GoogleAuthExpiredException expired:
                UpdateState();
                return expired.Message;
            case GoogleApiException api:
                return api.Message;
            case HttpRequestException or TaskCanceledException:
                return "Sem conexão com o Google Agenda. Tentando de novo em 5 minutos.";
            default:
                Log.Error("Falha ao ler o Google Agenda", ex);
                return "Não foi possível ler a agenda agora.";
        }
    }

    // ── API do Google Agenda ────────────────────────────────────────────────

    private sealed class GoogleApiException(string message) : Exception(message);

    private sealed record CalendarInfo(string Id, string Name, string Color);

    /// <summary>Eventos de um dia em todas as agendas visíveis, ordenados (dia todo primeiro).</summary>
    public async Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(DateTime day)
    {
        DateTime start = day.Date, end = start.AddDays(1);
        var calendars = await GetCalendarsAsync();

        string Rfc3339(DateTime t) =>
            Uri.EscapeDataString(new DateTimeOffset(t).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture));
        const string fields = "items(summary,start,end,status,htmlLink,location,hangoutLink,colorId,eventType," +
                              "conferenceData/entryPoints(entryPointType,uri),attendees(self,responseStatus))";

        var perCalendar = await Task.WhenAll(calendars.Select(async calendar =>
        {
            string url = $"{Api}/calendars/{Uri.EscapeDataString(calendar.Id)}/events" +
                         $"?timeMin={Rfc3339(start)}&timeMax={Rfc3339(end)}" +
                         "&singleEvents=true&orderBy=startTime&maxResults=100" +
                         $"&fields={Uri.EscapeDataString(fields)}";
            using var doc = await GetJsonAsync(url);
            return ParseEvents(doc.RootElement, calendar, start, end);
        }));

        var events = perCalendar.SelectMany(list => list)
            .OrderByDescending(e => e.IsAllDay)
            .ThenBy(e => e.Start)
            .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        DateTime now = DateTime.Now;
        foreach (var e in events)
        {
            e.IsPast = e.End <= now;
            if (e.IsAllDay)
            {
                e.StartText = "Dia todo";
            }
            else
            {
                // Evento que atravessa a meia-noite: mostra a parte deste dia.
                e.StartText = e.Start < start ? "00:00" : e.Start.ToString("HH:mm");
                e.EndText = e.End > end ? "24:00" : e.End.ToString("HH:mm");
            }
        }
        return events;
    }

    private async Task<List<CalendarInfo>> GetCalendarsAsync()
    {
        using var doc = await GetJsonAsync(
            $"{Api}/users/me/calendarList?minAccessRole=reader&maxResults=250" +
            $"&fields={Uri.EscapeDataString("items(id,summary,summaryOverride,backgroundColor,selected,primary)")}");

        var result = new List<CalendarInfo>();
        if (!doc.RootElement.TryGetProperty("items", out var items))
            return result;
        foreach (var item in items.EnumerateArray())
        {
            // Só as agendas marcadas como visíveis no Google Agenda.
            bool selected = item.TryGetProperty("selected", out var s) && s.GetBoolean();
            bool primary = item.TryGetProperty("primary", out var p) && p.GetBoolean();
            if (!selected && !primary)
                continue;
            string id = item.GetProperty("id").GetString()!;
            string name = (item.TryGetProperty("summaryOverride", out var o) ? o.GetString() : null)
                          ?? (item.TryGetProperty("summary", out var n) ? n.GetString() : null) ?? id;
            string color = item.TryGetProperty("backgroundColor", out var c) ? c.GetString() ?? "#039BE5" : "#039BE5";
            result.Add(new CalendarInfo(id, name, color));
        }
        return result;
    }

    private static List<CalendarEvent> ParseEvents(JsonElement root, CalendarInfo calendar, DateTime dayStart, DateTime dayEnd)
    {
        var result = new List<CalendarEvent>();
        if (!root.TryGetProperty("items", out var items))
            return result;

        foreach (var item in items.EnumerateArray())
        {
            if (Str(item, "status") == "cancelled" || Str(item, "eventType") == "workingLocation")
                continue;
            if (item.TryGetProperty("attendees", out var attendees) &&
                attendees.EnumerateArray().Any(a => a.TryGetProperty("self", out var self) && self.GetBoolean() &&
                                                    Str(a, "responseStatus") == "declined"))
                continue;

            var (start, startAllDay) = ParseTime(item.GetProperty("start"));
            var (end, _) = ParseTime(item.GetProperty("end"));
            if (end <= dayStart || start >= dayEnd)
                continue;

            string color = calendar.Color;
            if (int.TryParse(Str(item, "colorId"), out int colorId) && colorId is >= 1 and <= 11)
                color = EventColors[colorId - 1];

            string? meeting = Str(item, "hangoutLink");
            if (meeting is null && item.TryGetProperty("conferenceData", out var conference) &&
                conference.TryGetProperty("entryPoints", out var entryPoints))
            {
                meeting = entryPoints.EnumerateArray()
                    .Where(ep => Str(ep, "entryPointType") == "video")
                    .Select(ep => Str(ep, "uri"))
                    .FirstOrDefault(uri => uri is not null);
            }

            result.Add(new CalendarEvent
            {
                Title = Str(item, "summary") is { Length: > 0 } title ? title : "(Sem título)",
                Start = start,
                End = end,
                IsAllDay = startAllDay,
                Color = BrushFrom(color),
                CalendarName = calendar.Name,
                Location = Str(item, "location"),
                Link = Str(item, "htmlLink"),
                MeetingLink = meeting,
            });
        }
        return result;
    }

    /// <summary>"date" (dia todo) ou "dateTime" (RFC 3339), no fuso local.</summary>
    private static (DateTime Time, bool AllDay) ParseTime(JsonElement element)
    {
        if (element.TryGetProperty("dateTime", out var dateTime))
            return (DateTimeOffset.Parse(dateTime.GetString()!, CultureInfo.InvariantCulture).LocalDateTime, false);
        return (DateTime.ParseExact(element.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture), true);
    }

    private async Task<JsonDocument> GetJsonAsync(string url)
    {
        for (int attempt = 0; ; attempt++)
        {
            string token = await _auth.GetAccessTokenAsync(forceRefresh: attempt > 0, CancellationToken.None);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await Http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();

            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                continue; // token de acesso vencido antes da hora: renova e tenta de novo
            if (response.IsSuccessStatusCode)
                return JsonDocument.Parse(body);

            string detail;
            try
            {
                using var doc = JsonDocument.Parse(body);
                detail = GoogleAuth.ErrorText(doc.RootElement);
            }
            catch (JsonException)
            {
                detail = $"HTTP {(int)response.StatusCode}";
            }
            Log.Info($"Google Agenda respondeu {(int)response.StatusCode}: {detail}");

            if (response.StatusCode == HttpStatusCode.Forbidden &&
                detail.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase))
            {
                // Conectado sem a permissão da agenda: desfaz para o usuário conectar de novo marcando a caixa.
                await _auth.SignOutAsync();
                throw new GoogleAuthExpiredException(GoogleAuth.MissingScopeMessage);
            }
            if (response.StatusCode == HttpStatusCode.Forbidden &&
                (detail.Contains("has not been used", StringComparison.OrdinalIgnoreCase) ||
                 detail.Contains("is disabled", StringComparison.OrdinalIgnoreCase)))
                throw new GoogleApiException("A Google Calendar API não está ativada no seu projeto do Google Cloud. " +
                                             "Ative-a no console e tente de novo em alguns minutos.");
            throw new GoogleApiException($"O Google Agenda recusou o pedido: {detail}");
        }
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Brush BrushFrom(string hex)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch (FormatException)
        {
            return Brushes.DodgerBlue;
        }
    }

    // ── Textos ──────────────────────────────────────────────────────────────

    /// <summary>"Quarta-feira, 3 de dezembro".</summary>
    public static string DayTitle(DateTime day)
    {
        string text = day.ToString("dddd, d 'de' MMMM", PtBr);
        return char.ToUpper(text[0], PtBr) + text[1..];
    }
}
