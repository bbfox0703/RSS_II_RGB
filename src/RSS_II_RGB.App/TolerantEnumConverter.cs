using System.Text.Json;
using System.Text.Json.Serialization;

namespace RSS_II_RGB.App;

/// <summary>
/// Reads an enum by name and yields the fallback for anything else, so one unknown value (a file written by a newer
/// version, say) does not make the whole file unreadable. Writes the name.
/// </summary>
internal class TolerantEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private readonly T _fallback;

    public TolerantEnumConverter() : this(default)
    {
    }

    protected TolerantEnumConverter(T fallback) => _fallback = fallback;

    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return Enum.TryParse(reader.GetString(), ignoreCase: true, out T value) && Enum.IsDefined(value)
                ? value
                : _fallback;
        }
        reader.Skip();
        return _fallback;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

internal sealed class BaseEffectConverter() : TolerantEnumConverter<EffectChoice>(EffectChoice.Rainbow);

internal sealed class ZoneEffectConverter() : TolerantEnumConverter<EffectChoice>(EffectChoice.Solid);
