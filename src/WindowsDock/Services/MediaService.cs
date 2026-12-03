using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;
using WindowsDock.Dock;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using SessionManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace WindowsDock.Services;

/// <summary>
/// Mídia tocando agora, pelos controles de transporte de mídia do Windows (os mesmos do
/// pop-up de volume): Spotify, navegadores, Media Player etc.
/// </summary>
public sealed class MediaService : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private SessionManager? _manager;
    private Session? _session;
    private int _propertiesVersion;

    public MediaService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _ = InitializeAsync();
    }

    private bool _hasMedia;
    public bool HasMedia { get => _hasMedia; private set => Set(ref _hasMedia, value); }

    private string _title = "";
    public string Title { get => _title; private set => Set(ref _title, value); }

    private string _artist = "";
    public string Artist { get => _artist; private set => Set(ref _artist, value); }

    private ImageSource? _thumbnail;
    public ImageSource? Thumbnail { get => _thumbnail; private set => Set(ref _thumbnail, value); }

    private bool _isPlaying;
    public bool IsPlaying { get => _isPlaying; private set { if (Set(ref _isPlaying, value)) OnPropertyChanged(nameof(PlayPauseGlyph)); } }

    public string PlayPauseGlyph => IsPlaying ? "\uE769" : "\uE768";

    private bool _canPrevious;
    public bool CanPrevious { get => _canPrevious; private set => Set(ref _canPrevious, value); }

    private bool _canNext;
    public bool CanNext { get => _canNext; private set => Set(ref _canNext, value); }

    private bool _canPlayPause;
    public bool CanPlayPause { get => _canPlayPause; private set => Set(ref _canPlayPause, value); }

    private string? _sourceAppId;
    /// <summary>AppUserModelID (ou nome do executável) do app que toca a mídia.</summary>
    public string? SourceAppId { get => _sourceAppId; private set => Set(ref _sourceAppId, value); }

    private async Task InitializeAsync()
    {
        try
        {
            _manager = await SessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => _dispatcher.BeginInvoke(SelectSession);
            _manager.SessionsChanged += (_, _) => _dispatcher.BeginInvoke(SelectSession);
            await _dispatcher.InvokeAsync(SelectSession);
        }
        catch (Exception ex)
        {
            Log.Error("Controles de mídia do Windows indisponíveis", ex);
        }
    }

    /// <summary>A sessão "atual" do Windows; se não houver, a primeira tocando.</summary>
    private void SelectSession()
    {
        Session? session = null;
        try
        {
            session = _manager?.GetCurrentSession();
            if (session is null)
            {
                var sessions = _manager?.GetSessions() ?? (IReadOnlyList<Session>)Array.Empty<Session>();
                session = sessions.FirstOrDefault(s =>
                              s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                          ?? sessions.FirstOrDefault();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler as sessões de mídia", ex);
        }

        if (_session is not null && session is not null && _session.SourceAppUserModelId == session.SourceAppUserModelId)
            return;

        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            _session.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
        }

        _session = session;
        if (_session is null)
        {
            HasMedia = false;
            SourceAppId = null;
            return;
        }

        _session.MediaPropertiesChanged += Session_MediaPropertiesChanged;
        _session.PlaybackInfoChanged += Session_PlaybackInfoChanged;
        SourceAppId = _session.SourceAppUserModelId;
        UpdatePlayback();
        _ = UpdatePropertiesAsync();
    }

    private void Session_MediaPropertiesChanged(Session sender, MediaPropertiesChangedEventArgs args) =>
        _dispatcher.BeginInvoke(() => _ = UpdatePropertiesAsync());

    private void Session_PlaybackInfoChanged(Session sender, PlaybackInfoChangedEventArgs args) =>
        _dispatcher.BeginInvoke(UpdatePlayback);

    private void UpdatePlayback()
    {
        try
        {
            var info = _session?.GetPlaybackInfo();
            IsPlaying = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            CanPrevious = info?.Controls.IsPreviousEnabled == true;
            CanNext = info?.Controls.IsNextEnabled == true;
            CanPlayPause = info?.Controls.IsPlayPauseToggleEnabled == true || info?.Controls.IsPlayEnabled == true ||
                           info?.Controls.IsPauseEnabled == true;
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao ler o estado da mídia", ex);
        }
    }

    private async Task UpdatePropertiesAsync()
    {
        var session = _session;
        if (session is null)
            return;

        int version = ++_propertiesVersion;
        try
        {
            var properties = await session.TryGetMediaPropertiesAsync();
            if (version != _propertiesVersion)
                return; // chegou uma atualização mais nova

            Title = properties?.Title ?? "";
            Artist = properties?.Artist is { Length: > 0 } artist ? artist : properties?.AlbumArtist ?? "";
            HasMedia = Title.Length > 0;

            ImageSource? thumbnail = null;
            if (properties?.Thumbnail is { } reference)
            {
                using var stream = await reference.OpenReadAsync();
                using var source = stream.AsStreamForRead();
                var memory = new MemoryStream();
                await source.CopyToAsync(memory);
                memory.Position = 0;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 96;
                bitmap.StreamSource = memory;
                bitmap.EndInit();
                bitmap.Freeze();
                thumbnail = bitmap;
            }

            if (version == _propertiesVersion)
                Thumbnail = thumbnail;
        }
        catch (Exception ex)
        {
            // Alguns apps ainda não têm propriedades logo após trocar de faixa.
            Log.Error("Falha ao ler as informações da mídia", ex);
        }
    }

    public async void PlayPause() => await RunAsync(s => s.TryTogglePlayPauseAsync().AsTask());

    public async void Previous() => await RunAsync(s => s.TrySkipPreviousAsync().AsTask());

    public async void Next() => await RunAsync(s => s.TrySkipNextAsync().AsTask());

    private async Task RunAsync(Func<Session, Task<bool>> command)
    {
        if (_session is not { } session)
            return;
        try
        {
            await command(session);
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao controlar a mídia", ex);
        }
    }
}
