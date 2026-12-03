using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using ManagedShell.Common.Helpers;
using Microsoft.Win32;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>Eventos do dia no Google Agenda, com navegação entre dias e a configuração da conta.</summary>
public partial class CalendarFlyout : Flyout
{
    private readonly CalendarService _calendar;
    private DateTime _day = DateTime.Today;
    private int _loadVersion;

    public CalendarFlyout(CalendarService calendar)
    {
        _calendar = calendar;
        InitializeComponent();
        DataContext = calendar;

        calendar.PropertyChanged += Calendar_PropertyChanged;
        Closed += (_, _) => calendar.PropertyChanged -= Calendar_PropertyChanged;

        UpdatePage();
        calendar.RefreshIfStale();
    }

    private void Calendar_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarService.State))
            UpdatePage();
        else if (e.PropertyName == nameof(CalendarService.TodayEvents) && _day == DateTime.Today)
            ShowEvents(_calendar.TodayEvents);
    }

    // ── Páginas ─────────────────────────────────────────────────────────────

    private void UpdatePage()
    {
        var state = _calendar.State;
        bool connected = state == CalendarState.Connected;
        bool connecting = state == CalendarState.Connecting;

        SetupPage.Visibility = state == CalendarState.NotConfigured ? Visibility.Visible : Visibility.Collapsed;
        ConnectPage.Visibility = state is CalendarState.NotConnected or CalendarState.Connecting
            ? Visibility.Visible : Visibility.Collapsed;
        EventsPage.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;

        ConnectText.Text = connecting
            ? "Continue no navegador: escolha a conta e permita o acesso à agenda."
            : "Entre com sua conta do Google para ver os eventos aqui. A dock só lê a agenda, nunca altera.";
        ConnectButton.Visibility = connecting ? Visibility.Collapsed : Visibility.Visible;
        CancelConnectButton.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;
        ReplaceCredentialsButton.Visibility = connecting ? Visibility.Collapsed : Visibility.Visible;

        // Navegação e rodapé só fazem sentido com a conta conectada.
        var connectedOnly = connected ? Visibility.Visible : Visibility.Collapsed;
        PreviousDayButton.Visibility = NextDayButton.Visibility = connectedOnly;
        AccountText.Visibility = RefreshButton.Visibility = OpenCalendarButton.Visibility = connectedOnly;
        DisconnectItem.Visibility = connectedOnly;
        ReplaceCredentialsItem.Visibility = state == CalendarState.NotConfigured ? Visibility.Collapsed : Visibility.Visible;

        if (!connected)
            _day = DateTime.Today;
        UpdateHeader();
        if (connected)
            _ = LoadDayAsync();
    }

    private void UpdateHeader()
    {
        DateTime today = DateTime.Today;
        DayTitle.Text = CalendarService.DayTitle(_day);
        DaySubtitle.Text = (_day - today).Days switch
        {
            0 => "Hoje",
            1 => "Amanhã",
            -1 => "Ontem",
            > 1 and var d => $"Daqui a {d} dias",
            var d => $"Há {-d} dias",
        };
        TodayButton.Visibility = _day == today || _calendar.State != CalendarState.Connected
            ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Eventos ─────────────────────────────────────────────────────────────

    private async Task LoadDayAsync()
    {
        int version = ++_loadVersion;
        UpdateHeader();

        if (_day == DateTime.Today)
        {
            ShowEvents(_calendar.TodayEvents);
            return;
        }

        EventsList.ItemsSource = null;
        EventsMessage.Text = "Carregando…";
        EventsMessage.Visibility = Visibility.Visible;
        try
        {
            var events = await _calendar.GetEventsAsync(_day);
            if (version == _loadVersion)
                ShowEvents(events);
        }
        catch (Exception ex)
        {
            if (version != _loadVersion)
                return;
            Log.Info($"Falha ao carregar o dia {_day:d}: {ex.Message}");
            EventsMessage.Text = "Não foi possível carregar este dia.";
        }
    }

    private void ShowEvents(IReadOnlyList<CalendarEvent> events)
    {
        EventsList.ItemsSource = events;
        EventsMessage.Text = events.Count == 0 ? "Nenhum evento neste dia." : "";
        EventsMessage.Visibility = events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PreviousDay_Click(object sender, RoutedEventArgs e) => GoTo(_day.AddDays(-1));

    private void NextDay_Click(object sender, RoutedEventArgs e) => GoTo(_day.AddDays(1));

    private void Today_Click(object sender, RoutedEventArgs e) => GoTo(DateTime.Today);

    private void GoTo(DateTime day)
    {
        _day = day.Date;
        _ = LoadDayAsync();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                CloseSafely();
                e.Handled = true;
                break;
            case Key.Left when _calendar.State == CalendarState.Connected:
                GoTo(_day.AddDays(-1));
                e.Handled = true;
                break;
            case Key.Right when _calendar.State == CalendarState.Connected:
                GoTo(_day.AddDays(1));
                e.Handled = true;
                break;
            case Key.Home when _calendar.State == CalendarState.Connected:
                GoTo(DateTime.Today);
                e.Handled = true;
                break;
        }
        base.OnPreviewKeyDown(e);
    }

    private void Event_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is CalendarEvent { Link: { } link })
            OpenUrl(link);
    }

    private void Join_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // não abre o evento também
        if ((sender as FrameworkElement)?.DataContext is CalendarEvent { MeetingLink: { } link })
            OpenUrl(link);
    }

    private void OpenCalendar_Click(object sender, RoutedEventArgs e) =>
        OpenUrl($"https://calendar.google.com/calendar/r/day/{_day:yyyy'/'M'/'d}");

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_day == DateTime.Today)
            _ = _calendar.RefreshAsync();
        else
            _ = LoadDayAsync();
    }

    // ── Conta ───────────────────────────────────────────────────────────────

    private void ChooseCredentials_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Credencial OAuth do Google Cloud",
            Filter = "Credencial do Google (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads",
        };

        // O diálogo tira o foco do pop-up; sem isso ele fecharia.
        KeepOpen = true;
        bool chosen;
        try
        {
            chosen = dialog.ShowDialog(this) == true;
        }
        finally
        {
            KeepOpen = false;
        }
        Activate();
        if (!chosen)
            return;

        string? error = _calendar.ImportCredentials(dialog.FileName);
        SetupErrorText.Text = error ?? "";
        SetupError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (error is not null && _calendar.State != CalendarState.NotConfigured)
            MessageBox.Show(this, error, "Credencial do Google", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OpenConsole_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://console.cloud.google.com/apis/library/calendar-json.googleapis.com");

    private void Connect_Click(object sender, RoutedEventArgs e) => _ = _calendar.ConnectAsync();

    private void CancelConnect_Click(object sender, RoutedEventArgs e) => _calendar.CancelConnect();

    private void More_Click(object sender, RoutedEventArgs e)
    {
        MoreButton.ContextMenu.PlacementTarget = MoreButton;
        MoreButton.ContextMenu.IsOpen = true;
    }

    private void Notifications_Click(object sender, RoutedEventArgs e)
    {
        CloseSafely();
        ShellHelper.ShowNotificationCenter();
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        KeepOpen = true;
        var answer = MessageBox.Show(this, "Desconectar a conta do Google? A dock deixa de mostrar a agenda até você conectar de novo.",
            "Google Agenda", MessageBoxButton.YesNo, MessageBoxImage.Question);
        KeepOpen = false;
        Activate();
        if (answer == MessageBoxResult.Yes)
            await _calendar.DisconnectAsync();
    }

    private void OpenUrl(string url)
    {
        CloseSafely();
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao abrir {url}", ex);
        }
    }
}
