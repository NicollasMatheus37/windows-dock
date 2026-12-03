using System.Windows.Threading;
using Windows.System.Power;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>Bateria (carga, tempo restante, carregando) e estado da Economia de energia.</summary>
public sealed class PowerService : ObservableObject
{
    private readonly Dispatcher _dispatcher;

    public PowerService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        PowerManager.RemainingChargePercentChanged += OnChanged;
        PowerManager.BatteryStatusChanged += OnChanged;
        PowerManager.PowerSupplyStatusChanged += OnChanged;
        PowerManager.RemainingDischargeTimeChanged += OnChanged;
        PowerManager.EnergySaverStatusChanged += OnChanged;
        Refresh();
    }

    private void OnChanged(object? sender, object e) => _dispatcher.BeginInvoke(DispatcherPriority.Background, Refresh);

    private bool _hasBattery;
    public bool HasBattery { get => _hasBattery; private set => Set(ref _hasBattery, value); }

    private int _percent;
    public int Percent { get => _percent; private set => Set(ref _percent, value); }

    private bool _isCharging;
    public bool IsCharging { get => _isCharging; private set => Set(ref _isCharging, value); }

    private bool _isPluggedIn;
    public bool IsPluggedIn { get => _isPluggedIn; private set => Set(ref _isPluggedIn, value); }

    private bool _energySaverOn;
    public bool EnergySaverOn { get => _energySaverOn; private set => Set(ref _energySaverOn, value); }

    private string _glyph = "";
    public string Glyph { get => _glyph; private set => Set(ref _glyph, value); }

    private string _summary = "";
    /// <summary>Ex.: "79% · 3 h 20 min restantes".</summary>
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public void Refresh()
    {
        try
        {
            var battery = PowerManager.BatteryStatus;
            HasBattery = battery != BatteryStatus.NotPresent;
            Percent = PowerManager.RemainingChargePercent;
            IsCharging = battery == BatteryStatus.Charging;
            IsPluggedIn = PowerManager.PowerSupplyStatus != PowerSupplyStatus.NotPresent;
            EnergySaverOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On;

            TimeSpan remaining = PowerManager.RemainingDischargeTime;
            string detail = IsCharging ? "carregando"
                : IsPluggedIn ? "conectado à energia"
                : remaining > TimeSpan.Zero && remaining < TimeSpan.FromDays(2) ? FormatRemaining(remaining)
                : "na bateria";
            Summary = HasBattery ? $"{Percent}% · {detail}" : "";
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a bateria", ex);
        }

        Glyph = BatteryGlyph(Percent, IsCharging || IsPluggedIn, EnergySaverOn);
    }

    private static string FormatRemaining(TimeSpan time) =>
        time.TotalHours >= 1
            ? $"{(int)time.TotalHours} h {time.Minutes:00} min restantes"
            : $"{Math.Max(1, time.Minutes)} min restantes";

    /// <summary>Segoe Fluent Icons: Battery0–10, BatteryCharging0–10 e BatterySaver0–10.</summary>
    private static string BatteryGlyph(int percent, bool charging, bool saver)
    {
        int level = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
        int code = (charging, saver, level) switch
        {
            (true, _, 10) => 0xEA93,
            (true, _, 9) => 0xE83E,
            (true, _, _) => 0xE85A + level,
            (false, true, 10) => 0xEA95,
            (false, true, 9) => 0xEA94,
            (false, true, _) => 0xE863 + level,
            (false, false, 10) => 0xE83F,
            _ => 0xE850 + level,
        };
        return char.ConvertFromUtf32(code);
    }
}
