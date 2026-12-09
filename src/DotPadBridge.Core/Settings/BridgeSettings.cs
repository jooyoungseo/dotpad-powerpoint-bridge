using System.Text.Json;
using System.Text.Json.Serialization;
using DotPadBridge.Core.Braille;
using DotPadBridge.Core.Content;
using DotPadBridge.Core.Diagnostics;
using DotPadBridge.Core.Localization;
using DotPadBridge.Core.Timing;

namespace DotPadBridge.Core.Settings;

/// <summary>
/// User settings. Stored separately from the web version's browser storage
/// (jy-a11y.dotpad.* localStorage keys are never read or written).
/// Connection fields only preselect a choice; they never connect automatically.
/// A 0.9.0 file may still hold "StatusCellOrder"; that key is ignored on load and dropped on save.
/// </summary>
public sealed record BridgeSettings
{
    public int SchemaVersion { get; init; } = 1;

    public string BrailleTable { get; init; } = BrailleTables.EnglishUebContracted.Key;

    public KoreanEngine KoreanEngine { get; init; } = KoreanEngine.LiblouisKoG2;

    public string TimerDuration { get; init; } = "00:30";

    public ReadingOrderMode ReadingOrder { get; init; } = ReadingOrderMode.Auto;

    public bool ColumnsSideBySide { get; init; }

    public bool HotkeyEnabled { get; init; } = true;

    public bool AudioCues { get; init; } = true;

    /// <summary>Debug only: allows slide text in the log. Off by default.</summary>
    public bool ContentLogging { get; init; }

    /// <summary>
    /// Interface language. <see cref="UiLanguageSetting.System"/> (also for a file written before
    /// 0.10.0, which has no such key) follows the Windows display language.
    /// </summary>
    [JsonConverter(typeof(UiLanguageSettingConverter))]
    public UiLanguageSetting Language { get; init; } = UiLanguageSetting.System;

    public string? LastConnectionKind { get; init; }

    public string? LastDeviceName { get; init; }

    [JsonIgnore]
    public BrailleTableInfo Table => BrailleTables.FromKey(BrailleTable) ?? BrailleTables.EnglishUebContracted;

    [JsonIgnore]
    public ParsedDuration Duration => DurationParser.TryParse(TimerDuration, out var d) && d is not null ? d : DurationParser.Parse("00:30");

    public BridgeSettings Normalized() => this with
    {
        BrailleTable = Table.Key,
        TimerDuration = Duration.Text,
    };
}

/// <summary>
/// JSON settings in a per-user, writable folder (works when the program folder is
/// read-only). Saves atomically; a corrupt file is kept as .bad and defaults are used.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions s_json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IBridgeLog _log;

    public SettingsStore(string directory, IBridgeLog log)
    {
        Directory = directory;
        _log = log;
    }

    public string Directory { get; }

    public string FilePath => Path.Combine(Directory, "settings.json");

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotPadPowerPointBridge");

    public BridgeSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new BridgeSettings();
            }

            var loaded = JsonSerializer.Deserialize<BridgeSettings>(File.ReadAllText(FilePath), s_json);
            return (loaded ?? new BridgeSettings()).Normalized();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _log.Warn("settings", $"Settings could not be read ({ex.GetType().Name}); defaults are used.");
            try
            {
                File.Copy(FilePath, FilePath + ".bad", overwrite: true);
            }
            catch
            {
                // ignore
            }

            return new BridgeSettings();
        }
    }

    public void Save(BridgeSettings settings)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings.Normalized(), s_json));
        File.Move(temp, FilePath, overwrite: true);
    }
}
