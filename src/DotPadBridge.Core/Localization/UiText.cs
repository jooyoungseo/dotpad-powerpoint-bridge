using System.Globalization;

namespace DotPadBridge.Core.Localization;

/// <summary>
/// The interface texts in English and Korean (UiText.English.cs, UiText.Korean.cs).
/// Templates use <c>{0}</c>, <c>{1}</c>… placeholders. Rendering never throws: a wrong
/// argument count still gives readable text.
/// </summary>
public static partial class UiText
{
    public static IReadOnlyDictionary<TextId, string> Table(UiLanguage language) =>
        language == UiLanguage.Korean ? s_korean : s_english;

    /// <summary>The text (or template) of <paramref name="id"/>; English if a language lacks it.</summary>
    public static string Get(TextId id, UiLanguage language) =>
        Table(language).TryGetValue(id, out string? text) ? text
        : s_english.TryGetValue(id, out text) ? text
        : id.ToString();

    /// <summary>The text of <paramref name="id"/> with its placeholders filled in.</summary>
    public static string Format(TextId id, UiLanguage language, params object?[] args)
    {
        string template = Get(id, language);
        if (args is null || args.Length == 0)
        {
            return template;
        }

        var rendered = new object[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            rendered[i] = Argument(args[i], language);
        }

        try
        {
            return string.Format(CultureInfo.InvariantCulture, template, rendered);
        }
        catch (FormatException)
        {
            // Fewer arguments than placeholders: show what there is rather than fail.
            return template + " " + string.Join(" ", rendered);
        }
    }

    public static string Render(UiMessage message, UiLanguage language) => Format(message.Id, language, [.. message.Args]);

    private static string Argument(object? value, UiLanguage language) => value switch
    {
        null => string.Empty,
        string text => text,
        UiMessage message => Render(message, language),
        IUiFormattable formattable => formattable.Format(language),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>
    /// A label without its access-key marker, for accessible names:
    /// <c>열린 발표(_P)</c> → <c>열린 발표</c>, <c>Sa_ve and close</c> → <c>Save and close</c>.
    /// </summary>
    public static string Plain(string label, char marker = '_')
    {
        int at = label.IndexOf(marker);
        if (at < 0 || at + 1 >= label.Length)
        {
            return label;
        }

        // Appended form "(_X)": drop the whole group and the space before it.
        if (at > 0 && label[at - 1] == '(' && at + 2 < label.Length && label[at + 2] == ')')
        {
            return label[..(at - 1)].TrimEnd() + label[(at + 3)..];
        }

        return label.Remove(at, 1);
    }
}
