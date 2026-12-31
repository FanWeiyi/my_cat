using System.Diagnostics;
using System.Windows.Threading;
using MyCat.CatAssets;
using MyCat.CatCore;

namespace MyCat.WindowsShell;

internal sealed class CatAnimationPlayer : IDisposable
{
    private readonly CatAnimationCatalog _catalog;
    private readonly CatSprite _sprite;
    private readonly DispatcherTimer _frameTimer;
    private CatAnimationClip? _clip;
    private CatActionId? _actionId;
    private int _frameIndex;
    private int _request;
    private TimeSpan _deadline;
    private CatAnimationClip? _nextLook;
    private bool _disposed;
    private bool _blendNext;
    private bool _prepareAfterTransition;
    private double _distance;
    private const double DistancePerPose = 5.0;

    public bool Finished { get; private set; }

    public CatAnimationPlayer(CatAnimationCatalog catalog, CatSprite sprite)
    {
        _catalog = catalog;
        _sprite = sprite;
        _frameTimer = new DispatcherTimer(DispatcherPriority.Render);
        _frameTimer.Tick += HandleFrameElapsed;
        _ = PreloadAsync();
    }

    private async Task PreloadAsync()
    {
        CatAnimationClip[] clips =
        [
            _catalog.Get(CatActionId.MouseTrackRight), _catalog.Get(CatActionId.MouseTrackLeft),
            _catalog.Get(CatActionId.MouseTrackUp), _catalog.Get(CatActionId.MouseTrackDown),
            _catalog.Get(CatActionId.MouseNotice), _catalog.Get(CatActionId.PlayReady),
            _catalog.Get(CatActionId.WalkSlow, true), _catalog.Get(CatActionId.WalkSlow, false),
            _catalog.Get(CatActionId.PlayChase, true), _catalog.Get(CatActionId.PlayChase, false)
        ];
        for (var index = 0; index < _catalog.Manifest.FrameCount; index++)
        {
            foreach (var clip in clips)
            {
                if (_disposed) return;
                if (clip.WalkCycle is { } cycle && index >= cycle.Count) continue;
                var frame = clip.Frames[clip.WalkCycle?[index] ?? index];
                try
                {
                    await _sprite.DecodeAsync(frame.Key);
                }
                catch (Exception ex)
                {
                    AppLogger.LogException("AssetPreloadFailed", ex);
                    return;
                }
            }
        }
    }

    private static bool IsLook(CatActionId? action) =>
        action == CatActionId.MouseTrackLeft || action == CatActionId.MouseTrackRight
        || action == CatActionId.MouseTrackUp || action == CatActionId.MouseTrackDown;

    public void PrepareToPlay(CatState? previous)
    {
        var entry = previous switch
        {
            CatState.Rest => CatActionId.WakeStretch,
            CatState.Walk or CatState.WindowAvoid => CatActionId.EdgeStop,
            _ => CatActionId.PlayReady
        };
        Play(entry, blend: true);
        _prepareAfterTransition = entry != CatActionId.PlayReady;
    }

    public void Play(CatActionId actionId, bool blend = false)
    {
        var clip = _catalog.Get(actionId, _sprite.FacingLeft);
        if (IsLook(_actionId) && IsLook(actionId) && _frameIndex > 0 && !Finished)
        {
            // Return through the current pose before looking in the new direction.
            _nextLook = clip == _clip ? null : clip;
            return;
        }

        _prepareAfterTransition = false;
        _blendNext = blend || _actionId == CatActionId.PlayReady;
        _actionId = actionId;
        _clip = clip;
        _nextLook = null;
        _distance = 0;
        _frameIndex = clip.WalkCycle?[0] ?? 0;
        Finished = false;
        _deadline = Stopwatch.GetElapsedTime(0);
        ShowFrame();
    }

    public void AdvanceWalk(double distance)
    {
        if (_clip?.WalkCycle is not { } cycle) return;

        _distance = (_distance + distance) % (cycle.Count * DistancePerPose);
        var index = cycle[(int)(_distance / DistancePerPose)];
        if (index == _frameIndex) return;
        _frameIndex = index;
        ShowFrame();
    }

    public void RefreshFacing()
    {
        if (_actionId is null)
        {
            return;
        }

        var nextClip = _catalog.Get(_actionId.Value, _sprite.FacingLeft);
        if (ReferenceEquals(_clip, nextClip))
        {
            return;
        }

        _clip = nextClip;
        if (_clip.WalkCycle is { } cycle)
        {
            _frameIndex = cycle[(int)(_distance / DistancePerPose) % cycle.Count];
        }
        else if (_frameIndex >= _clip.Frames.Count)
        {
            _frameIndex = 0;
        }

        ShowFrame();
    }

    public void Dispose()
    {
        _disposed = true;
        _request++;
        _frameTimer.Stop();
        _frameTimer.Tick -= HandleFrameElapsed;
    }

    private void HandleFrameElapsed(object? sender, EventArgs e)
    {
        if (_clip is null)
        {
            return;
        }

        if (_nextLook is not null)
        {
            if (_frameIndex <= 1 || _frameIndex >= _clip.Frames.Count - 1)
            {
                _clip = _nextLook;
                _actionId = _clip.ActionId;
                _nextLook = null;
                _frameIndex = 0;
            }
            else
            {
                _frameIndex += _frameIndex < _clip.Frames.Count / 2 ? -1 : 1;
            }
        }
        else if (_frameIndex == _clip.Frames.Count - 1 && !_clip.Loop)
        {
            if (_prepareAfterTransition)
            {
                Play(CatActionId.PlayReady, blend: true);
                return;
            }

            _frameTimer.Stop();
            Finished = true;
            return;
        }
        else
        {
            _frameIndex = (_frameIndex + 1) % _clip.Frames.Count;
        }

        ShowFrame();
    }

    private async void ShowFrame()
    {
        if (_clip is null) return;

        _frameTimer.Stop();
        var request = ++_request;
        var frame = _clip.Frames[_frameIndex];
        try
        {
            var image = await _sprite.DecodeAsync(frame.Key);
            if (request != _request) return;

            // Preparation has one right-facing sequence. Chase already has both directions.
            _sprite.Show(frame, image, _blendNext, mirrorWithFacing: _actionId == CatActionId.PlayReady);
            _blendNext = false;
            if (_clip.WalkCycle is not null) return;

            var now = Stopwatch.GetElapsedTime(0);
            _deadline += frame.Duration;
            // Limit catch-up after a slow decode so each pose remains visible.
            var minimum = now + frame.Duration / 2;
            if (_deadline < minimum) _deadline = minimum;
            _frameTimer.Interval = _deadline - now;
            _frameTimer.Start();
        }
        catch (Exception ex)
        {
            AppLogger.LogException("AssetFrameLoadFailed", ex);
            if (request == _request) Finished = true;
        }
    }
}
