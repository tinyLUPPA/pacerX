// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Services\OverlaySettings.cs
using System;
using System.IO;
using System.Text.Json;

namespace PacerX.Services;

public enum OverlayPosition
{
    TopLeft = 0,
    TopCenter = 1,
    TopRight = 2,
    BottomLeft = 3,
    BottomCenter = 4,
    BottomRight = 5,
    Custom = 6
}

public sealed class OverlaySettings
{
    public OverlayPosition Position { get; set; } = OverlayPosition.TopLeft;
    public int TransparencyPercent { get; set; } = 15; // 1 = nearly solid (99% opaque), 100 = 100% transparent
    public bool ClickThrough { get; set; } = true;
    public double CustomLeft { get; set; } = 40;
    public double CustomTop { get; set; } = 40;

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "pacerX",
        "overlay.json");

    public static OverlaySettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<OverlaySettings>(File.ReadAllText(FilePath));
                if (loaded != null)
                {
                    loaded.TransparencyPercent = Math.Clamp(loaded.TransparencyPercent, 1, 100);
                    return loaded;
                }
            }
        }
        catch { }
        return new OverlaySettings();
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            TransparencyPercent = Math.Clamp(TransparencyPercent, 1, 100);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch { }
    }
}
