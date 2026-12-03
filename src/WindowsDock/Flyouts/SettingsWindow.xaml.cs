using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WindowsDock.Services;
using WindowsDock.Settings;
using WindowsDock.Shell;
using WindowsDock.Theming;

namespace WindowsDock.Flyouts;

/// <summary>Painel de configurações da dock (clique direito na barra → Configurações da dock).</summary>
public partial class SettingsWindow : Window
{
    private static SettingsWindow? _open;
    private readonly DockWindow _dock;
    private bool _loading = true;

    private SettingsWindow(DockWindow dock)
    {
        _dock = dock;
        InitializeComponent();

        VersionText.Text = $"Windows Dock {typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3)}";
        LoadStartup();
        LoadTheme();
        BuildWidgetRows();
        UpdateWeather();
        UpdateAccounts();

        dock.Calendar.PropertyChanged += Service_PropertyChanged;
        dock.ClaudeUsage.PropertyChanged += Service_PropertyChanged;
        dock.Weather.PropertyChanged += Service_PropertyChanged;
        Closed += (_, _) =>
        {
            dock.Calendar.PropertyChanged -= Service_PropertyChanged;
            dock.ClaudeUsage.PropertyChanged -= Service_PropertyChanged;
            dock.Weather.PropertyChanged -= Service_PropertyChanged;
            _open = null;
        };
        _loading = false;
    }

    /// <summary>Abre o painel (ou traz para a frente, se já estiver aberto).</summary>
    public static void ShowFor(DockWindow dock)
    {
        Flyout.CloseCurrent();
        if (_open is null)
        {
            _open = new SettingsWindow(dock);
            _open.Show();
        }
        _open.Activate();
    }

    private void Service_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is WeatherService)
            UpdateWeather();
        else
            UpdateAccounts();
    }

    // ── Geral ───────────────────────────────────────────────────────────────

    private void LoadStartup()
    {
        StartupSwitch.IsChecked = Autostart.IsEnabled;
        StartupDetail.Text = Autostart.IsEnabled && !Autostart.PointsToThisExe
            ? $"Ligado para outro executável: {Autostart.RegisteredCommand}. Desligue e ligue para usar este."
            : "A dock abre sozinha quando você entra no Windows.";
    }

    private void StartupSwitch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Autostart.Set(StartupSwitch.IsChecked == true);
            DockSettings.Current.AutostartConfigured = true;
            DockSettings.Current.Save();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao mudar o início com o Windows", ex);
        }
        LoadStartup();
    }

    // ── Aparência ───────────────────────────────────────────────────────────

    private void LoadTheme()
    {
        (DockSettings.Current.Theme switch
        {
            "light" => ThemeLight,
            "dark" => ThemeDark,
            _ => ThemeSystem,
        }).IsChecked = true;
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton { Tag: string theme })
            return;
        DockSettings.Current.Theme = theme;
        DockSettings.Current.Save();
        ThemeManager.Refresh();
        Log.Info($"Tema da dock: {theme}");
    }

    // ── Widgets ─────────────────────────────────────────────────────────────

    private void BuildWidgetRows()
    {
        var widgets = DockSettings.Current.Widgets;
        var rows = new (string Title, string Detail, Func<bool> Get, Action<bool> Set)[]
        {
            ("Mídia", "Capa, título e controles do que está tocando", () => widgets.Media, v => widgets.Media = v),
            ("Clima", "Ícone, temperatura e cidade", () => widgets.Weather, v => widgets.Weather = v),
            ("Desempenho", "Uso de CPU e RAM", () => widgets.Performance, v => widgets.Performance = v),
            ("Uso do Claude", "Sessão de 5 horas e semana do plano", () => widgets.ClaudeUsage, v => widgets.ClaudeUsage = v),
            ("Próximo evento da agenda", "Ao lado do relógio", () => widgets.NextEvent, v => widgets.NextEvent = v),
        };

        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            if (i > 0)
                WidgetRows.Children.Add(new Border { Style = (Style)FindResource("Divider") });

            var grid = new Grid { Style = (Style)FindResource("Row") };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
            text.Children.Add(new TextBlock { Text = row.Title });
            text.Children.Add(new TextBlock { Text = row.Detail, Style = (Style)FindResource("RowDetail") });
            grid.Children.Add(text);

            var toggle = new ToggleButton
            {
                Style = (Style)FindResource("SwitchStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                IsChecked = row.Get(),
            };
            Grid.SetColumn(toggle, 1);
            toggle.Click += (_, _) =>
            {
                row.Set(toggle.IsChecked == true);
                DockSettings.Current.Save();
                _dock.ApplyWidgetSettings();
            };
            grid.Children.Add(toggle);

            WidgetRows.Children.Add(grid);
        }
    }

    // ── Clima ───────────────────────────────────────────────────────────────

    private void UpdateWeather()
    {
        string city = string.IsNullOrEmpty(_dock.Weather.City) ? "—" : _dock.Weather.City;
        WeatherDetail.Text = DockSettings.Current.Weather.UseCurrentLocation
            ? $"{city} · localização do Windows"
            : $"{city} · cidade escolhida";
    }

    private void WeatherLocation_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _dock.OpenWeatherLocation();
    }

    // ── Contas ──────────────────────────────────────────────────────────────

    private void UpdateAccounts()
    {
        var calendar = _dock.Calendar;
        (GoogleDetail.Text, GoogleButtonText.Text) = calendar.State switch
        {
            CalendarState.Connected => ($"Conectado como {calendar.Account ?? "conta do Google"}", "Desconectar"),
            CalendarState.Connecting => ("Conectando no navegador…", "Abrir"),
            CalendarState.NotConnected => ("Credencial importada, conta não conectada", "Conectar…"),
            _ => ("Não configurado", "Configurar…"),
        };

        var claude = _dock.ClaudeUsage;
        (ClaudeDetail.Text, ClaudeButtonText.Text) = claude.State switch
        {
            ClaudeUsageState.Ok => ($"Conectado{(claude.Plan is null ? "" : $" · plano {claude.Plan}")}", "Sair"),
            ClaudeUsageState.Unavailable => ("Conectado, mas o uso está indisponível agora", "Sair"),
            ClaudeUsageState.NotSignedIn => ("Não conectado", "Entrar…"),
            _ => (claude.IsActive ? "Verificando…" : "Widget oculto", "Entrar…"),
        };
    }

    private async void GoogleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_dock.Calendar.State == CalendarState.Connected)
        {
            var answer = MessageBox.Show(this, "Desconectar a conta do Google? A dock deixa de mostrar a agenda até você conectar de novo.",
                "Google Agenda", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
                await _dock.Calendar.DisconnectAsync();
            return;
        }
        Close();
        _dock.OpenCalendar();
    }

    private async void ClaudeButton_Click(object sender, RoutedEventArgs e)
    {
        var usage = _dock.ClaudeUsage;
        if (usage.State is ClaudeUsageState.Ok or ClaudeUsageState.Unavailable)
        {
            var answer = MessageBox.Show(this, "Sair da conta do claude.ai na dock? O widget de uso fica vazio até você entrar de novo.",
                "Claude", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
                await usage.SignOutAsync();
            return;
        }
        ClaudeLoginWindow.ShowLogin(() => _ = usage.RefreshAsync());
    }

    // ── Sobre ───────────────────────────────────────────────────────────────

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AppPaths.EnsureDataDir();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.DataDir}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao abrir a pasta de dados", ex);
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _dock.RequestExit();
    }

    // ── Janela ──────────────────────────────────────────────────────────────

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
