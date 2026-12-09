using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotPadBridge.Core.Localization;

/// <summary>A language the interface is written in.</summary>
public enum UiLanguage
{
    English,
    Korean,
}

/// <summary>The user's choice. <see cref="System"/> follows the Windows display language.</summary>
public enum UiLanguageSetting
{
    System,
    English,
    Korean,
}

public static class UiLanguageResolver
{
    /// <summary>
    /// An explicit choice wins. Otherwise Korean when the Windows display language
    /// (<see cref="CultureInfo.CurrentUICulture"/>) is Korean, English for every other language.
    /// </summary>
    public static UiLanguage Resolve(UiLanguageSetting setting, CultureInfo uiCulture) => setting switch
    {
        UiLanguageSetting.English => UiLanguage.English,
        UiLanguageSetting.Korean => UiLanguage.Korean,
        _ => string.Equals(uiCulture.TwoLetterISOLanguageName, "ko", StringComparison.OrdinalIgnoreCase) ? UiLanguage.Korean : UiLanguage.English,
    };
}

/// <summary>
/// Reads the language setting leniently: a value this version does not know (a newer file,
/// a typing mistake) means "follow Windows" instead of making the whole settings file unreadable.
/// </summary>
public sealed class UiLanguageSettingConverter : JsonConverter<UiLanguageSetting>
{
    public override UiLanguageSetting Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return Enum.TryParse(reader.GetString(), ignoreCase: true, out UiLanguageSetting named) && Enum.IsDefined(named)
                    ? named
                    : UiLanguageSetting.System;
            case JsonTokenType.Number:
                return reader.TryGetInt32(out int number) && Enum.IsDefined((UiLanguageSetting)number)
                    ? (UiLanguageSetting)number
                    : UiLanguageSetting.System;
            default:
                reader.Skip(); // object, array, null, true, false
                return UiLanguageSetting.System;
        }
    }

    public override void Write(Utf8JsonWriter writer, UiLanguageSetting value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}
