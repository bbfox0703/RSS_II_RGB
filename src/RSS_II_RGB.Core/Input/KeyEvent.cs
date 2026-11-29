namespace RSS_II_RGB.Core.Input;

/// <summary>
/// A physical key transition observed by the platform keyboard hook.
/// <see cref="KeyIndex"/> is the render index (see ScopeIILayout), or -1 if the
/// pressed key has no LED. <see cref="TimestampMs"/> is the system's tick count, good for intervals between key events.
/// </summary>
public readonly record struct KeyEvent(int KeyIndex, bool IsDown, long TimestampMs);
