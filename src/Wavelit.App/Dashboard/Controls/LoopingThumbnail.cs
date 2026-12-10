using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Wavelit.App.Dashboard.Controls;

/// <summary>
/// An overlay thumbnail that moves (round 13): shows <see cref="Still"/>, and while <see cref="Hover"/> or
/// <see cref="AlwaysPlay"/> is set it plays the overlay's loop strip (Assets/Overlays/Loops/&lt;id&gt;.jpg, rendered by
/// tools/headless/render-overlay-loops.mjs: <see cref="Frames"/> frames stacked top to bottom, <see cref="Fps"/> fps).
/// One shared timer runs only while something plays; strips are decoded on first play at the size they're shown and
/// only the few most recent are kept. With Windows' animation effects off it always shows the still.
/// </summary>
public sealed class LoopingThumbnail : FrameworkElement
{
    public const int Frames = 36, Fps = 12;
    private const int KeepStrips = 4;

    public static readonly DependencyProperty StillProperty = DependencyProperty.Register(nameof(Still), typeof(ImageSource),
        typeof(LoopingThumbnail), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LoopIdProperty = DependencyProperty.Register(nameof(LoopId), typeof(string),
        typeof(LoopingThumbnail), new PropertyMetadata(null, (d, _) => ((LoopingThumbnail)d).OnLoopChanged()));
    public static readonly DependencyProperty HoverProperty = DependencyProperty.Register(nameof(Hover), typeof(bool),
        typeof(LoopingThumbnail), new PropertyMetadata(false, (d, _) => ((LoopingThumbnail)d).UpdatePlaying()));
    public static readonly DependencyProperty AlwaysPlayProperty = DependencyProperty.Register(nameof(AlwaysPlay), typeof(bool),
        typeof(LoopingThumbnail), new PropertyMetadata(false, (d, _) => ((LoopingThumbnail)d).UpdatePlaying()));

    /// <summary>The still picture (shown when not playing, and when there is no loop).</summary>
    public ImageSource? Still { get => (ImageSource?)GetValue(StillProperty); set => SetValue(StillProperty, value); }
    /// <summary>The overlay id whose loop strip to play; null or unknown = still only.</summary>
    public string? LoopId { get => (string?)GetValue(LoopIdProperty); set => SetValue(LoopIdProperty, value); }
    /// <summary>Set by the card's template while the mouse is over it or it has keyboard focus.</summary>
    public bool Hover { get => (bool)GetValue(HoverProperty); set => SetValue(HoverProperty, value); }
    /// <summary>Play regardless of the mouse (the overlays that are on now).</summary>
    public bool AlwaysPlay { get => (bool)GetValue(AlwaysPlayProperty); set => SetValue(AlwaysPlayProperty, value); }

    private BitmapSource? _strip;
    private int _start;

    public LoopingThumbnail()
    {
        IsVisibleChanged += (_, _) => UpdatePlaying();
        Unloaded += (_, _) => Stop();
        Loaded += (_, _) => UpdatePlaying();
    }

    // ---------------------------------------------------------------- shared clock

    private static readonly HashSet<LoopingThumbnail> Playing = [];
    private static DispatcherTimer? _timer;
    private static int _tick;
    private static readonly LinkedList<(string Key, BitmapSource Strip)> Recent = new();
    private static readonly HashSet<string> Missing = [];

    private static void OnTick(object? sender, EventArgs e)
    {
        _tick++;
        foreach (var t in Playing) t.InvalidateVisual();
    }

    private bool ShouldPlay => (Hover || AlwaysPlay) && IsVisible && IsLoaded && LoopId is { Length: > 0 }
        && SystemParameters.ClientAreaAnimation;

    private void OnLoopChanged()
    {
        // A layer switched overlay while playing: stop, then start again with the new strip.
        Stop();
        _strip = null;
        UpdatePlaying();
        InvalidateVisual();
    }

    private void UpdatePlaying()
    {
        if (!ShouldPlay) { Stop(); return; }
        if (Playing.Contains(this)) return;
        _strip ??= Strip(LoopId!, DecodeWidth());
        if (_strip is null) return;
        _start = _tick;
        Playing.Add(this);
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / Fps) };
            _timer.Tick += OnTick;
        }
        _timer.Start();
        InvalidateVisual();
    }

    private void Stop()
    {
        if (!Playing.Remove(this)) return;
        if (Playing.Count == 0) _timer?.Stop();
        InvalidateVisual();
    }

    /// <summary>Decode at the size shown (device pixels), so a strip costs a few MB, not 9.</summary>
    private int DecodeWidth()
    {
        double scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        double w = ActualWidth > 0 ? ActualWidth : 216;
        return Math.Clamp((int)Math.Ceiling(w * scale), 32, 320);
    }

    private static BitmapSource? Strip(string id, int width)
    {
        // Built-in ids only: Studio overlays have no loop (custom ids never match a resource).
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z]{2,20}$")) return null;
        string key = id + "@" + width;
        for (var n = Recent.First; n is not null; n = n.Next)
        {
            if (n.Value.Key != key) continue;
            Recent.Remove(n);
            Recent.AddFirst(n);
            return n.Value.Strip;
        }
        if (Missing.Contains(id)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri($"pack://application:,,,/Assets/Overlays/Loops/{id}.jpg");
            image.DecodePixelWidth = width;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            Recent.AddFirst((key, image));
            while (Recent.Count > KeepStrips) Recent.RemoveLast();
            return image;
        }
        catch (Exception ex) when (ex is System.IO.IOException or NotSupportedException or UriFormatException)
        {
            Missing.Add(id);
            return null;
        }
    }

    // ---------------------------------------------------------------- drawing

    protected override void OnRender(DrawingContext dc)
    {
        var box = new Rect(0, 0, ActualWidth, ActualHeight);
        if (box.Width <= 0 || box.Height <= 0) return;
        dc.PushClip(new RectangleGeometry(box));
        if (Playing.Contains(this) && _strip is { } strip)
        {
            int frame = ((_tick - _start) % Frames + Frames) % Frames;
            var brush = new ImageBrush(strip)
            {
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = new Rect(0, (double)frame / Frames, 1, 1.0 / Frames),
                Stretch = Stretch.UniformToFill,
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            dc.DrawRectangle(brush, null, box);
        }
        else if (Still is { } still)
        {
            dc.DrawRectangle(new ImageBrush(still) { Stretch = Stretch.UniformToFill }, null, box);
        }
        dc.Pop();
    }
}
