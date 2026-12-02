using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;

// The tests share the CLI overrides in ToolSettings: run them one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace ContainerManager.Core.Tests;

internal static class Setup
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        ToolSettings.FilePath = Path.Combine(Path.GetTempPath(), "cm-tests-settings-" + Guid.NewGuid().ToString("N") + ".json");
        // Assertions read the Italian messages: pin the language so the tests behave the same
        // on every machine. LocalizationTests checks the English texts separately.
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = new("it-IT");
        System.Globalization.CultureInfo.CurrentUICulture = new("it-IT");
    }
}

internal sealed record Rule(string Match, string? Stdout = null, string? Stderr = null, int Exit = 0, string? SetState = null, int? SleepMs = null);

/// <summary>A fake engine CLI configured as the executable for <c>name</c> while it is alive.</summary>
internal sealed class FakeEngine : IDisposable
{
    private readonly string? previous;
    public string Name { get; }
    public string Dir { get; }

    public FakeEngine(string name, params Rule[] rules)
    {
        Name = name;
        Dir = Path.Combine(Path.GetTempPath(), "cm-fake-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        var source = AppContext.BaseDirectory;
        var suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        var executable = Path.Combine(Dir, name + suffix);
        // The apphost loads fakecli.dll whatever its own name is.
        File.Copy(Path.Combine(source, "fakecli" + suffix), executable);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var file in new[] { "fakecli.dll", "fakecli.runtimeconfig.json", "fakecli.deps.json" })
            File.Copy(Path.Combine(source, file), Path.Combine(Dir, file));
        File.WriteAllText(Path.Combine(Dir, name + ".rules.json"),
            JsonSerializer.Serialize(rules, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        previous = ToolSettings.Executable(name);
        ToolSettings.SetExecutable(name, executable);
    }

    public string State
    {
        set => File.WriteAllText(Path.Combine(Dir, "state"), value);
    }

    public string[] Calls
    {
        get
        {
            var log = Path.Combine(Dir, Name + ".log");
            return File.Exists(log) ? File.ReadAllLines(log) : [];
        }
    }

    public void Dispose()
    {
        ToolSettings.SetExecutable(Name, previous);
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Temporary folder with helpers to write file trees and archive them with tar.exe.</summary>
internal sealed class Workspace : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "cm-tests-" + Guid.NewGuid().ToString("N"));

    public Workspace() => Directory.CreateDirectory(Dir);

    public string Write(Dictionary<string, string> files, string folder)
    {
        var root = Path.Combine(Dir, folder);
        foreach (var (path, content) in files)
        {
            var file = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
        return root;
    }

    public string Archive(string root, string name, params string[] flags)
    {
        var output = Path.Combine(Dir, name);
        // GNU tar cannot write zip archives.
        if (flags.Contains("zip") && !Cli.TarIsBsd)
        {
            System.IO.Compression.ZipFile.CreateFromDirectory(root, output);
            return output;
        }
        var info = new ProcessStartInfo(Cli.Tar) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var flag in flags) info.ArgumentList.Add(flag);
        info.ArgumentList.Add(output);
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal))
            info.ArgumentList.Add(entry!);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
