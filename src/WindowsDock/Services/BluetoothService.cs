using System.Collections.ObjectModel;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using WindowsDock.Dock;

namespace WindowsDock.Services;

public sealed class BluetoothDeviceItem
{
    public BluetoothDeviceItem(string name, bool isConnected)
    {
        Name = name;
        IsConnected = isConnected;
    }

    public string Name { get; }
    public bool IsConnected { get; }
    public string Status => IsConnected ? "Conectado" : "Pareado";
}

/// <summary>Dispositivos Bluetooth pareados e se estão conectados.</summary>
public sealed class BluetoothService : ObservableObject
{
    private const string IsConnectedProperty = "System.Devices.Aep.IsConnected";
    private bool _loading;

    public ObservableCollection<BluetoothDeviceItem> Devices { get; } = new();

    private string? _message;
    public string? Message { get => _message; private set => Set(ref _message, value); }

    public async Task RefreshAsync()
    {
        if (_loading)
            return;
        _loading = true;
        try
        {
            var found = new Dictionary<string, BluetoothDeviceItem>(StringComparer.OrdinalIgnoreCase);
            foreach (string selector in new[]
                     {
                         BluetoothDevice.GetDeviceSelectorFromPairingState(true),
                         BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                     })
            {
                var devices = await DeviceInformation.FindAllAsync(selector, new[] { IsConnectedProperty },
                    DeviceInformationKind.AssociationEndpoint);
                foreach (var device in devices)
                {
                    if (string.IsNullOrWhiteSpace(device.Name))
                        continue;
                    bool connected = device.Properties.TryGetValue(IsConnectedProperty, out object? value) && value is true;
                    // O mesmo aparelho pode aparecer como clássico e como LE.
                    if (!found.TryGetValue(device.Name, out var existing) || (connected && !existing.IsConnected))
                        found[device.Name] = new BluetoothDeviceItem(device.Name, connected);
                }
            }

            Devices.Clear();
            foreach (var device in found.Values.OrderByDescending(d => d.IsConnected).ThenBy(d => d.Name))
                Devices.Add(device);
            Message = Devices.Count == 0 ? "Nenhum dispositivo pareado." : null;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao listar dispositivos Bluetooth", ex);
            Message = "Não foi possível listar os dispositivos.";
        }
        finally
        {
            _loading = false;
        }
    }
}
