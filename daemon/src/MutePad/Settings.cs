using System.Text.Json;
using System.Text.Json.Serialization;
using MutePad.Core;

namespace MutePad;

/// <summary>User settings at %LOCALAPPDATA%\MutePad\settings.json.</summary>
internal sealed class Settings
{
    /// <summary>Core Audio endpoint ID of the mic to control; null means the Windows default communications mic.</summary>
    public string? DeviceId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PressMode PressMode { get; set; } = PadOptions.Default.Mode;

    public int BrightnessLive { get; set; } = PadOptions.Default.BrightnessLive;
    public int BrightnessMuted { get; set; } = PadOptions.Default.BrightnessMuted;
    public int BrightnessNoHost { get; set; } = PadOptions.Default.BrightnessNoHost;

    /// <summary>Name of a built-in pad theme (v3 pads); unknown names fall back to Classic.</summary>
    public string Theme { get; set; } = PadTheme.Classic.Name;

    /// <summary>Pad screen rotation in quarter turns clockwise (v3 pads).</summary>
    public int Rotation { get; set; }

    public PadOptions ToPadOptions() => new(
        PressMode,
        Math.Clamp(BrightnessLive, 0, 100),
        Math.Clamp(BrightnessMuted, 0, 100),
        Math.Clamp(BrightnessNoHost, 0, 100),
        PadTheme.ByName(Theme),
        ((Rotation % 4) + 4) % 4);

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MutePad", "settings.json");

    /// <summary>Missing keys (e.g. a 1.0 settings file) keep their defaults.</summary>
    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Write($"settings unreadable, using defaults: {ex.Message}");
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"settings not saved: {ex.Message}");
        }
    }
}
