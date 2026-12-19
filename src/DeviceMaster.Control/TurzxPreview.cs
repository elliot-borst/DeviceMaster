using DeviceMaster.Lcd.Skia;

namespace DeviceMaster.Control;

/// <summary>What a Turzx preview shows (#213).</summary>
public enum TurzxPreviewState
{
    /// <summary>Nothing to show: no screen, DeviceMaster leaves it alone, or it is reconnecting.</summary>
    None,

    /// <summary>The screen is dark (Off, Black, or blackout).</summary>
    Off,

    /// <summary>A picture: the last frame the panel was sent.</summary>
    Frame,
}

/// <summary>
/// The last frame each Turzx screen was actually sent, kept for the fleet Screens page's live preview
/// (#213, <c>GET /api/v1/turzx/frame</c>). The screen loops hand over the frame they just pushed (a
/// reference, no copy, no extra rendering); it is turned into an upright landscape JPEG only when a
/// preview is asked for, and that JPEG is reused for <see cref="CacheMs"/> so viewers can't make the
/// agent re-encode on every request. Thread-safe.
/// </summary>
public sealed class TurzxPreview
{
    /// <summary>How long one encoded preview is served before a newer frame replaces it.</summary>
    public const int CacheMs = 3_000;

    private enum Kind
    {
        None,
        Off,
        Landscape, // an encoded landscape image (JPEG passes through; PNG is re-encoded)
        Portrait,  // an encoded native portrait JPEG (the V1.x USB panel)
        Native,    // the native portrait BGRA buffer (the serial panel on Linux)
    }

    private readonly object _gate = new();
    private readonly Func<long> _now;
    private Kind _kind;
    private byte[]? _frame;
    private bool _flip;
    private long _version;
    private byte[]? _encoded;
    private long _encodedVersion = -1;
    private long _encodedAt;

    public TurzxPreview(Func<long>? now = null) => _now = now ?? (() => Environment.TickCount64);

    /// <summary>An encoded upright 1920×480 image (JPEG or PNG) was pushed.</summary>
    public void Landscape(byte[] image) => Set(Kind.Landscape, image, false);

    /// <summary>A native 480×1920 portrait JPEG was pushed (the V1.x USB panel).</summary>
    public void Portrait(byte[] jpeg, bool flip) => Set(Kind.Portrait, jpeg, flip);

    /// <summary>A native 480×1920 portrait BGRA frame was pushed (the serial panel).</summary>
    public void Native(byte[] bgra, bool flip) => Set(Kind.Native, bgra, flip);

    /// <summary>The screen was turned dark.</summary>
    public void Off() => Set(Kind.Off, null, false);

    /// <summary>Nothing to show any more (left alone, disconnected).</summary>
    public void Clear() => Set(Kind.None, null, false);

    private void Set(Kind kind, byte[]? frame, bool flip)
    {
        lock (_gate)
        {
            if (kind == _kind && ReferenceEquals(frame, _frame) && flip == _flip)
            {
                return; // the same frame again (an Off refresh): nothing new
            }

            _kind = kind;
            _frame = frame;
            _flip = flip;
            _version++;
            if (kind is Kind.None or Kind.Off)
            {
                _encoded = null; // a dark screen never shows an older picture again
                _encodedVersion = -1;
            }
        }
    }

    /// <summary>What to show now: a JPEG for <see cref="TurzxPreviewState.Frame"/>, else null.</summary>
    public (TurzxPreviewState State, byte[]? Jpeg) Read()
    {
        Kind kind;
        byte[]? frame;
        bool flip;
        long version;
        lock (_gate)
        {
            if (_kind is Kind.None or Kind.Off)
            {
                return (_kind == Kind.Off ? TurzxPreviewState.Off : TurzxPreviewState.None, null);
            }

            if (_kind == Kind.Landscape && IsJpeg(_frame!))
            {
                return (TurzxPreviewState.Frame, _frame); // already a JPEG: the newest frame costs nothing to serve
            }

            var now = _now();
            if (_encoded is not null && (_encodedVersion == _version || now - _encodedAt < CacheMs))
            {
                return (TurzxPreviewState.Frame, _encoded);
            }

            (kind, frame, flip, version) = (_kind, _frame!, _flip, _version);
        }

        // encode outside the lock: the screen loop must never wait on a preview
        var jpeg = kind switch
        {
            Kind.Landscape when IsJpeg(frame) => frame,
            Kind.Landscape => TurzxPreviewImage.ToLandscapeJpeg(frame, portrait: false, flip),
            Kind.Portrait => TurzxPreviewImage.ToLandscapeJpeg(frame, portrait: true, flip),
            _ => TurzxPreviewImage.NativeBgraToLandscapeJpeg(frame, flip),
        };
        if (jpeg is null)
        {
            return (TurzxPreviewState.None, null);
        }

        lock (_gate)
        {
            if (version >= _encodedVersion && _kind is not (Kind.None or Kind.Off))
            {
                _encoded = jpeg;
                _encodedVersion = version;
                _encodedAt = _now();
            }
        }

        return (TurzxPreviewState.Frame, jpeg);
    }

    private static bool IsJpeg(byte[] data) => data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8;
}
