using System.Text.Json;
using System.Text.Json.Serialization;
using KimiK.Core.Models;

namespace KimiK.Core.Storage;

public sealed class SettingsStore
{
    private readonly string _filePath;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public SettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KimiK",
            "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_filePath))
                return new AppSettings();

            var json = File.ReadAllText(_filePath);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return Normalize(loaded ?? new AppSettings());
        }
        catch
        {
            return new AppSettings();
        }
    }

    public static AppSettings Normalize(AppSettings settings)
    {
        settings.CozyWarmth = double.IsFinite(settings.CozyWarmth)
            ? Math.Clamp(settings.CozyWarmth, 0.0, 1.0)
            : 0.45;
        settings.LyricOffsetMs = Math.Clamp(settings.LyricOffsetMs, -2500, 2500);
        if (!Enum.IsDefined(settings.VinylScene))
            settings.VinylScene = VinylScene.Hygge;
        if (!Enum.IsDefined(settings.VinylFraming))
            settings.VinylFraming = VinylFraming.Wide;
        if (!Enum.IsDefined(settings.FrameRateMode))
            settings.FrameRateMode = FrameRateMode.Auto;
        settings.SelectedMonitorIds ??= new List<string>();
        settings.VinylLyricsByScene ??= new Dictionary<VinylScene, VinylLyricMode>();
        foreach (var key in settings.VinylLyricsByScene.Keys.ToList())
        {
            if (!Enum.IsDefined(key) || !Enum.IsDefined(settings.VinylLyricsByScene[key]))
                settings.VinylLyricsByScene.Remove(key);
        }
        return settings;
    }

    public bool Save(AppSettings settings)
    {
        var temp = _filePath + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(Normalize(settings), JsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, _filePath, overwrite: true);
            return true;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }
}
