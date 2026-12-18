using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media;
using Windows.Media.Control;

namespace KikiShell.App.Services;

internal enum RepeatMode { Off = 0, Track = 1, List = 2 }

internal sealed record MediaSnapshot(
    string Title, string Artist, ImageSource? Cover, bool IsPlaying,
    TimeSpan Position, TimeSpan Duration, RepeatMode Repeat, bool Shuffle);

/// <summary>
/// Now-playing source built on the public SMTC WinRT API
/// (GlobalSystemMediaTransportControlsSessionManager). Own implementation, no
/// code shared with FluentFlyout. All UI-touching work is marshalled to the
/// main dispatcher; WinRT callbacks arrive on the thread pool.
/// </summary>
internal sealed class MediaService : IDisposable
{
    public static MediaService Instance { get; } = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private DispatcherTimer? _ticker;
    private MediaSnapshot? _last;
    private DateTime _positionAt = DateTime.UtcNow;
    private bool _loading;
    private bool _metadataDirty = true;
    private bool _reloadPending;

    public bool HasSession => _session is not null;
    public MediaSnapshot? Last => _last;

    /// <summary>Raised on the UI thread: snapshot refreshed (frequently, for the live position).</summary>
    public event Action<MediaSnapshot?>? Updated;
    /// <summary>Raised on the UI thread when a new track title appears.</summary>
    public event Action<MediaSnapshot>? TrackStarted;
    public event Action? SessionLost;

    private Task? _startTask;
    private bool _started;

    public void Start() => _startTask ??= StartCore(); // повторный Start/RefreshAsync ждут ту же задачу

    private async Task StartCore()
    {
        _started = true;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => Dispatch(RefreshSession);
            _ticker ??= CreateTicker();
            _ticker.Start();
            await LoadSnapshotAsync();
        }
        catch (Exception ex)
        {
            _started = false;
            Log.Write($"MediaService start failed: {ex.Message}\n");
        }
    }

    public void Dispose()
    {
        _ticker?.Stop();
        DetachSession();
        _manager = null;
        _last = null;
    }

    private static void Dispatch(Action action) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);

    private DispatcherTimer CreateTicker()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            if (_last is not { } snap || !snap.IsPlaying) return;
            var now = DateTime.UtcNow;
            var advanced = snap.Position + (now - _positionAt);
            _positionAt = now;
            if (snap.Duration > TimeSpan.Zero && advanced > snap.Duration) advanced = snap.Duration;
            _last = snap with { Position = advanced };
            Updated?.Invoke(_last);
        };
        return timer;
    }

    /// <summary>Свежий SMTC-снапшот до показа флайаута: без него показывается прошлый трек.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await (_startTask ??= StartCore()); // без этого _manager ещё null
            RefreshSession();
            await LoadSnapshotAsync(); // RefreshSession сам не awaited — грузим явно, один раз
        }
        catch (Exception ex) { Log.Write($"MediaService refresh failed: {ex.Message}\n"); }
    }

    private void RefreshSession()
    {
        var session = _manager?.GetCurrentSession();
        if (!ReferenceEquals(session, _session))
        {
            DetachSession();
            _session = session;
            _metadataDirty = true;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnMetadataChanged;
                _session.TimelinePropertiesChanged += OnSessionChanged;
                _session.PlaybackInfoChanged += OnSessionChanged;
            }
            else SessionLost?.Invoke();
        }
        _ = LoadSnapshotAsync();
    }

    private void DetachSession()
    {
        if (_session is null) return;
        _session.MediaPropertiesChanged -= OnMetadataChanged;
        _session.TimelinePropertiesChanged -= OnSessionChanged;
        _session.PlaybackInfoChanged -= OnSessionChanged;
        _session = null;
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSession session, object args) => Dispatch(() => _ = LoadSnapshotAsync());

    private void OnMetadataChanged(GlobalSystemMediaTransportControlsSession session, object args) => Dispatch(() =>
    {
        if (!ReferenceEquals(session, _session)) return;
        _metadataDirty = true;
        _ = LoadSnapshotAsync();
    });

    private async Task LoadSnapshotAsync()
    {
        if (_loading) { _reloadPending = true; return; }
        var session = _session;
        if (session is null)
        {
            if (_last is not null) { _last = null; Updated?.Invoke(null); }
            return;
        }
        _loading = true;
        try
        {
            var title = _last?.Title ?? "";
            var artist = _last?.Artist ?? "";
            var cover = _last?.Cover;
            if (_metadataDirty)
            {
                _metadataDirty = false;
                title = artist = "";
                cover = null;
                try
                {
                    var props = await session.TryGetMediaPropertiesAsync();
                    title = props.Title ?? "";
                    artist = props.Artist ?? "";
                    cover = await DecodeCoverAsync(props);
                }
                catch { }
            }
            if (!ReferenceEquals(session, _session)) return;

            bool playing = false;
            var repeat = RepeatMode.Off;
            var shuffle = false;
            try
            {
                var info = session.GetPlaybackInfo();
                playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if (info.AutoRepeatMode is { } autoRepeat) repeat = (RepeatMode)(int)autoRepeat;
                shuffle = info.IsShuffleActive ?? false;
            }
            catch { }

            var position = TimeSpan.Zero;
            var duration = TimeSpan.Zero;
            try
            {
                var timeline = session.GetTimelineProperties();
                position = timeline.Position;
                duration = timeline.EndTime;
                _positionAt = DateTime.UtcNow;
            }
            catch { }

            var snapshot = new MediaSnapshot(title, artist, cover, playing, position, duration, repeat, shuffle);
            var previousTitle = _last?.Title;
            var previousArtist = _last?.Artist;
            _last = snapshot;
            Updated?.Invoke(snapshot);
            // A different title on the same session means the next track started.
            if (previousTitle is not null && (previousTitle != snapshot.Title || previousArtist != snapshot.Artist))
                TrackStarted?.Invoke(snapshot);
        }
        finally
        {
            _loading = false;
            if (_reloadPending)
            {
                _reloadPending = false;
                _ = LoadSnapshotAsync();
            }
        }
    }

    private static async Task<ImageSource?> DecodeCoverAsync(GlobalSystemMediaTransportControlsSessionMediaProperties props)
    {
        try
        {
            if (props.Thumbnail is not { } thumbnail) return null;
            using var stream = await thumbnail.OpenReadAsync();
            if (stream.Size is 0 or > 16 * 1024 * 1024) return null;
            var size = (uint)stream.Size;
            using var reader = new global::Windows.Storage.Streams.DataReader(stream);
            if (await reader.LoadAsync(size) != size) return null;
            var bytes = new byte[size];
            reader.ReadBytes(bytes);
            return await Task.Run<ImageSource>(() =>
            {
                using var memory = new MemoryStream(bytes, writable: false);
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 192;
                image.StreamSource = memory;
                image.EndInit();
                image.Freeze();
                return image;
            });
        }
        catch { return null; }
    }

    // --- Transport controls -------------------------------------------------

    private GlobalSystemMediaTransportControlsSession? SessionForControl()
    {
        var session = _session;
        if (session is null) return null;
        try
        {
            var controls = session.GetPlaybackInfo().Controls;
            return controls.IsPlayEnabled || controls.IsPauseEnabled || controls.IsNextEnabled || controls.IsPreviousEnabled ? session : null;
        }
        catch { return null; } // сессия могла отвалиться между событием и вызовом
    }

    public async Task TogglePlayPauseAsync()
    {
        if (SessionForControl() is not { } session) return;
        try { await session.TryTogglePlayPauseAsync(); } catch { }
    }

    public async Task NextAsync()
    {
        if (_session is not { } session) return;
        try { await session.TrySkipNextAsync(); } catch { }
    }

    public async Task PreviousAsync()
    {
        if (_session is not { } session) return;
        try { await session.TrySkipPreviousAsync(); } catch { }
    }

    public async Task CycleRepeatAsync()
    {
        if (_session is not { } session) return;
        try
        {
            var next = (_last?.Repeat ?? RepeatMode.Off) switch
            {
                RepeatMode.Off => MediaPlaybackAutoRepeatMode.Track,
                RepeatMode.Track => MediaPlaybackAutoRepeatMode.List,
                _ => MediaPlaybackAutoRepeatMode.None,
            };
            await session.TryChangeAutoRepeatModeAsync(next);
        }
        catch { }
    }

    public async Task ToggleShuffleAsync()
    {
        if (_session is not { } session) return;
        try { await session.TryChangeShuffleActiveAsync(!(_last?.Shuffle ?? false)); } catch { }
    }
}
