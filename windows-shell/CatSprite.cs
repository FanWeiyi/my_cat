using System.IO;
using MyCat.CatAssets;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Cursors = System.Windows.Input.Cursors;
using Rect = System.Windows.Rect;

namespace MyCat.WindowsShell;

internal sealed class CatSprite : FrameworkElement
{
    private const int CacheLimit = 160;
    private readonly Dictionary<string, Task<ImageSource>> _frameCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _cacheOrder = new();
    private static readonly DependencyProperty BlendProperty = DependencyProperty.Register(
        "Blend", typeof(double), typeof(CatSprite),
        new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    private CatFrame? _pose;
    private CatFrame? _previousPose;
    private ImageSource? _previousImage;
    private ImageSource? _frame;
    private bool _mirrorWithFacing;
    private bool _previousMirrored;
    private bool _facingLeft = true;

    public CatSprite()
    {
        Cursor = Cursors.Hand;
        ToolTip = "摸摸小猫";
        Width = 184;
        Height = 168;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
    }

    public string? FrameKey { get; private set; }

    public void Show(CatFrame frame, ImageSource image, bool blend, bool mirrorWithFacing)
    {
        if (blend && _frame is not null)
        {
            _previousPose = _pose;
            _previousImage = _frame;
            _previousMirrored = _mirrorWithFacing && FacingLeft;
            var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(95))
            {
                FillBehavior = FillBehavior.Stop
            };
            BeginAnimation(BlendProperty, animation);
        }
        else
        {
            BeginAnimation(BlendProperty, null);
            _previousImage = null;
            _previousPose = null;
        }

        FrameKey = frame.Key;
        _frame = image;
        _pose = frame;
        _mirrorWithFacing = mirrorWithFacing;
        InvalidateVisual();
    }

    public Task<ImageSource> DecodeAsync(string path)
    {
        if (_frameCache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        if (_cacheOrder.Count >= CacheLimit)
        {
            _frameCache.Remove(_cacheOrder.Dequeue());
        }

        var task = Task.Run(() => LoadFrame(path));
        _frameCache.Add(path, task);
        _cacheOrder.Enqueue(path);
        return task;
    }

    public bool FacingLeft
    {
        get => _facingLeft;
        set
        {
            if (_facingLeft == value) return;
            _facingLeft = value;
            if (_mirrorWithFacing) InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        if (_frame is null || _pose is null) return;

        var blend = (double)GetValue(BlendProperty);
        if (_previousImage is not null && _previousPose is not null && blend < 1)
        {
            drawingContext.PushOpacity(1 - blend);
            DrawPose(drawingContext, _previousImage, _previousPose, _previousMirrored);
            drawingContext.Pop();
            drawingContext.PushOpacity(blend);
            DrawPose(drawingContext, _frame, _pose, _mirrorWithFacing && FacingLeft);
            drawingContext.Pop();
            return;
        }

        DrawPose(drawingContext, _frame, _pose, _mirrorWithFacing && FacingLeft);
    }

    private void DrawPose(DrawingContext context, ImageSource image, CatFrame pose, bool mirrored)
    {
        if (mirrored)
        {
            context.PushTransform(new ScaleTransform(-1, 1, RenderSize.Width / 2, 0));
        }
        context.DrawImage(image, Bounds(pose));
        if (mirrored) context.Pop();
    }

    private Rect Bounds(CatFrame pose)
    {
        var width = RenderSize.Width * pose.Scale;
        var height = RenderSize.Height * pose.Scale;
        var y = pose.GroundY is int ground ? (432 * RenderSize.Height - ground * height) / 512 : 0;
        return new Rect((RenderSize.Width - width) / 2, y, width, height);
    }

    private static ImageSource LoadFrame(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 384;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
