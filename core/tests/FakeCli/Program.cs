// Fake engine CLI for the tests. Copied as docker.exe, podman.exe or kubectl.exe next to
// "<name>.rules.json": the first rule whose regex matches the arguments (joined by spaces)
// decides the output. Every call is appended to "<name>.log", with notes on the files it got.
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

Console.OutputEncoding = new UTF8Encoding(false);
var exe = Environment.ProcessPath!;
var dir = Path.GetDirectoryName(exe)!;
var name = Path.GetFileNameWithoutExtension(exe);
var joined = string.Join(' ', args);
var log = Path.Combine(dir, name + ".log");
var notes = new StringBuilder(joined + "\n");
for (var i = 0; i + 1 < args.Length; i++)
{
    if (args[i] == "--input")
    {
        var head = new byte[262];
        using (var file = File.OpenRead(args[i + 1])) file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        notes.Append(Encoding.ASCII.GetString(head, 257, 5) == "ustar" ? "plain-tar\n" : "compressed\n");
    }
    if (args[i] == "--env-file")
    {
        var path = args[i + 1];
        notes.Append($"envfile={File.ReadAllText(path).TrimEnd('\n')} private={IsPrivate(path)}\n");
    }
}
File.AppendAllText(log, notes.ToString());

var statePath = Path.Combine(dir, "state");
var state = File.Exists(statePath) ? File.ReadAllText(statePath).Trim() : "";
using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, name + ".rules.json")));
foreach (var rule in document.RootElement.EnumerateArray())
{
    if (!Regex.IsMatch(joined, rule.GetProperty("match").GetString()!)) continue;
    if (rule.TryGetProperty("setState", out var next) && next.ValueKind == JsonValueKind.String) File.WriteAllText(statePath, next.GetString());
    if (rule.TryGetProperty("stdout", out var stdout) && stdout.ValueKind == JsonValueKind.String)
    {
        Console.Out.Write(stdout.GetString()!.Replace("{state}", state));
        Console.Out.Flush();
    }
    if (rule.TryGetProperty("stderr", out var stderr) && stderr.ValueKind == JsonValueKind.String)
    {
        Console.Error.Write(stderr.GetString());
        Console.Error.Flush();
    }
    if (rule.TryGetProperty("sleepMs", out var sleep) && sleep.ValueKind == JsonValueKind.Number) Thread.Sleep(sleep.GetInt32());
    return rule.TryGetProperty("exit", out var exit) && exit.ValueKind == JsonValueKind.Number ? exit.GetInt32() : 0;
}
Console.Error.WriteLine("fakecli: no rule for " + joined);
return 99;

// Only the current user can read the file: a single ACL entry on Windows, mode 0600 on Unix.
static bool IsPrivate(string path)
{
    if (!OperatingSystem.IsWindows())
    {
        const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;
        return (File.GetUnixFileMode(path) & others) == 0 && (File.GetUnixFileMode(Path.GetDirectoryName(path)!) & (others | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0;
    }
    var user = WindowsIdentity.GetCurrent().User;
    var rules = new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
    return rules.Count > 0 && rules.All(rule => rule.IdentityReference.Equals(user));
}
