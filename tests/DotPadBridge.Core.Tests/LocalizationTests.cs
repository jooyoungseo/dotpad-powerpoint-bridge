using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using DotPadBridge.Core.Localization;

namespace DotPadBridge.Core.Tests;

public partial class LocalizationTests
{
    private const UiLanguage En = UiLanguage.English;
    private const UiLanguage Ko = UiLanguage.Korean;

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();

    private static SortedSet<string> Placeholders(string text) =>
        new(Placeholder().Matches(text).Select(m => m.Groups[1].Value));

    [Fact]
    public void Every_text_exists_in_both_languages_with_the_same_placeholders()
    {
        var problems = new List<string>();
        foreach (TextId id in Enum.GetValues<TextId>())
        {
            bool english = UiText.Table(En).TryGetValue(id, out string? en) && !string.IsNullOrWhiteSpace(en);
            bool korean = UiText.Table(Ko).TryGetValue(id, out string? ko) && !string.IsNullOrWhiteSpace(ko);
            if (!english || !korean)
            {
                problems.Add($"{id}: missing in {(english ? string.Empty : "English ")}{(korean ? string.Empty : "Korean")}");
                continue;
            }

            if (!Placeholders(en!).SetEquals(Placeholders(ko!)))
            {
                problems.Add($"{id}: placeholders differ ({string.Join(",", Placeholders(en!))} vs {string.Join(",", Placeholders(ko!))})");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        Assert.Equal(Enum.GetValues<TextId>().Length, UiText.Table(En).Count); // no stray entries either
        Assert.Equal(Enum.GetValues<TextId>().Length, UiText.Table(Ko).Count);
    }

    [Theory]
    [InlineData(En, "F2 + F3 together:", "Current slide page 2 of 3.")]
    [InlineData(Ko, "F2+F3 함께:", "현재 슬라이드 2/3쪽.")]
    public void Preview_help_and_current_only_page_status_are_localized(UiLanguage language, string chord, string pages)
    {
        Assert.Contains(chord, UiText.Get(TextId.KeyHelp, language), StringComparison.Ordinal);
        Assert.NotEqual(UiText.Get(TextId.OutModePreviews, language), UiText.Get(TextId.OutModeCurrentOnly, language));
        Assert.Equal(pages, UiText.Format(TextId.OutPagesCurrentOnly, language, 2, 3));
    }

    [Theory]
    [InlineData("ko-KR", Ko)]
    [InlineData("ko", Ko)]
    [InlineData("en-US", En)]
    [InlineData("en-GB", En)]
    [InlineData("ja-JP", En)]
    [InlineData("", En)] // invariant culture
    public void System_setting_follows_the_windows_display_language(string culture, UiLanguage expected)
    {
        Assert.Equal(expected, UiLanguageResolver.Resolve(UiLanguageSetting.System, CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void An_explicit_language_wins_over_the_display_language()
    {
        Assert.Equal(En, UiLanguageResolver.Resolve(UiLanguageSetting.English, CultureInfo.GetCultureInfo("ko-KR")));
        Assert.Equal(Ko, UiLanguageResolver.Resolve(UiLanguageSetting.Korean, CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public void A_message_renders_in_both_languages_with_nested_messages_and_durations()
    {
        // A notice made before a language switch must read in the new language afterwards:
        // one message object, two renderings, arguments included.
        var lost = new UiMessage(TextId.NoticeDeviceLost, new UiMessage(TextId.LostByUser));
        Assert.Contains("disconnected by the user", lost.Render(En), StringComparison.Ordinal);
        Assert.Contains("사용자가 연결을 해제함", lost.Render(Ko), StringComparison.Ordinal);
        Assert.DoesNotContain("{", lost.Render(En), StringComparison.Ordinal);

        var started = new UiMessage(TextId.NoticeTimerStarted, new UiDuration(5_400_000));
        Assert.Contains("1 hour 30 minutes", started.Render(En), StringComparison.Ordinal);
        Assert.Contains("1시간 30분", started.Render(Ko), StringComparison.Ordinal);

        var milestone = new UiMessage(TextId.NoticeMilestoneVibrated, 50, new UiCount(2, TextId.ShortVibrationOne, TextId.ShortVibrationMany));
        Assert.Contains("2 short vibrations", milestone.Render(En), StringComparison.Ordinal);
        Assert.Contains("짧은 진동 2회", milestone.Render(Ko), StringComparison.Ordinal);
        var single = new UiCount(1, TextId.ShortVibrationOne, TextId.ShortVibrationMany);
        Assert.Equal("1 short vibration", single.Format(En));
    }

    [Fact]
    public void Messages_compare_by_value_and_print_in_english()
    {
        var a = new UiMessage(TextId.PptReadFailed, "0x800706BA");
        var b = new UiMessage(TextId.PptReadFailed, "0x800706BA");
        Assert.Equal(a, b);
        Assert.True(a == b);
        Assert.False(a != b);
        Assert.NotEqual(a, new UiMessage(TextId.PptReadFailed, "other"));
        Assert.NotEqual(a, new UiMessage(TextId.PptBusy));
        Assert.Equal(new UiMessage(TextId.NoticeDeviceLost, new UiMessage(TextId.LostDevice)), new UiMessage(TextId.NoticeDeviceLost, new UiMessage(TextId.LostDevice)));
        Assert.Equal(a.Render(En), a.ToString());
        Assert.Equal(a.Render(En), $"{a}");
    }

    [Theory]
    [InlineData(60_000, "1 minute", "1분")]
    [InlineData(120_000, "2 minutes", "2분")]
    [InlineData(3_600_000, "1 hour", "1시간")]
    [InlineData(5_400_000, "1 hour 30 minutes", "1시간 30분")]
    [InlineData(45_000, "45 seconds", "45초")]
    [InlineData(1_000, "1 second", "1초")]
    [InlineData(0, "0 seconds", "0초")]
    public void Durations_read_naturally_in_both_languages(long milliseconds, string english, string korean)
    {
        Assert.Equal(english, new UiDuration(milliseconds).Format(En));
        Assert.Equal(korean, new UiDuration(milliseconds).Format(Ko));
    }

    [Fact]
    public void Clock_times_use_each_language_s_own_order()
    {
        var at = new UiClockTime(new DateTime(2026, 11, 23, 15, 5, 0));
        Assert.Equal("3:05 PM", at.Format(En));
        Assert.Equal("오후 3:05", at.Format(Ko));
    }

    [Fact]
    public void Arguments_with_braces_are_shown_literally_and_rendering_never_throws()
    {
        Assert.Equal("Following {0} {draft} 100%.pptx.", UiText.Format(TextId.NoticeFollowing, En, "{0} {draft} 100%.pptx"));
        Assert.Contains("{0} {draft} 100%.pptx", UiText.Format(TextId.NoticeFollowing, Ko, "{0} {draft} 100%.pptx"), StringComparison.Ordinal);
        Assert.Equal("{not a placeholder}", new UiMessage(TextId.RawText, "{not a placeholder}").Render(Ko));
        // A caller that forgets an argument gets text, not an exception.
        Assert.False(string.IsNullOrWhiteSpace(UiText.Format(TextId.NoticeFollowing, En)));
        Assert.False(string.IsNullOrWhiteSpace(new UiMessage(TextId.TransportDisplayInfo, 30).Render(Ko)));
        Assert.Equal(string.Empty, new UiMessage(TextId.RawText, (object?)null).Render(En));
    }

    private static IEnumerable<(TextId Id, AccessKeyAttribute Key)> AccessKeys() =>
        typeof(TextId).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (Id: (TextId)f.GetValue(null)!, Key: f.GetCustomAttribute<AccessKeyAttribute>()))
            .Where(x => x.Key is not null)
            .Select(x => (x.Id, x.Key!));

    [Fact]
    public void Access_keys_are_the_same_letter_in_both_languages_and_unique_per_scope()
    {
        var problems = new List<string>();
        var keys = AccessKeys().ToList();
        foreach (var (id, key) in keys)
        {
            foreach (UiLanguage language in new[] { En, Ko })
            {
                string text = UiText.Get(id, language);
                int markers = text.Count(c => c == key.Marker);
                int at = text.IndexOf(key.Marker);
                bool ok = markers == 1 && at + 1 < text.Length && char.ToUpperInvariant(text[at + 1]) == char.ToUpperInvariant(key.Key);
                if (!ok)
                {
                    problems.Add($"{id} ({language}): '{text}' must contain {key.Marker}{key.Key} exactly once");
                }
            }
        }

        // The notes button shows one of two texts; both use N.
        TextId[] sameControl = [TextId.NotesButtonToNotes, TextId.NotesButtonToPreviews];
        foreach (var group in keys.Where(k => !sameControl.Skip(1).Contains(k.Id)).GroupBy(k => (k.Key.Scope, char.ToUpperInvariant(k.Key.Key))).Where(g => g.Count() > 1))
        {
            problems.Add($"Alt+{group.Key.Item2} ({group.Key.Scope}) is used by {string.Join(", ", group.Select(g => g.Id))}");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));

        string window = new(keys.Where(k => k.Key.Scope == AccessKeyScope.Window).Select(k => char.ToUpperInvariant(k.Key.Key)).Distinct().Order().ToArray());
        Assert.Equal("ABCDEFGHIJKLMNOPQRTUVWXYZ", window); // every letter but S; Y is the language setting
        string tray = new(keys.Where(k => k.Key.Scope == AccessKeyScope.Tray).Select(k => char.ToUpperInvariant(k.Key.Key)).Order().ToArray());
        Assert.Equal("DOX", tray);
    }

    [Theory]
    [InlineData("열린 PowerPoint 발표(_P)", '_', "열린 PowerPoint 발표")]
    [InlineData("발표 시간 hh:mm (시간:분)(_M)", '_', "발표 시간 hh:mm (시간:분)")]
    [InlineData("Disconnect (_X)", '_', "Disconnect")]
    [InlineData("Sa_ve and close", '_', "Save and close")]
    [InlineData("_Follow selected presentation", '_', "Follow selected presentation")]
    [InlineData("E&xit program", '&', "Exit program")]
    [InlineData("설정 열기(&O)", '&', "설정 열기")]
    [InlineData("Cancel", '_', "Cancel")]
    public void Plain_label_text_drops_the_access_key_marker(string label, char marker, string plain)
    {
        Assert.Equal(plain, UiText.Plain(label, marker));
    }

    [Fact]
    public void An_exception_that_carries_a_message_is_rendered_in_the_window_language()
    {
        var localized = new LocalizedException(new UiMessage(TextId.TransportBusy));
        Assert.Equal(TextId.TransportBusy, UiMessage.FromException(localized).Id);
        Assert.Equal(UiText.Get(TextId.TransportBusy, En), localized.Message); // logs and debuggers read English
        Assert.Equal(UiText.Get(TextId.TransportBusy, Ko), UiMessage.FromException(localized).Render(Ko));
        Assert.Equal("disk full", UiMessage.FromException(new IOException("disk full")).Render(Ko));
        Assert.Equal(TextId.TransportBusy, UiMessage.FromException(new AggregateException(localized)).Id);
        // As an argument of another message it is translated with it.
        var notice = new UiMessage(TextId.NoticeConnectFailed, UiMessage.FromException(localized));
        Assert.Contains(UiText.Get(TextId.TransportBusy, Ko), notice.Render(Ko), StringComparison.Ordinal);
        Assert.Contains(UiText.Get(TextId.TransportBusy, En), notice.Render(En), StringComparison.Ordinal);
    }

    [Fact]
    public void English_and_korean_are_really_different_texts()
    {
        // Guards against a table that was copied instead of translated.
        static bool Hangul(string s) => s.Any(c => c >= 0xAC00 && c <= 0xD7A3);
        TextId[] bilingualByDesign = [TextId.LanguageLabel, TextId.LanguageSystem, TextId.LanguageKorean];
        var hangulInEnglish = Enum.GetValues<TextId>().Where(id => !bilingualByDesign.Contains(id) && Hangul(UiText.Get(id, En))).ToList();
        Assert.True(hangulInEnglish.Count == 0, "Hangul in the English table: " + string.Join(", ", hangulInEnglish));
        Assert.True(Hangul(UiText.Get(TextId.WindowTitle, Ko)));
        Assert.True(Hangul(UiText.Get(TextId.SaveButton, Ko)));
    }
}
