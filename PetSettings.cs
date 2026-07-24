using System.IO;
using System.Text.Json;

namespace HuTaoDesktopPet;

internal sealed class PetSettings
{
    public int Version { get; set; }
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Scale { get; set; } = 0.78;
    public bool AlwaysOnTop { get; set; } = true;
    public bool AutoActions { get; set; } = true;

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HuTaoDesktopPet");

    private static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static PetSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var settings = JsonSerializer.Deserialize<PetSettings>(File.ReadAllText(SettingsPath))
                               ?? new PetSettings();
                if (settings.Version < 2)
                {
                    settings.Scale = Math.Clamp(settings.Scale * 0.78, 0.62, 1.0);
                    settings.Version = 2;
                }
                return settings;
            }
        }
        catch
        {
            // A corrupt settings file should never prevent the pet from appearing.
        }

        return new PetSettings { Version = 2 };
    }

    public void Save()
    {
        try
        {
            Version = 2;
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(
                SettingsPath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Settings persistence is optional.
        }
    }
}
