using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowsDock.Settings;

/// <summary>Preferências da dock em %LOCALAPPDATA%\WindowsDock\settings.json.</summary>
public sealed class DockSettings
{
    public int Version { get; set; } = 1;

    /// <summary>Botões das configurações rápidas que o usuário ocultou em "Editar".</summary>
    public List<string> HiddenQuickSettings { get; set; } = new();

    public WeatherSettings Weather { get; set; } = new();

    /// <summary>Tema da dock: "system" (segue o Windows), "light" ou "dark".</summary>
    public string Theme { get; set; } = "system";

    /// <summary>
    /// Falso até a primeira execução ligar o início com o Windows (padrão da especificação).
    /// Depois disso vale só o que o usuário escolher no painel.
    /// </summary>
    public bool AutostartConfigured { get; set; }

    /// <summary>Quais widgets aparecem na barra.</summary>
    public WidgetSettings Widgets { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FilePath => Path.Combine(AppPaths.DataDir, "settings.json");

    private static DockSettings? _current;

    /// <summary>Configurações carregadas (lidas do disco na primeira vez).</summary>
    public static DockSettings Current => _current ??= Load();

    private static DockSettings Load()
    {
        if (!File.Exists(FilePath))
            return new DockSettings();

        try
        {
            return JsonSerializer.Deserialize<DockSettings>(File.ReadAllText(FilePath), Options) ?? new DockSettings();
        }
        catch (Exception ex)
        {
            string backup = FilePath + ".invalido";
            Log.Error($"settings.json inválido; copiado para {backup} e usando o padrão", ex);
            try { File.Copy(FilePath, backup, overwrite: true); } catch { /* melhor esforço */ }
            return new DockSettings();
        }
    }

    public void Save()
    {
        try
        {
            AppPaths.EnsureDataDir();
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao salvar settings.json", ex);
        }
    }
}

/// <summary>Widgets da barra que podem ser ocultados no painel de configurações.</summary>
public sealed class WidgetSettings
{
    public bool Media { get; set; } = true;
    public bool Weather { get; set; } = true;
    public bool Performance { get; set; } = true;
    public bool ClaudeUsage { get; set; } = true;
    public bool NextEvent { get; set; } = true;
}

/// <summary>Local do clima: a localização do Windows ou uma cidade escolhida.</summary>
public sealed class WeatherSettings
{
    public bool UseCurrentLocation { get; set; } = true;

    /// <summary>Cidade escolhida (quando UseCurrentLocation é falso).</summary>
    public string? City { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}
