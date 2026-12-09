using System.Globalization;
using System.Reflection;

namespace DotPadBridge.Core.Localization;

/// <summary>
/// A text the user will read, kept as a key plus arguments instead of a finished sentence.
/// It is rendered where it is shown, in the language of that moment, so a notice or an error
/// made before a language switch reads in the new language afterwards. Logs print it in
/// English (<see cref="ToString"/>) whatever the interface language is.
/// <para>
/// An argument may be a string, a number, another <see cref="UiMessage"/> (rendered in the same
/// language) or an <see cref="IUiFormattable"/> (a duration, a count, a clock time).
/// </para>
/// </summary>
public sealed class UiMessage : IEquatable<UiMessage>
{
    private readonly object?[] _args;

    public UiMessage(TextId id, params object?[] args)
    {
        Id = id;
        _args = args ?? [];
    }

    public TextId Id { get; }

    public IReadOnlyList<object?> Args => _args;

    public string Render(UiLanguage language) => UiText.Render(this, language);

    /// <summary>English, for logs and debuggers.</summary>
    public override string ToString() => Render(UiLanguage.English);

    /// <summary>
    /// The message of an error: its own <see cref="UiMessage"/> when it carries one
    /// (<see cref="ILocalizedError"/>), otherwise the exception text as it is (operating-system
    /// and runtime messages come in their own language).
    /// </summary>
    public static UiMessage FromException(Exception exception)
    {
        Exception ex = exception;
        while (ex is AggregateException { InnerExceptions.Count: 1 } or TargetInvocationException && ex.InnerException is { } inner)
        {
            ex = inner;
        }

        return ex is ILocalizedError localized ? localized.UiMessage : new UiMessage(TextId.RawText, ex.Message);
    }

    public bool Equals(UiMessage? other) => other is not null && Id == other.Id && _args.SequenceEqual(other._args);

    public override bool Equals(object? obj) => Equals(obj as UiMessage);

    public override int GetHashCode() => HashCode.Combine(Id, _args.Length);

    public static bool operator ==(UiMessage? left, UiMessage? right) => left is null ? right is null : left.Equals(right);

    public static bool operator !=(UiMessage? left, UiMessage? right) => !(left == right);
}

/// <summary>A value that writes itself differently in each language.</summary>
public interface IUiFormattable
{
    string Format(UiLanguage language);
}

/// <summary>"1 hour 30 minutes" / "1시간 30분". Rounded to whole seconds; zero is "0 seconds" / "0초".</summary>
public readonly record struct UiDuration(long Milliseconds) : IUiFormattable
{
    public string Format(UiLanguage language)
    {
        long seconds = Math.Max(0, (long)Math.Round(Milliseconds / 1000.0));
        long h = seconds / 3600, m = seconds % 3600 / 60, s = seconds % 60;
        var parts = new List<string>(3);
        if (h > 0)
        {
            parts.Add(Unit(h, TextId.UnitHourOne, TextId.UnitHourMany, language));
        }

        if (m > 0)
        {
            parts.Add(Unit(m, TextId.UnitMinuteOne, TextId.UnitMinuteMany, language));
        }

        if (s > 0 || parts.Count == 0)
        {
            parts.Add(Unit(s, TextId.UnitSecondOne, TextId.UnitSecondMany, language));
        }

        return string.Join(" ", parts);
    }

    private static string Unit(long value, TextId one, TextId many, UiLanguage language) =>
        UiText.Format(value == 1 ? one : many, language, value);
}

/// <summary>A counted noun: "1 slide" / "12 slides" (Korean uses one form for both).</summary>
public readonly record struct UiCount(int Count, TextId One, TextId Many) : IUiFormattable
{
    public string Format(UiLanguage language) => UiText.Format(Count == 1 ? One : Many, language, Count);
}

/// <summary>A time of day: "3:05 PM" / "오후 3:05".</summary>
public readonly record struct UiClockTime(DateTime At) : IUiFormattable
{
    private static readonly CultureInfo s_english = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo s_korean = CultureInfo.GetCultureInfo("ko-KR");

    public string Format(UiLanguage language) => language == UiLanguage.Korean
        ? At.ToString("tt h:mm", s_korean)
        : At.ToString("h:mm tt", s_english);
}

/// <summary>An error whose explanation can be shown in the interface language.</summary>
public interface ILocalizedError
{
    UiMessage UiMessage { get; }
}

/// <summary>
/// An exception the user may be shown. <see cref="Exception.Message"/> is the English
/// rendering (logs, debuggers); the window renders <see cref="UiMessage"/> in its language.
/// </summary>
public class LocalizedException : Exception, ILocalizedError
{
    public LocalizedException(UiMessage message, Exception? inner = null)
        : base(message.ToString(), inner)
    {
        UiMessage = message;
    }

    public UiMessage UiMessage { get; }
}
