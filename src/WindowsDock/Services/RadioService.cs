using System.Runtime.InteropServices;
using System.Windows.Threading;
using Windows.Devices.Radios;
using WindowsDock.Dock;

namespace WindowsDock.Services;

/// <summary>Liga/desliga Wi-Fi e Bluetooth (Windows.Devices.Radios) e o Modo avião.</summary>
public sealed class RadioService : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private Radio? _wifi;
    private Radio? _bluetooth;

    public RadioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _ = InitializeAsync();
    }

    private bool _wifiAvailable;
    public bool WifiAvailable { get => _wifiAvailable; private set => Set(ref _wifiAvailable, value); }

    private bool _wifiOn;
    public bool WifiOn { get => _wifiOn; private set => Set(ref _wifiOn, value); }

    private bool _bluetoothAvailable;
    public bool BluetoothAvailable { get => _bluetoothAvailable; private set => Set(ref _bluetoothAvailable, value); }

    private bool _bluetoothOn;
    public bool BluetoothOn { get => _bluetoothOn; private set => Set(ref _bluetoothOn, value); }

    private bool _airplaneAvailable;
    public bool AirplaneAvailable { get => _airplaneAvailable; private set => Set(ref _airplaneAvailable, value); }

    private bool _airplaneOn;
    public bool AirplaneOn { get => _airplaneOn; private set => Set(ref _airplaneOn, value); }

    private async Task InitializeAsync()
    {
        try
        {
            var access = await Radio.RequestAccessAsync();
            if (access != RadioAccessStatus.Allowed)
                Log.Info($"Acesso aos rádios: {access}");

            foreach (var radio in await Radio.GetRadiosAsync())
            {
                if (radio.Kind == RadioKind.WiFi && _wifi is null)
                    _wifi = radio;
                else if (radio.Kind == RadioKind.Bluetooth && _bluetooth is null)
                    _bluetooth = radio;
                else
                    continue;
                radio.StateChanged += (_, _) => _dispatcher.BeginInvoke(UpdateStates);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao listar os rádios", ex);
        }

        await _dispatcher.InvokeAsync(UpdateStates);
    }

    /// <summary>Relê o estado de todos os rádios e do Modo avião.</summary>
    public void UpdateStates()
    {
        WifiAvailable = _wifi is not null;
        WifiOn = _wifi?.State == RadioState.On;
        BluetoothAvailable = _bluetooth is not null;
        BluetoothOn = _bluetooth?.State == RadioState.On;

        if (AirplaneMode.TryGet(out bool airplane))
        {
            AirplaneAvailable = true;
            AirplaneOn = airplane;
        }
        else
        {
            AirplaneAvailable = false;
        }
    }

    public Task SetWifiAsync(bool on) => SetRadioAsync(_wifi, on, "Wi-Fi");

    public Task SetBluetoothAsync(bool on) => SetRadioAsync(_bluetooth, on, "Bluetooth");

    private async Task SetRadioAsync(Radio? radio, bool on, string name)
    {
        if (radio is null)
            return;
        try
        {
            var result = await radio.SetStateAsync(on ? RadioState.On : RadioState.Off);
            if (result != RadioAccessStatus.Allowed)
                Log.Info($"O Windows recusou mudar o {name}: {result}");
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao mudar o {name}", ex);
        }
        UpdateStates();
    }

    public void SetAirplane(bool on)
    {
        if (!AirplaneMode.TrySet(on))
            Log.Info("Não foi possível mudar o Modo avião");
        UpdateStates();
        // Os rádios mudam logo depois.
        _dispatcher.BeginInvoke(DispatcherPriority.Background, async () =>
        {
            await Task.Delay(800);
            UpdateStates();
        });
    }

    /// <summary>
    /// Modo avião pela "Radio Management API" do Windows (COM interno usado pelas
    /// Configurações rápidas; não há API pública para isto).
    /// </summary>
    private static class AirplaneMode
    {
        public static bool TryGet(out bool on)
        {
            on = false;
            try
            {
                var manager = (IRadioManager)new RadioManagementApi();
                try
                {
                    if (manager.GetSystemRadioState(out int radiosEnabled, out _, out _) != 0)
                        return false;
                    on = radiosEnabled == 0;
                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(manager);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao ler o Modo avião", ex);
                return false;
            }
        }

        public static bool TrySet(bool on)
        {
            try
            {
                var manager = (IRadioManager)new RadioManagementApi();
                try
                {
                    return manager.SetSystemRadioState(on ? 0 : 1) == 0;
                }
                finally
                {
                    Marshal.ReleaseComObject(manager);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao mudar o Modo avião", ex);
                return false;
            }
        }

        [ComImport, Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6")]
        private class RadioManagementApi
        {
        }

        [ComImport, Guid("db3afbfb-08e6-46c6-aa70-bf9a34c30ab7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IRadioManager
        {
            [PreserveSig] int IsRMSupported(out uint state);
            [PreserveSig] int GetUIRadioInstances([MarshalAs(UnmanagedType.IUnknown)] out object instances);
            [PreserveSig] int GetSystemRadioState(out int radiosEnabled, out int unknown, out int changeReason);
            [PreserveSig] int SetSystemRadioState(int radiosEnabled);
            [PreserveSig] int Refresh();
            [PreserveSig] int OnHardwareSliderChange(int param1, int param2);
        }
    }
}
