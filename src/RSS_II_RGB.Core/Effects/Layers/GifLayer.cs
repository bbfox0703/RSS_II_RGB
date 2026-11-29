using RSS_II_RGB.Core.Animation;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Effects.Layers;

/// <summary>
/// Plays a pre-baked <see cref="KbAnim"/> as a base effect, from its first frame: each
/// tick it picks the frame for the time since then (looping) and maps the animation's Cols×Rows
/// grid onto the keyboard by each LED's (Row, Col). Opaque base layer — it fills
/// every masked key; LEDs whose grid cell is out of range stay black.
/// </summary>
public sealed class GifLayer : IStatefulLayer
{
    private readonly KbAnim _anim;
    private TimeSpan? _start;

    public GifLayer(string id, KbAnim anim, KeyMask mask, int zOrder = 0, BlendMode blend = BlendMode.Normal)
    {
        Id = id;
        _anim = anim;
        Mask = mask;
        ZOrder = zOrder;
        Blend = blend;
    }

    public string Id { get; }
    public int ZOrder { get; }
    public BlendMode Blend { get; }
    public KeyMask Mask { get; }
    public bool IsComplete => false;

    public void AdoptState(IEffectLayer previous)
    {
        var other = (GifLayer)previous;
        if (ReferenceEquals(other._anim, _anim))
        {
            _start = other._start;
        }
    }

    public void Render(Span<Rgb> target, in EffectContext ctx)
    {
        _start ??= ctx.Elapsed;
        ReadOnlySpan<Rgb> pixels = _anim.FrameAt(ctx.Elapsed - _start.Value).Pixels;
        int cols = _anim.Cols;
        int rows = _anim.Rows;

        for (int i = 0; i < target.Length; i++)
        {
            ref readonly LedKey key = ref ctx.Layout.ByIndex(i);
            if ((uint)key.Col < (uint)cols && (uint)key.Row < (uint)rows)
            {
                target[i] = pixels[key.Row * cols + key.Col];
            }
        }
    }
}
