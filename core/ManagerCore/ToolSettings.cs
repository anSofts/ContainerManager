using System.Text.Json;
using System.Text.Json.Nodes;

namespace ContainerManager.Core;

/// <summary>
/// User choices that must survive a restart: the path of a CLI that is not in a
/// standard location. Stored as JSON in %APPDATA%\ContainerManager\settings.json.
/// </summary>
public static class ToolSettings
{
    private static readonly object Gate = new();

    /// <summary>Settings file. Tests point it at a temporary file.</summary>
    public static string FilePath { get; set; } =
        Environment.GetEnvironmentVariable("CM_SETTINGS_PATH") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ContainerManager", "settings.json");

    public static string? Executable(string name)
    {
        lock (Gate) return Load()["executables"]?[name].S();
    }

    /// <summary>Sets or (with null) removes the configured path of a CLI.</summary>
    public static void SetExecutable(string name, string? path)
    {
        lock (Gate)
        {
            var root = Load();
            var table = root["executables"] as JsonObject ?? [];
            root["executables"] = table;
            if (string.IsNullOrEmpty(path)) table.Remove(name);
            else table[name] = path;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    private static JsonObject Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? [] : [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
