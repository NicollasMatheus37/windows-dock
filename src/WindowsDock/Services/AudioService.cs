using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using WindowsDock.Dock;

namespace WindowsDock.Services;

public sealed class AudioOutput : ObservableObject
{
    public AudioOutput(string id, string name)
    {
        Id = id;
        Name = name;
    }

    public string Id { get; }
    public string Name { get; }

    private bool _isDefault;
    public bool IsDefault { get => _isDefault; set => Set(ref _isDefault, value); }
}

/// <summary>Volume e mudo da saída de áudio padrão, e troca da saída (Core Audio).</summary>
public sealed class AudioService : ObservableObject, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly MMDeviceEnumerator _enumerator;
    private readonly NotificationClient _notifications;
    private MMDevice? _device;
    private bool _refreshPending;

    public AudioService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _enumerator = new MMDeviceEnumerator();
        _notifications = new NotificationClient(this);
        try
        {
            _enumerator.RegisterEndpointNotificationCallback(_notifications);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao registrar notificações de áudio", ex);
        }
        Refresh();
    }

    public ObservableCollection<AudioOutput> Outputs { get; } = new();

    private bool _hasDevice;
    public bool HasDevice { get => _hasDevice; private set => Set(ref _hasDevice, value); }

    private string _deviceName = "";
    public string DeviceName { get => _deviceName; private set => Set(ref _deviceName, value); }

    private double _volume;

    /// <summary>Volume de 0 a 100 (escrever aqui muda o volume do sistema).</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(Math.Round(value), 0, 100);
            if (!Set(ref _volume, value))
                return;
            OnPropertyChanged(nameof(Glyph));
            try
            {
                if (_device is not null)
                {
                    _device.AudioEndpointVolume.MasterVolumeLevelScalar = (float)(value / 100);
                    if (IsMuted && value > 0)
                        IsMuted = false;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao mudar o volume", ex);
            }
        }
    }

    private bool _isMuted;
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (!Set(ref _isMuted, value))
                return;
            OnPropertyChanged(nameof(Glyph));
            try
            {
                if (_device is not null)
                    _device.AudioEndpointVolume.Mute = value;
            }
            catch (Exception ex)
            {
                Log.Error("Falha ao mudar o mudo", ex);
            }
        }
    }

    /// <summary>Ícone do volume (Segoe Fluent Icons).</summary>
    public string Glyph => !HasDevice || IsMuted ? "\uE74F"
        : _volume == 0 ? "\uE992"
        : _volume < 34 ? "\uE993"
        : _volume < 67 ? "\uE994"
        : "\uE995";

    public void ToggleMute() => IsMuted = !IsMuted;

    /// <summary>Torna a saída a padrão do Windows (para todos os papéis).</summary>
    public void SetDefault(AudioOutput output)
    {
        try
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try
            {
                foreach (int role in new[] { 0, 1, 2 }) // console, multimídia, comunicações
                    Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(output.Id, role));
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Falha ao trocar a saída de áudio para {output.Name}", ex);
        }
        Refresh();
    }

    /// <summary>Relê a saída padrão e a lista de saídas.</summary>
    public void Refresh()
    {
        DetachDevice();
        try
        {
            if (_enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            {
                _device = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                _device.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;
                _volume = Math.Round(_device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                _isMuted = _device.AudioEndpointVolume.Mute;
                if (DeviceName != _device.FriendlyName)
                    Log.Info($"Saída de áudio padrão: {_device.FriendlyName}");
                DeviceName = _device.FriendlyName;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler a saída de áudio padrão", ex);
            DetachDevice();
        }

        HasDevice = _device is not null;
        if (!HasDevice)
            DeviceName = "Nenhuma saída de áudio";
        OnPropertyChanged(nameof(Volume));
        OnPropertyChanged(nameof(IsMuted));
        OnPropertyChanged(nameof(Glyph));
        RefreshOutputs();
    }

    private void RefreshOutputs()
    {
        Outputs.Clear();
        try
        {
            string? defaultId = _device?.ID;
            foreach (var device in _enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (device)
                    Outputs.Add(new AudioOutput(device.ID, device.FriendlyName) { IsDefault = device.ID == defaultId });
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao listar as saídas de áudio", ex);
        }
    }

    private void DetachDevice()
    {
        if (_device is null)
            return;
        try
        {
            _device.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
            _device.Dispose();
        }
        catch
        {
            // o dispositivo pode já ter sumido
        }
        _device = null;
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data)
    {
        // Vem de outra thread, inclusive quando nós mesmos mudamos o volume.
        double volume = Math.Round(data.MasterVolume * 100);
        bool muted = data.Muted;
        _dispatcher.BeginInvoke(() =>
        {
            if (Set(ref _volume, volume, nameof(Volume)) | Set(ref _isMuted, muted, nameof(IsMuted)))
                OnPropertyChanged(nameof(Glyph));
        });
    }

    /// <summary>Mudanças de dispositivo vêm em rajadas: relê uma vez só.</summary>
    private void ScheduleRefresh()
    {
        _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_refreshPending)
                return;
            _refreshPending = true;
            _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
            {
                _refreshPending = false;
                Refresh();
            });
        });
    }

    public void Dispose()
    {
        DetachDevice();
        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(_notifications);
        }
        catch
        {
            // encerrando
        }
        _enumerator.Dispose();
    }

    private sealed class NotificationClient : IMMNotificationClient
    {
        private readonly AudioService _owner;

        public NotificationClient(AudioService owner) => _owner = owner;

        public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _owner.ScheduleRefresh();
        public void OnDeviceAdded(string pwstrDeviceId) => _owner.ScheduleRefresh();
        public void OnDeviceRemoved(string deviceId) => _owner.ScheduleRefresh();

        public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
        {
            if (flow == DataFlow.Render)
                _owner.ScheduleRefresh();
        }

        public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
        {
        }
    }

    // ── IPolicyConfig (não documentada; é o que as Configurações do Windows usam) ──

    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
    private class PolicyConfigClient
    {
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr format);
        [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int useDefault, IntPtr format);
        [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int useDefault, IntPtr defaultPeriod, IntPtr minimumPeriod);
        [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr period);
        [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceId, IntPtr mode);
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int fxStore, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int visible);
    }
}
