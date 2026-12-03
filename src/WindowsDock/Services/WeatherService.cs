using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using Windows.Devices.Geolocation;
using WindowsDock.Dock;
using WindowsDock.Settings;

namespace WindowsDock.Services;

/// <summary>Tipo de ícone do clima (desenhos em Themes/WeatherIcons.xaml).</summary>
public enum WeatherKind
{
    ClearDay, ClearNight, PartlyCloudyDay, PartlyCloudyNight, Cloudy,
    Fog, Drizzle, Rain, Snow, Storm,
}

public sealed record HourlyForecast(string Hour, WeatherKind Kind, string Temperature, string? Precipitation);

public sealed record DailyForecast(string Day, WeatherKind Kind, string Description, string Min, string Max, string? Precipitation);

public sealed record CityResult(string Name, string Detail, double Latitude, double Longitude);

/// <summary>Clima pela Open-Meteo (gratuita, sem chave), para a localização do Windows ou uma cidade escolhida.</summary>
public sealed class WeatherService : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(15);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly HttpClient Http = CreateHttp();

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private bool _refreshing;

    // Último nome de cidade encontrado para a localização atual (evita repetir a consulta).
    private (double Lat, double Lon, string Name)? _reverseCache;

    public WeatherService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = RefreshInterval };
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        _ = RefreshAsync();
    }

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        // O Nominatim (nome da cidade a partir da localização) exige um User-Agent que identifique o app.
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WindowsDock/0.1");
        return http;
    }

    private static WeatherSettings Settings => DockSettings.Current.Weather;

    // ── Estado ──────────────────────────────────────────────────────────────

    private bool _hasData;
    public bool HasData { get => _hasData; private set => Set(ref _hasData, value); }

    private string _city = "";
    public string City { get => _city; private set => Set(ref _city, value); }

    private string _temperature = "--";
    public string Temperature { get => _temperature; private set => Set(ref _temperature, value); }

    private WeatherKind _kind = WeatherKind.Cloudy;
    public WeatherKind Kind { get => _kind; private set => Set(ref _kind, value); }

    private string _description = "";
    public string Description { get => _description; private set => Set(ref _description, value); }

    private string _details = "";
    /// <summary>Sensação, umidade e vento.</summary>
    public string Details { get => _details; private set => Set(ref _details, value); }

    private string? _error;
    /// <summary>Último erro (nulo se a última atualização deu certo).</summary>
    public string? Error { get => _error; private set => Set(ref _error, value); }

    private string _updatedAt = "";
    public string UpdatedAt { get => _updatedAt; private set => Set(ref _updatedAt, value); }

    public ObservableCollection<HourlyForecast> Hourly { get; } = new();
    public ObservableCollection<DailyForecast> Daily { get; } = new();

    public bool UseCurrentLocation => Settings.UseCurrentLocation;

    public string ToolTip => HasData ? $"{City}: {Description}, {Temperature}" : Error ?? "Clima";

    // ── Local ───────────────────────────────────────────────────────────────

    /// <summary>Passa a usar a localização do Windows.</summary>
    public Task UseCurrentLocationAsync()
    {
        Settings.UseCurrentLocation = true;
        DockSettings.Current.Save();
        OnPropertyChanged(nameof(UseCurrentLocation));
        return RefreshAsync();
    }

    /// <summary>Passa a usar uma cidade fixa.</summary>
    public Task UseCityAsync(CityResult city)
    {
        Settings.UseCurrentLocation = false;
        Settings.City = city.Name;
        Settings.Latitude = city.Latitude;
        Settings.Longitude = city.Longitude;
        DockSettings.Current.Save();
        OnPropertyChanged(nameof(UseCurrentLocation));
        return RefreshAsync();
    }

    /// <summary>Busca cidades pelo nome (geocodificação da Open-Meteo).</summary>
    public static async Task<IReadOnlyList<CityResult>> SearchCitiesAsync(string query)
    {
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=8&language=pt&format=json&name=" +
                     Uri.EscapeDataString(query.Trim());
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        if (!doc.RootElement.TryGetProperty("results", out var results))
            return Array.Empty<CityResult>();

        return results.EnumerateArray().Select(r =>
        {
            string name = r.GetProperty("name").GetString() ?? "";
            var parts = new[] { "admin1", "country" }
                .Select(key => r.TryGetProperty(key, out var v) ? v.GetString() : null)
                .Where(s => !string.IsNullOrEmpty(s) && s != name);
            return new CityResult(name, string.Join(", ", parts),
                r.GetProperty("latitude").GetDouble(), r.GetProperty("longitude").GetDouble());
        }).ToList();
    }

    private async Task<(double Lat, double Lon, string Name)> ResolveLocationAsync()
    {
        if (!Settings.UseCurrentLocation && Settings.Latitude is { } lat && Settings.Longitude is { } lon)
            return (lat, lon, Settings.City ?? "");

        var access = await Geolocator.RequestAccessAsync();
        if (access != GeolocationAccessStatus.Allowed)
            throw new WeatherException("Localização do Windows desativada. Ative-a ou escolha uma cidade.");

        var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
        Geoposition position;
        try
        {
            position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            throw new WeatherException("Não foi possível obter a localização. Escolha uma cidade.", ex);
        }

        double latitude = position.Coordinate.Point.Position.Latitude;
        double longitude = position.Coordinate.Point.Position.Longitude;
        return (latitude, longitude, await ReverseGeocodeAsync(latitude, longitude));
    }

    /// <summary>Nome da cidade para uma coordenada (OpenStreetMap/Nominatim), com cache.</summary>
    private async Task<string> ReverseGeocodeAsync(double lat, double lon)
    {
        if (_reverseCache is { } cache && Math.Abs(cache.Lat - lat) < 0.05 && Math.Abs(cache.Lon - lon) < 0.05)
            return cache.Name;

        try
        {
            string url = FormattableString.Invariant(
                $"https://nominatim.openstreetmap.org/reverse?format=jsonv2&zoom=10&accept-language=pt-BR&lat={lat:0.###}&lon={lon:0.###}");
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            string? name = null;
            if (doc.RootElement.TryGetProperty("address", out var address))
            {
                foreach (string key in new[] { "city", "town", "village", "municipality", "county", "state" })
                {
                    if (address.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } found)
                    {
                        name = found;
                        break;
                    }
                }
            }
            name ??= "Localização atual";
            _reverseCache = (lat, lon, name);
            return name;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao obter o nome da cidade", ex);
            return "Localização atual";
        }
    }

    // ── Previsão ────────────────────────────────────────────────────────────

    public async Task RefreshAsync()
    {
        if (_refreshing)
            return;
        _refreshing = true;
        try
        {
            var (lat, lon, name) = await ResolveLocationAsync();
            string url = FormattableString.Invariant(
                $"https://api.open-meteo.com/v1/forecast?latitude={lat:0.####}&longitude={lon:0.####}") +
                "&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code,is_day" +
                "&hourly=temperature_2m,weather_code,is_day,precipitation_probability" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max" +
                "&timezone=auto&forecast_days=7";
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
            Apply(doc.RootElement, name);
            Error = null;
        }
        catch (Exception ex)
        {
            Error = ex is WeatherException ? ex.Message : "Não foi possível atualizar o clima.";
            Log.Error("Falha ao atualizar o clima", ex);
            if (!HasData)
                Temperature = "--";
        }
        finally
        {
            _refreshing = false;
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    private void Apply(JsonElement root, string city)
    {
        var current = root.GetProperty("current");
        bool isDay = current.GetProperty("is_day").GetInt32() == 1;
        int code = current.GetProperty("weather_code").GetInt32();

        City = city;
        Temperature = FormatTemp(current.GetProperty("temperature_2m").GetDouble());
        Kind = KindFor(code, isDay);
        Description = DescriptionFor(code, isDay);
        Details = $"Sensação {FormatTemp(current.GetProperty("apparent_temperature").GetDouble())} · " +
                  $"Umidade {current.GetProperty("relative_humidity_2m").GetDouble():0}% · " +
                  $"Vento {current.GetProperty("wind_speed_10m").GetDouble():0} km/h";
        UpdatedAt = $"Atualizado às {DateTime.Now:HH:mm}";

        // Próximas 8 horas (os horários vêm no fuso do local).
        var hourly = root.GetProperty("hourly");
        var times = hourly.GetProperty("time").EnumerateArray().Select(t => DateTime.Parse(t.GetString()!, CultureInfo.InvariantCulture)).ToList();
        DateTime localNow = DateTime.Parse(current.GetProperty("time").GetString()!, CultureInfo.InvariantCulture);
        int start = times.FindIndex(t => t > localNow.AddMinutes(-localNow.Minute));
        Hourly.Clear();
        for (int i = Math.Max(start, 0); i < times.Count && Hourly.Count < 8; i++)
        {
            int hourCode = hourly.GetProperty("weather_code")[i].GetInt32();
            bool hourDay = hourly.GetProperty("is_day")[i].GetInt32() == 1;
            Hourly.Add(new HourlyForecast(
                times[i].ToString("HH:mm", PtBr),
                KindFor(hourCode, hourDay),
                FormatTemp(hourly.GetProperty("temperature_2m")[i].GetDouble()),
                FormatChance(hourly.GetProperty("precipitation_probability")[i])));
        }

        // Próximos 7 dias.
        var daily = root.GetProperty("daily");
        Daily.Clear();
        int index = 0;
        foreach (var day in daily.GetProperty("time").EnumerateArray())
        {
            DateTime date = DateTime.Parse(day.GetString()!, CultureInfo.InvariantCulture);
            int dayCode = daily.GetProperty("weather_code")[index].GetInt32();
            string label = index == 0 ? "Hoje" : PtBr.TextInfo.ToTitleCase(date.ToString("ddd", PtBr).TrimEnd('.'));
            Daily.Add(new DailyForecast(
                label,
                KindFor(dayCode, isDay: true),
                DescriptionFor(dayCode, isDay: true),
                FormatTemp(daily.GetProperty("temperature_2m_min")[index].GetDouble()),
                FormatTemp(daily.GetProperty("temperature_2m_max")[index].GetDouble()),
                FormatChance(daily.GetProperty("precipitation_probability_max")[index])));
            index++;
        }

        HasData = true;
    }

    private static string FormatTemp(double celsius) => $"{Math.Round(celsius):0}°";

    private static string? FormatChance(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.GetDouble() >= 10 ? $"{value.GetDouble():0}%" : null;

    // ── Códigos de tempo da OMM ─────────────────────────────────────────────

    public static WeatherKind KindFor(int code, bool isDay) => code switch
    {
        0 => isDay ? WeatherKind.ClearDay : WeatherKind.ClearNight,
        1 or 2 => isDay ? WeatherKind.PartlyCloudyDay : WeatherKind.PartlyCloudyNight,
        3 => WeatherKind.Cloudy,
        45 or 48 => WeatherKind.Fog,
        51 or 53 or 55 or 56 or 57 => WeatherKind.Drizzle,
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => WeatherKind.Rain,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherKind.Snow,
        95 or 96 or 99 => WeatherKind.Storm,
        _ => WeatherKind.Cloudy,
    };

    public static string DescriptionFor(int code, bool isDay) => code switch
    {
        0 => isDay ? "Ensolarado" : "Céu limpo",
        1 => isDay ? "Predomínio de sol" : "Poucas nuvens",
        2 => "Parcialmente nublado",
        3 => "Nublado",
        45 => "Neblina",
        48 => "Neblina com geada",
        51 => "Garoa fraca",
        53 => "Garoa",
        55 => "Garoa forte",
        56 or 57 => "Garoa congelante",
        61 => "Chuva fraca",
        63 => "Chuva",
        65 => "Chuva forte",
        66 or 67 => "Chuva congelante",
        71 => "Neve fraca",
        73 => "Neve",
        75 => "Neve forte",
        77 => "Grãos de neve",
        80 => "Pancadas de chuva fracas",
        81 => "Pancadas de chuva",
        82 => "Pancadas de chuva fortes",
        85 or 86 => "Pancadas de neve",
        95 => "Trovoada",
        96 or 99 => "Trovoada com granizo",
        _ => "—",
    };

    private sealed class WeatherException : Exception
    {
        public WeatherException(string message, Exception? inner = null) : base(message, inner)
        {
        }
    }
}
