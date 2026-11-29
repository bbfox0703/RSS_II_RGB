using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Effects;

/// <summary>A physical key press, stamped with the engine-elapsed time it occurred.</summary>
public readonly record struct KeyHit(int KeyIndex, TimeSpan When);

/// <summary>How a layer's output combines with the pixels beneath it.</summary>
public enum BlendMode
{
    /// <summary>Replace (top wins). Use for opaque base layers that fill every masked pixel.</summary>
    Normal,

    /// <summary>Saturating add. Use for reactive overlays so unlit pixels (black) are no-ops.</summary>
    Additive,

    /// <summary>Channel-wise multiply.</summary>
    Multiply,

    /// <summary>Channel-wise maximum.</summary>
    Max,

    /// <summary>
    /// Opaque where lit, transparent where black: a non-black source pixel replaces
    /// the destination (so it shows clearly over any base), while a pure-black source
    /// pixel is a no-op (the layer below shows through). Use for overlays that must
    /// stay legible on top of bright effects (audio bars / spectrum).
    /// </summary>
    Over,

    /// <summary>
    /// Mix by the coverage an <see cref="ICoverageLayer"/> reports per key: 0 shows the layer below, 255 the source.
    /// Use for overlays that fade in and out.
    /// </summary>
    Alpha,
}

/// <summary>
/// Per-tick inputs handed to every layer. A ref struct so <see cref="NewHits"/>
/// can be a span — layers that need history must copy what they want, not store
/// the context.
/// </summary>
public readonly ref struct EffectContext
{
    public TimeSpan Elapsed { get; }
    public TimeSpan Delta { get; }
    public ReadOnlySpan<KeyHit> NewHits { get; }

    /// <summary>The connected keyboard's layout (geometry + key map) for this frame.</summary>
    public KeyboardProfile Layout { get; }

    public EffectContext(TimeSpan elapsed, TimeSpan delta, ReadOnlySpan<KeyHit> newHits)
        : this(elapsed, delta, newHits, ScopeIILayout.Profile)
    {
    }

    public EffectContext(TimeSpan elapsed, TimeSpan delta, ReadOnlySpan<KeyHit> newHits, KeyboardProfile layout)
    {
        Elapsed = elapsed;
        Delta = delta;
        NewHits = newHits;
        Layout = layout;
    }
}

/// <summary>
/// The set of LED indices a layer applies to. <see cref="All"/> is allocation-free.
/// This is what lets one layered model express both "global effect" and
/// "different effects on different key groups".
/// </summary>
public readonly struct KeyMask
{
    private readonly bool[]? _included; // null => every key

    private KeyMask(bool[]? included) => _included = included;

    public static KeyMask All => new(null);

    /// <summary>An index no keyboard can have is ignored.</summary>
    public static KeyMask FromIndices(ReadOnlySpan<int> indices)
    {
        // Self-size to the highest index so the mask is device-independent: the
        // compositor only queries Contains(i) for i < frame length anyway.
        int max = -1;
        foreach (int i in indices)
        {
            if (i > max && i < CoreConstants.MaxLedCount)
            {
                max = i;
            }
        }

        var arr = new bool[max + 1];
        foreach (int i in indices)
        {
            if ((uint)i < (uint)arr.Length)
            {
                arr[i] = true;
            }
        }
        return new KeyMask(arr);
    }

    public bool Contains(int index)
        => _included is null || ((uint)index < (uint)_included.Length && _included[index]);
}
