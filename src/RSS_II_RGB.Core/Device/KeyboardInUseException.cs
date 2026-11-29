namespace RSS_II_RGB.Core.Device;

/// <summary>The keyboard is there, but another program holds it or access to it was refused.</summary>
public sealed class KeyboardInUseException(int errorCode)
    : IOException($"The keyboard was found but could not be opened (error {errorCode}).")
{
    public int ErrorCode { get; } = errorCode;
}
