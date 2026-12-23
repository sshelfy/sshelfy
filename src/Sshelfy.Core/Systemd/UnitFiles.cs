using System.Security.Cryptography;
using System.Text;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Ssh;

namespace Sshelfy.Core.Systemd;

/// <summary>One of the files that describe a service.</summary>
/// <param name="Content">Null when the user may not read it.</param>
/// <param name="Exists">False for the file own settings would go to, while there are none.</param>
public sealed record UnitFile(string Path, byte[]? Content, bool Exists)
{
    /// <summary>What to expect on the server when saving, see <see cref="UnitFileCommands.Write"/>.</summary>
    public string Version => Exists && Content is not null ? UnitFileCommands.VersionOf(Content) : UnitFileCommands.NoFile;

    /// <summary>
    /// A file of the administrator. All others come with packages, which overwrite them when they are updated, or are
    /// made by programs at every start.
    /// </summary>
    public bool IsOwn =>
        Path.StartsWith("/etc/systemd/system/", StringComparison.Ordinal)
        || Path.StartsWith("/usr/local/lib/systemd/system/", StringComparison.Ordinal);
}

public enum UnitFileSaveResult
{
    Saved,

    /// <summary>Somebody else changed the file since it was read; nothing was written.</summary>
    Changed,
    Failed,
}

/// <param name="Problems">What systemd has to say about the saved file: misspelled settings, missing programs.</param>
public sealed record UnitFileSave(UnitFileSaveResult Result, IReadOnlyList<string> Problems);

/// <summary>Shell commands for reading and changing the unit files of a systemd service, and parsing of their output.</summary>
public static class UnitFileCommands
{
    internal const string NoFile = "none";

    private const string AnyVersion = "any";
    private const string SavedMark = "--sshelfy-saved--";
    private const int ChangedExitCode = 91;

    // The file own settings go to is read even when systemd does not list it: it may not have been told about it yet.
    private const string ReadScript = """
        LC_ALL=C; export LC_ALL; set -f
        main=$(systemctl show --no-pager --property=FragmentPath "$1"); main=${main#FragmentPath=}
        more=$(systemctl show --no-pager --property=DropInPaths "$1"); more=${more#DropInPaths=}
        for f in "$main" $more "$2"; do
          [ -n "$f" ] || continue
          echo "file=$f"
          if [ ! -e "$f" ]; then echo missing=1
          elif [ -r "$f" ]; then echo "data=$(base64 < "$f" | tr -d '\n')"
          else echo denied=1; fi
        done
        """;

    // Standard input is the marker line, then the file. With sudo a password line comes before it, which sudo only takes
    // when it asks for one: whatever it leaves is skipped here and never gets into the file.
    // The new content goes to a temporary file next to the target, so a lost connection leaves the old file whole.
    private const string WriteScript = $$"""
        LC_ALL=C; export LC_ALL
        while IFS= read -r line; do [ "$line" = "$1" ] && break; done
        file=$2
        if [ -L "$file" ]; then file=$(readlink -f "$file") || exit 1; fi
        now={{NoFile}}
        if [ -e "$file" ]; then now=$(sha256sum < "$file") || exit 1; now=${now%% *}; fi
        if [ "$4" != {{AnyVersion}} ] && [ "$now" != "$4" ]; then exit 91; fi
        dir=${file%/*}
        mkdir -p -m 755 "$dir" || exit 1
        temp=$(mktemp "$dir/.sshelfy-XXXXXX") || exit 1
        trap 'rm -f "$temp"' EXIT
        if [ -e "$file" ]; then cp -p "$file" "$temp" || exit 1; else chmod 644 "$temp" || exit 1; fi
        cat > "$temp" || exit 1
        if [ "$(wc -c < "$temp")" -ne "$3" ]; then echo "The file did not arrive in full" >&2; exit 1; fi
        mv -f "$temp" "$file" || exit 1
        trap - EXIT
        echo {{SavedMark}}
        systemctl daemon-reload || exit 1
        if command -v systemd-analyze >/dev/null 2>&1; then systemd-analyze verify --man=no "$5" 2>&1; fi
        exit 0
        """;

    /// <summary>Where the administrator's own settings for a service go; they win over those of the package.</summary>
    public static string OverridePath(string service) => $"/etc/systemd/system/{service}.d/override.conf";

    public static string Read(string service) => Script(ReadScript, service, OverridePath(service));

    /// <summary>The file of the service first, then those with further settings, in the order systemd names them.</summary>
    public static IReadOnlyList<UnitFile> ParseRead(string output)
    {
        var files = new List<UnitFile>();
        string? path = null;
        foreach (var line in output.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.StartsWith("file=", StringComparison.Ordinal))
            {
                path = line["file=".Length..];
                continue;
            }

            if (path is null || files.Any(f => f.Path == path))
                continue;
            if (line.StartsWith("data=", StringComparison.Ordinal))
            {
                var content = new byte[line.Length];
                if (Convert.TryFromBase64String(line["data=".Length..], content, out var length))
                    files.Add(new UnitFile(path, content[..length], Exists: true));
            }
            else if (line is "denied=1" or "missing=1")
            {
                files.Add(new UnitFile(path, null, Exists: line == "denied=1"));
            }
        }

        return files;
    }

    /// <summary>
    /// Replaces a unit file and has systemd read it. Needs root, and <see cref="WriteInput"/> with the same marker on
    /// standard input. The service itself goes on with its old settings until it is restarted.
    /// </summary>
    /// <param name="marker">A random word, so that no other line can be taken for it.</param>
    /// <param name="version">The version that was edited (<see cref="UnitFile.Version"/>); null overwrites whatever is there.</param>
    /// <param name="mainPath">The file of the service itself, to have systemd check it with all its settings.</param>
    public static string Write(string service, string path, int length, string? version, string mainPath, string marker) =>
        Script(WriteScript, marker, path, length.ToString(System.Globalization.CultureInfo.InvariantCulture), version ?? AnyVersion,
            // The file of a template such as getty@.service is checked as the instance it is used for.
            mainPath[..(mainPath.LastIndexOf('/') + 1)] + service);

    public static string WriteInput(string marker, string content) => marker + "\n" + content;

    public static UnitFileSave ParseWrite(SshCommandResult result, string service)
    {
        var lines = result.Output.Split('\n').Select(l => l.Trim()).ToList();
        if (!lines.Contains(SavedMark))
            return new UnitFileSave(result.ExitCode == ChangedExitCode ? UnitFileSaveResult.Changed : UnitFileSaveResult.Failed, []);

        // The check also looks at everything the service depends on; what is wrong there is no news about this file.
        // A template's file is named without the instance.
        var at = service.IndexOf('@');
        var name = at < 0 ? service : service[..(at + 1)];
        var problems = lines.SkipWhile(l => l != SavedMark).Skip(1).Where(l => l.Contains(name, StringComparison.Ordinal));
        if (result.ExitCode != 0)
            problems = problems.Concat(result.Error.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
        return new UnitFileSave(UnitFileSaveResult.Saved, [.. problems.Distinct()]);
    }

    public static string VersionOf(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static string Script(string script, params string[] arguments) =>
        new StringBuilder("sh -c ").Append(StartupScript.Quote(script.ReplaceLineEndings("\n"))).Append(" sh ")
            .AppendJoin(' ', arguments.Select(StartupScript.Quote)).ToString();
}
