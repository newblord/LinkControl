using System.Text.Json;

namespace LinkControl.Core.Profiles;

/// <summary>Profiles and settings as JSON under %AppData%\LinkControl.</summary>
public sealed class ProfileStore
{
    private readonly string _root;
    private readonly string _profileDir;
    private readonly string _settingsPath;

    public ProfileStore(string? root = null)
    {
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkControl");
        _profileDir = Path.Combine(_root, "profiles");
        _settingsPath = Path.Combine(_root, "settings.json");
        Directory.CreateDirectory(_profileDir);
        if (!Directory.EnumerateFiles(_profileDir, "*.json").Any())
            foreach (var p in Defaults.BuiltIn()) Save(p);
    }

    public string Root => _root;

    public List<Profile> LoadAll()
    {
        var list = new List<Profile>();
        foreach (var file in Directory.EnumerateFiles(_profileDir, "*.json"))
        {
            try
            {
                var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(file), Json.Options);
                if (p is not null) list.Add(p);
            }
            catch (JsonException) { /* skip corrupt profile */ }
        }
        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Save(Profile profile) =>
        WriteAtomic(PathFor(profile.Name), JsonSerializer.Serialize(profile, Json.Options));

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path)) File.Delete(path);
    }

    public void Rename(Profile profile, string newName)
    {
        Delete(profile.Name);
        profile.Name = newName;
        Save(profile);
    }

    public AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath), Json.Options) ?? new();
        }
        catch (JsonException) { }
        return new AppSettings();
    }

    public void SaveSettings(AppSettings s) => WriteAtomic(_settingsPath, JsonSerializer.Serialize(s, Json.Options));

    private string PathFor(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.Combine(_profileDir, safe + ".json");
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}
