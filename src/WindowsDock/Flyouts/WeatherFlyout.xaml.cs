using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WindowsDock.Services;

namespace WindowsDock.Flyouts;

/// <summary>Previsão das próximas horas e dias, e escolha do local.</summary>
public partial class WeatherFlyout : Flyout
{
    private readonly WeatherService _weather;
    private int _searchVersion;

    public WeatherFlyout(WeatherService weather, bool showLocation = false)
    {
        _weather = weather;
        InitializeComponent();
        DataContext = weather;

        // Sem dados (ex.: localização negada), já abre na escolha do local.
        if (!weather.HasData || showLocation)
            ShowLocationPage(true);
    }

    private void ShowLocationPage(bool show)
    {
        ForecastPage.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        LocationPage.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
            Dispatcher.BeginInvoke(() => SearchBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ChangeLocation_Click(object sender, RoutedEventArgs e) => ShowLocationPage(true);

    private void Back_Click(object sender, RoutedEventArgs e) => ShowLocationPage(false);

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = _weather.RefreshAsync();

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (LocationPage.Visibility == Visibility.Visible && _weather.HasData)
                ShowLocationPage(false);
            else
                CloseSafely();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    private async void UseCurrentLocation_Click(object sender, RoutedEventArgs e)
    {
        ShowLocationPage(false);
        await _weather.UseCurrentLocationAsync();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) =>
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private async void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text))
            return;
        e.Handled = true;

        int version = ++_searchVersion;
        ShowMessage("Buscando…");
        SearchResults.ItemsSource = null;
        try
        {
            var results = await WeatherService.SearchCitiesAsync(SearchBox.Text);
            if (version != _searchVersion)
                return;
            SearchResults.ItemsSource = results;
            ShowMessage(results.Count == 0 ? "Nenhuma cidade encontrada." : null);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao buscar cidades", ex);
            if (version == _searchVersion)
                ShowMessage("Não foi possível buscar agora. Verifique a conexão.");
        }
    }

    private void ShowMessage(string? message)
    {
        SearchMessage.Text = message ?? "";
        SearchMessage.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void City_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not CityResult city)
            return;
        ShowLocationPage(false);
        await _weather.UseCityAsync(city);
    }
}
