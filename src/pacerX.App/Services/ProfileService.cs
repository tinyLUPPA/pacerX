// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Services\ProfileService.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using PacerX.Native;

namespace PacerX.Services;

public sealed class GameProfile
{
    public string ProcessName { get; set; } = "";
    public double TargetFps { get; set; } = 60.0;
    public PacingMode Mode { get; set; } = PacingMode.Hybrid;
    public int SpinLeadUs { get; set; } = 650;
    public bool Enabled { get; set; } = true;
    public bool AutoAttach { get; set; } = false;
}

public sealed class ProfileService
{
    private readonly string _filePath;
    private Dictionary<string, GameProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);

    public ProfileService()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "pacerX");
        Directory.CreateDirectory(dir);
        _filePath = Path.Combine(dir, "profiles.json");
        Load();
    }

    public IReadOnlyDictionary<string, GameProfile> Profiles => _profiles;

    public GameProfile? Get(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return null;
        return _profiles.TryGetValue(processName, out var p) ? p : null;
    }

    public void SaveProfile(GameProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ProcessName)) return;
        _profiles[profile.ProcessName] = profile;
        Persist();
    }

    public void RemoveProfile(string processName)
    {
        if (_profiles.Remove(processName))
            Persist();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            string json = File.ReadAllText(_filePath);
            var list = JsonSerializer.Deserialize<List<GameProfile>>(json);
            if (list == null) return;
            _profiles = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in list)
            {
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                    _profiles[p.ProcessName] = p;
            }
        }
        catch
        {
            _profiles = new Dictionary<string, GameProfile>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void Persist()
    {
        try
        {
            var opts = new JsonSerializerOptions { WriteIndented = true };
            string json = JsonSerializer.Serialize(_profiles.Values, opts);
            File.WriteAllText(_filePath, json);
        }
        catch
        {
        }
    }
}
