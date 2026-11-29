using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Effects;

/// <summary>
/// One layer of the render stack. The compositor clears a scratch buffer, calls
/// <see cref="Render"/>, then blends the result into the frame using
/// <see cref="Mask"/> and <see cref="Blend"/>.
///
/// Convention: a <see cref="BlendMode.Normal"/> layer must fill every masked
/// pixel (black is opaque). Reactive overlays should use
/// <see cref="BlendMode.Additive"/> so untouched pixels stay transparent.
/// </summary>
public interface IEffectLayer
{
    string Id { get; }

    /// <summary>Composite order, ascending (lower drawn first).</summary>
    int ZOrder { get; }

    BlendMode Blend { get; }

    KeyMask Mask { get; }

    /// <summary>When true the compositor drops this layer (transient effects that have ended).</summary>
    bool IsComplete { get; }

    /// <summary>Fill <paramref name="target"/> (one pixel per LED of the context's profile, pre-cleared) for this tick.</summary>
    void Render(Span<Rgb> target, in EffectContext ctx);
}

/// <summary>A layer that can be blended with <see cref="BlendMode.Alpha"/>.</summary>
public interface ICoverageLayer : IEffectLayer
{
    /// <summary>Fill <paramref name="coverage"/> (pre-cleared) for the tick just rendered.</summary>
    void RenderCoverage(Span<byte> coverage);
}

/// <summary>
/// A layer whose picture depends on what it drew before. When the stack is rebuilt, the new layer takes over from the
/// one of the same <see cref="IEffectLayer.Id"/> and type, so a change of settings does not restart it.
/// </summary>
public interface IStatefulLayer : IEffectLayer
{
    /// <summary>Called on the engine thread, before the first render.</summary>
    void AdoptState(IEffectLayer previous);
}
