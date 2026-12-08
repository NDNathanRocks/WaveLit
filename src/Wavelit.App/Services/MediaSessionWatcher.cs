using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging;
using Windows.Media.Control;

namespace Wavelit.App.Services;

/// <summary>What's playing, for the now-playing widget. Art is a small JPEG data: URI (never a remote URL).</summary>
public sealed record NowPlaying(string Title, string Artist, bool Playing, string? Art);

/// <summary>
/// Follows Windows' current media session (Spotify, browsers, Apple Music, Windows Media Player...) through the
/// documented System Media Transport Controls API, and sends play/pause/next/previous to it. Runs only while a
/// now-playing widget is shown; reads nothing but the title, artist, play state and cover art Windows already shows
/// in its own media flyout.
/// </summary>
public sealed class MediaSessionWatcher(ILogger<MediaSessionWatcher> logger) : IDisposable
{
    private const int ArtSize = 128;
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _artKey;
    private string? _art;
    private bool _running;

    /// <summary>Raised (on a worker thread) with the new state, or null when nothing is playing.</summary>
    public event EventHandler<NowPlaying?>? Changed;

    public async Task StartAsync()
    {
        if (_running) return;
        _running = true;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += OnSessionChanged;
            Attach(_manager.GetCurrentSession());
            await PublishAsync();
        }
        catch (Exception ex)
        {
            // Not available (e.g. a stripped-down Windows): the widget just says nothing is playing.
            logger.LogWarning("Media session unavailable: {Error}", ex.Message);
            Changed?.Invoke(this, null);
        }
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        Attach(null);
        if (_manager is not null) _manager.CurrentSessionChanged -= OnSessionChanged;
        _manager = null;
    }

    public async Task CommandAsync(string action)
    {
        var s = _session;
        if (s is null) return;
        try
        {
            _ = action switch
            {
                "playpause" => await s.TryTogglePlayPauseAsync(),
                "next" => await s.TrySkipNextAsync(),
                "prev" => await s.TrySkipPreviousAsync(),
                _ => false,
            };
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Media command {Action} failed", action);
        }
    }

    private void OnSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        Attach(sender.GetCurrentSession());
        _ = PublishAsync();
    }

    private void Attach(GlobalSystemMediaTransportControlsSession? session)
    {
        if (_session is not null)
        {
            _session.MediaPropertiesChanged -= OnPropertiesChanged;
            _session.PlaybackInfoChanged -= OnPlaybackChanged;
        }
        _session = session;
        if (_session is not null)
        {
            _session.MediaPropertiesChanged += OnPropertiesChanged;
            _session.PlaybackInfoChanged += OnPlaybackChanged;
        }
    }

    private void OnPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args) => _ = PublishAsync();
    private void OnPlaybackChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => _ = PublishAsync();

    private async Task PublishAsync()
    {
        if (!_running) return;
        await _gate.WaitAsync();
        try
        {
            var s = _session;
            if (s is null) { Changed?.Invoke(this, null); return; }
            var props = await s.TryGetMediaPropertiesAsync();
            var info = s.GetPlaybackInfo();
            string title = props?.Title ?? "";
            string artist = props?.Artist is { Length: > 0 } a ? a : props?.AlbumArtist ?? "";
            if (title.Length == 0) { Changed?.Invoke(this, null); return; }
            string key = title + "\u0001" + artist;
            if (key != _artKey)
            {
                _artKey = key;
                _art = props?.Thumbnail is { } thumb ? await ArtAsync(thumb) : null;
            }
            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            Changed?.Invoke(this, new NowPlaying(Trim(title), Trim(artist), playing, _art));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Reading the media session failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Trim(string s) => s.Length > 120 ? s[..120] : s;

    /// <summary>The cover art scaled to 128 px and re-encoded as JPEG (whatever the app supplied, it can't reach the page as-is).</summary>
    private async Task<string?> ArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream.Size is 0 or > 8 * 1024 * 1024) return null;
            using var net = stream.AsStreamForRead();
            using var copy = new MemoryStream();
            await net.CopyToAsync(copy);
            copy.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = ArtSize;
            bmp.StreamSource = copy;
            bmp.EndInit();
            bmp.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var output = new MemoryStream();
            encoder.Save(output);
            return "data:image/jpeg;base64," + Convert.ToBase64String(output.ToArray());
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Cover art unreadable");
            return null;
        }
    }

    public void Dispose()
    {
        Stop();
        _gate.Dispose();
    }
}
