using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Windows.UI.ViewManagement;

namespace WindowsDock.Theming;

/// <summary>
/// Segue o tema do Windows (claro/escuro da barra de tarefas) e a cor de destaque, e
/// publica os pincéis da dock como recursos da aplicação (usados via DynamicResource).
/// </summary>
internal static class ThemeManager
{
    private const string PersonalizeKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static ResourceDictionary? _resources;
    private static UISettings? _uiSettings;

    public static event EventHandler? Changed;

    public static bool IsLight { get; private set; }

    /// <summary>Tingimento aplicado pelo DWM sobre o desfoque do vidro.</summary>
    public static Color GlassTint { get; private set; }

    public static void Initialize(ResourceDictionary resources)
    {
        _resources = resources;
        try
        {
            _uiSettings = new UISettings();
        }
        catch (Exception ex)
        {
            Log.Error("UISettings indisponível; cor de destaque virá do registro", ex);
        }
        Refresh();
    }

    public static void Refresh()
    {
        if (_resources is null)
            return;

        // A taskbar segue o tema do *sistema* (não o dos apps).
        // Tema escolhido no painel ("system" segue o Windows). WINDOWSDOCK_THEME=light|dark tem
        // prioridade (útil para testar sem mexer nas configurações).
        string? forced = Environment.GetEnvironmentVariable("WINDOWSDOCK_THEME") ?? Settings.DockSettings.Current.Theme;
        IsLight = forced?.ToLowerInvariant() switch
        {
            "light" => true,
            "dark" => false,
            _ => Registry.GetValue(PersonalizeKey, "SystemUsesLightTheme", 0) is int light && light == 1,
        };
        Color accent = ReadAccent(IsLight);

        if (IsLight)
        {
            GlassTint = Color.FromArgb(0x30, 0xF3, 0xF3, 0xF3);
            Set("DockBackground", 0xB8, 0xF3, 0xF3, 0xF3);
            Set("PopupBackground", 0xD0, 0xF9, 0xF9, 0xF9);
            Set("DockBorder", 0x1F, 0x00, 0x00, 0x00);
            Set("DockForeground", 0xE4, 0x00, 0x00, 0x00);
            Set("DockSecondaryForeground", 0x9E, 0x00, 0x00, 0x00);
            Set("DockHover", 0x80, 0xFF, 0xFF, 0xFF);
            Set("DockPressed", 0x4D, 0xFF, 0xFF, 0xFF);
            Set("DockActive", 0xB3, 0xFF, 0xFF, 0xFF);
            Set("DockIndicator", 0x72, 0x00, 0x00, 0x00);
            Set("MenuHover", 0x0F, 0x00, 0x00, 0x00);
            Set("FolderBackground", 0x1A, 0x00, 0x00, 0x00);
            Set("ToolTipBackground", 0xFF, 0xF9, 0xF9, 0xF9);
            Set("TileBackground", 0xB3, 0xFF, 0xFF, 0xFF);
            Set("FooterBackground", 0x0D, 0x00, 0x00, 0x00);
        }
        else
        {
            GlassTint = Color.FromArgb(0x30, 0x20, 0x20, 0x20);
            Set("DockBackground", 0xB0, 0x1C, 0x1C, 0x1C);
            Set("PopupBackground", 0xD0, 0x2C, 0x2C, 0x2C);
            Set("DockBorder", 0x24, 0xFF, 0xFF, 0xFF);
            Set("DockForeground", 0xFF, 0xFF, 0xFF, 0xFF);
            Set("DockSecondaryForeground", 0xC5, 0xFF, 0xFF, 0xFF);
            Set("DockHover", 0x14, 0xFF, 0xFF, 0xFF);
            Set("DockPressed", 0x0C, 0xFF, 0xFF, 0xFF);
            Set("DockActive", 0x10, 0xFF, 0xFF, 0xFF);
            Set("DockIndicator", 0x9E, 0xFF, 0xFF, 0xFF);
            Set("MenuHover", 0x14, 0xFF, 0xFF, 0xFF);
            Set("FolderBackground", 0x26, 0xFF, 0xFF, 0xFF);
            Set("ToolTipBackground", 0xFF, 0x2C, 0x2C, 0x2C);
            Set("TileBackground", 0x14, 0xFF, 0xFF, 0xFF);
            Set("FooterBackground", 0x26, 0x00, 0x00, 0x00);
        }

        SetBrush("DockAccent", accent);
        // Texto sobre a cor de destaque (botões ligados): preto ou branco, o que contrastar mais.
        double luminance = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255;
        SetBrush("AccentForeground", luminance > 0.5 ? Color.FromArgb(0xE4, 0, 0, 0) : Colors.White);
        Log.Info($"Tema aplicado: {(IsLight ? "claro" : "escuro")}, destaque #{accent.R:X2}{accent.G:X2}{accent.B:X2}");
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// O traço da janela em foco usa o tom de destaque que o Windows 11 usa na taskbar:
    /// mais claro no tema escuro, mais escuro no tema claro.
    /// </summary>
    private static Color ReadAccent(bool isLight)
    {
        try
        {
            if (_uiSettings is not null)
            {
                var c = _uiSettings.GetColorValue(isLight ? UIColorType.AccentDark1 : UIColorType.AccentLight2);
                return Color.FromArgb(0xFF, c.R, c.G, c.B);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a cor de destaque", ex);
        }

        // Fallback: HKCU\...\DWM\AccentColor (0xAABBGGRR)
        if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int abgr)
            return Color.FromArgb(0xFF, (byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));

        return Color.FromRgb(0x4C, 0xC2, 0xFF);
    }

    private static void Set(string key, byte a, byte r, byte g, byte b) => SetBrush(key, Color.FromArgb(a, r, g, b));

    private static void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        _resources![key] = brush;
    }
}
