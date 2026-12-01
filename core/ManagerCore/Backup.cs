using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace ContainerManager.Core;

/// <summary>Backups left by the Docker editor and the checks that protect them.</summary>
public static partial class Backend
{
    internal const string BackupMarker = ".cm-backup-";
    private static readonly Regex BackupSuffix = new(@"\.cm-backup-[0-9a-f]{8}$");

    internal static string BackupName(string name, string token) =>
        name + BackupMarker + new string(token.Where(Uri.IsHexDigit).Take(8).ToArray());

    /// <summary>The name the container had before an edit, when <paramref name="name"/> is an editor backup.</summary>
    public static string? BackupOriginal(string name)
    {
        var match = BackupSuffix.Match(name);
        return match.Success && match.Index > 0 ? name[..match.Index] : null;
    }

    private static string Token() => Guid.NewGuid().ToString("N");

    /// <summary>
    /// Fails when the host port is published by a running container of the same engine
    /// or is already bound on this PC. Checked before any snapshot is taken, so a
    /// refused edit changes nothing.
    /// </summary>
    internal static async Task EnsurePortFreeAsync(string port, Scope scope, string excluding, CancellationToken cancellation)
    {
        if (!ushort.TryParse(port, out var number) || number == 0) throw new Failure("Porta non valida.");
        var command = scope.Engine.Command();
        var ids = Lines(await Cli.RunAsync(command, [.. scope.EngineArgs, "ps", "-q", "--no-trunc"], cancellation: cancellation))
            .Where(id => id != excluding).ToList();
        if (ids.Count > 0)
        {
            foreach (var row in Json.ParseObjects(await Cli.RunAsync(command, [.. scope.EngineArgs, "inspect", "--type", "container", .. ids], cancellation: cancellation)))
            {
                var bindings = row["HostConfig"]?["PortBindings"].O();
                if (bindings is not null && bindings.Any(pair => pair.Value.Objects().Any(binding => binding["HostPort"].S() == port)))
                {
                    var name = (row["Name"].S() ?? "").Trim('/');
                    throw new Failure($"La porta {port} è già pubblicata dal container in esecuzione «{name}». Nulla è stato modificato.");
                }
            }
        }
        if (!HostPortAvailable(number))
            throw new Failure($"La porta 127.0.0.1:{port} è già in uso su questo PC. Nulla è stato modificato.");
    }

    /// <summary>
    /// True when nothing on this computer listens on 127.0.0.1:port or on the wildcard
    /// address. Windows lets a specific bind succeed next to a wildcard listener, so the
    /// listener table is checked first; the bind then catches everything else.
    /// </summary>
    internal static bool HostPortAvailable(ushort port)
    {
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            if (listeners.Any(e => e.Port == port && (IPAddress.IsLoopback(e.Address) || e.Address.Equals(IPAddress.Any) || e.Address.Equals(IPAddress.IPv6Any))))
                return false;
        }
        catch (NetworkInformationException)
        {
        }
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            // Linux refuses this bind next to a wildcard listener on its own.
            if (OperatingSystem.IsWindows()) socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// Swaps an editor backup back under its original name. The container that holds
    /// that name now is kept, stopped, as <c>&lt;name&gt;.cm-replaced-…</c>. Both must be
    /// stopped, because they share the same volumes.
    /// </summary>
    public static async Task<string> RestoreBackupAsync(Resource backup, CancellationToken cancellation = default)
    {
        if (backup.Id.Scope.Engine != Engine.Docker || BackupOriginal(backup.Name) is not { } original)
            throw new Failure("Non è un backup creato dall’editor.");
        var prefix = backup.Id.Scope.EngineArgs;
        var row = Json.ParseObjects(await Cli.RunAsync("docker", [.. prefix, "inspect", "--type", "container", backup.Id.Uid], cancellation: cancellation)).FirstOrDefault();
        if (row is null || row["Id"].S() != backup.Id.Uid || row["Name"].S() != "/" + backup.Name)
            throw new Failure("Backup cambiato. Aggiorna l’elenco.");
        if (row["State"]?["Running"].B() == true) throw new Failure("Ferma il backup prima di ripristinarlo.");
        // Exact name match: `docker inspect <name>` would also accept an ID prefix.
        var pattern = "^/" + Regex.Escape(original) + "$";
        var holders = Lines(await Cli.RunAsync("docker", [.. prefix, "ps", "-a", "--no-trunc", "--filter", "name=" + pattern, "--format", "{{.ID}} {{.State}}"], cancellation: cancellation))
            .Select(line => line.Split(' ')).ToList();
        if (holders.Count > 1) throw new Failure($"Più container corrispondono a «{original}». Ripristino annullato.");
        var replaced = "";
        if (holders.FirstOrDefault() is { Length: 2 } holder)
        {
            if (holder[1] == "running") throw new Failure($"Ferma «{original}» prima di ripristinare il backup: condividono i volumi.");
            replaced = original + ".cm-replaced-" + Token()[..8];
            await Cli.RunAsync("docker", [.. prefix, "rename", holder[0], replaced], cancellation: cancellation);
            try
            {
                await Cli.RunAsync("docker", [.. prefix, "rename", backup.Id.Uid, original], cancellation: CancellationToken.None);
            }
            catch (Failure error)
            {
                try
                {
                    await Cli.RunAsync("docker", [.. prefix, "rename", holder[0], original]);
                }
                catch (Failure)
                {
                }
                throw new Failure("Ripristino non riuscito; nomi lasciati invariati. " + error.Message);
            }
        }
        else
        {
            await Cli.RunAsync("docker", [.. prefix, "rename", backup.Id.Uid, original], cancellation: cancellation);
        }
        return replaced;
    }
}
