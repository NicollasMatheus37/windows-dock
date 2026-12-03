using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindowsDock.Dock;

/// <summary>Layout salvo em %LOCALAPPDATA%\WindowsDock\dock.json.</summary>
public sealed class DockConfig
{
    public int Version { get; set; } = 1;
    public List<ItemConfig> Items { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FilePath => Path.Combine(AppPaths.DataDir, "dock.json");

    /// <summary>Carrega o layout; null se ainda não existe (primeira execução).</summary>
    public static DockConfig? Load()
    {
        if (!File.Exists(FilePath))
            return null;

        try
        {
            return JsonSerializer.Deserialize<DockConfig>(File.ReadAllText(FilePath), Options) ?? new DockConfig();
        }
        catch (Exception ex)
        {
            string backup = FilePath + ".invalido";
            Log.Error($"dock.json inválido; copiado para {backup} e começando vazio", ex);
            try { File.Copy(FilePath, backup, overwrite: true); } catch { /* melhor esforço */ }
            return new DockConfig();
        }
    }

    public void Save()
    {
        AppPaths.EnsureDataDir();
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
        File.Move(temp, FilePath, overwrite: true);
    }
}

public sealed class ItemConfig
{
    public const string AppKind = "app";
    public const string SeparatorKind = "separator";
    public const string FolderKind = "folder";

    public string Kind { get; set; } = AppKind;
    public string? Name { get; set; }
    public string? Aumid { get; set; }
    public string? ExePath { get; set; }
    public string? LaunchPath { get; set; }
    public List<ItemConfig>? Apps { get; set; }

    public static ItemConfig From(DockItem item) => item switch
    {
        AppItem app => FromApp(app),
        SeparatorItem => new ItemConfig { Kind = SeparatorKind },
        FolderItem folder => new ItemConfig
        {
            Kind = FolderKind,
            Name = folder.Name,
            Apps = folder.Apps.Select(FromApp).ToList(),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };

    private static ItemConfig FromApp(AppItem app) => new()
    {
        Kind = AppKind,
        Name = app.Name,
        Aumid = app.Aumid,
        ExePath = app.ExePath,
        LaunchPath = app.LaunchPath,
    };

    public DockItem? ToItem() => Kind switch
    {
        AppKind => ToApp(),
        SeparatorKind => new SeparatorItem(),
        FolderKind => new FolderItem(Name ?? "Pasta", (Apps ?? new()).Select(a => a.ToApp())),
        _ => null,
    };

    private AppItem ToApp() => new(Name ?? "App", Aumid, ExePath, LaunchPath, isPinned: true);
}
