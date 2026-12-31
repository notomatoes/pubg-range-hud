using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PUBGRangeHUD.Core;

namespace PUBGRangeHUD.App;

internal static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ConfigPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "PUBGRangeHUD");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "config.json");
        }
    }

    public static HudConfig Load()
    {
        try
        {
            string path = ConfigPath;
            if (!File.Exists(path)) return new HudConfig();
            string json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<HudConfig>(json, JsonOpts) ?? new HudConfig();
            // Seamless migration from older config.json that only had ShowTeammateMatrix
            if (!json.Contains("\"ShowSlot1\"", StringComparison.OrdinalIgnoreCase))
            {
                if (cfg.ShowTeammateMatrix)
                {
                    cfg.ShowSlot1 = cfg.ShowSlot2 = cfg.ShowSlot3 = cfg.ShowSlot4 = true;
                }
                else
                {
                    cfg.ShowSlot1 = cfg.SelfSlot == 1;
                    cfg.ShowSlot2 = cfg.SelfSlot == 2;
                    cfg.ShowSlot3 = cfg.SelfSlot == 3;
                    cfg.ShowSlot4 = cfg.SelfSlot == 4;
                    if (cfg.VisibleSlotCount == 0) cfg.ShowSlot1 = true;
                }
            }
            return cfg;
        }
        catch
        {
            return new HudConfig();
        }
    }

    public static void Save(HudConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, JsonOpts);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Ignore transient IO lock
        }
    }
}
