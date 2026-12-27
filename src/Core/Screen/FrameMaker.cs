using DeskFerry.Core.Session;

namespace DeskFerry.Core.Screen;

/// <summary>
/// Turns pictures of one monitor into frames: images for small changes, video for what moves a lot,
/// and a sharper image once a place is still. Used by one thread.
/// </summary>
public sealed class FrameMaker(int width, int height, IPictureCodec images, IVideoCodec? video) : IDisposable
{
    private const int EncoderFramesPerSecond = 30;
    private const long FullHd = 1920 * 1080;
    private static readonly TimeSpan Still = TimeSpan.FromMilliseconds(400);

    private readonly VideoArea _area = new(width, height);
    private readonly TileSet _all = new(width, height, _ => true);
    private readonly Dictionary<int, (int Quality, TimeSpan ChangedAt)> _sent = [];
    private IVideoEncoder? _encoder;
    private ScreenRect _encoded;
    private bool _isVideoBroken;

    public bool IsVideo => _encoder is not null;

    /// <param name="before">The picture of the last call, or null for the first one. The same object as <paramref name="now"/> means: nothing changed.</param>
    /// <param name="stillPixels">How much may be sent again in better quality, if nothing else is to do.</param>
    /// <returns>Null if there is nothing to send.</returns>
    public EncodedFrame? Make(byte monitor, Picture now, Picture? before, FrameSettings settings, TimeSpan time, int stillPixels)
    {
        var changed = before is null ? _all : ReferenceEquals(before, now) ? _all.Where(_ => false) : TileSet.Changed(before, now);
        foreach (var i in changed.Indexes())
            _sent[i] = (settings.Image, time);

        var parts = new List<FrameRegion>();
        var area = video is null || _isVideoBroken || settings.VideoBits == 0 || before is null ? null : _area.Update(changed, time);
        if (area is { } moving && EncodeVideo(now, moving, changed, settings, time, parts))
            changed = changed.Where(i => !moving.Contains(changed.RectOf(i)));
        else
            CloseVideo();

        AddImages(now, changed, settings.Image, parts);
        if (parts.Count == 0 && stillPixels > 0)
        {
            var left = stillPixels;
            var better = _all.Where(i => _sent[i].Quality < settings.Still && time - _sent[i].ChangedAt >= Still
                && !(IsVideo && _encoded.Contains(_all.RectOf(i))) && (left -= (int)_all.RectOf(i).Pixels) > -4096);
            foreach (var i in better.Indexes())
                _sent[i] = (settings.Still, _sent[i].ChangedAt);
            AddImages(now, better, settings.Still, parts);
        }

        return parts.Count == 0 ? null : new EncodedFrame(monitor, width, height, parts);
    }

    public void Dispose() => CloseVideo();

    private void AddImages(Picture picture, TileSet tiles, int quality, List<FrameRegion> parts)
    {
        foreach (var rect in tiles.Rectangles())
            parts.Add(new FrameRegion(rect, PartKind.Image, images.Encode(picture, rect, quality)));
    }

    private bool EncodeVideo(Picture picture, ScreenRect area, TileSet changed, FrameSettings settings, TimeSpan time, List<FrameRegion> parts)
    {
        // The encoder counts on 30 pictures a second. With fewer, each of them may be bigger.
        var share = Math.Clamp((double)area.Pixels / FullHd, 0.2, 2);
        var bits = (int)(settings.VideoBits * share * EncoderFramesPerSecond / settings.FramesPerSecond);
        try
        {
            var isStart = _encoder is null || _encoded != area;
            if (isStart)
            {
                CloseVideo();
                _encoder = video!.OpenEncoder(area.Width, area.Height, bits);
                _encoded = area;
            }
            else if (!changed.Indexes().Any(i => area.Contains(changed.RectOf(i))))
            {
                return true;
            }

            _encoder!.BitsPerSecond = bits;
            parts.Add(new FrameRegion(area, isStart ? PartKind.VideoStart : PartKind.Video, _encoder.Encode(Nv12.FromPicture(picture, area), time)));
            foreach (var i in _all.Indexes().Where(i => area.Contains(_all.RectOf(i))))
                _sent[i] = (0, _sent[i].ChangedAt);
            return true;
        }
        catch (NotSupportedException)
        {
            _isVideoBroken = true; // images work everywhere
            return false;
        }
    }

    private void CloseVideo()
    {
        _encoder?.Dispose();
        _encoder = null;
    }
}
