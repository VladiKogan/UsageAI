using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace UsageAI.Services;

/// <summary>
/// The dashboard's Sign in and Settings' Re-authenticate: opens a terminal window that runs the
/// provider's official login (<c>claude auth login --claudeai</c>, <c>codex login</c>,
/// <c>copilot login</c>, <c>agy login</c>), for Claude and Codex
/// in the account's own folder. The person signs in there and in the browser; UsageAI only starts
/// it and learns when the window has closed.
/// </summary>
internal static partial class LoginTerminal
{
    /// <summary>
    /// Starts the window and returns a task that ends when it closes; null when Windows could not
    /// start it. Replaceable, so no check opens a terminal or signs anything in.
    /// </summary>
    internal static Func<ProcessStartInfo, Task?> Opener
    {
        get;
        set
        {
            field = value;
            lock (Running)
            {
                Running.Clear();
            }
        }
    } = OpenWindow;

    /// <summary>
    /// The sign-in window open for each login folder. A second click gives back the one that is
    /// open: two logins at once would compete to write the same folder.
    /// </summary>
    private static readonly Dictionary<string, Task> Running = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._+-]*@[A-Za-z0-9][A-Za-z0-9.-]*(?=\z| \()", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingEmail();

    /// <summary>
    /// Opens the sign-in for <paramref name="folder"/>, or for the main login's standard folder when
    /// null (Copilot and Gemini have one login each). Null when there is no CLI to run or no window opened, for the caller to show the
    /// command instead.
    /// </summary>
    public static Task? Open(string providerId, string? folder, string? person)
    {
        var login = $"{providerId}|{folder}";
        lock (Running)
        {
            if (Running.TryGetValue(login, out var open) && !open.IsCompleted)
            {
                return open;
            }

            Running.Remove(login);
            if (Start(providerId, folder, person) is not { } closed)
            {
                return null;
            }

            Running[login] = closed;
            return closed;
        }
    }

    private static Task? Start(string providerId, string? folder, string? person)
    {
        try
        {
            var login = providerId.ToLowerInvariant() switch
            {
                AccountDiscovery.CodexProviderId => CodexUsageClient.CreateLoginStartInfo(folder),
                AccountDiscovery.ClaudeProviderId => ClaudeCodeUsageClient.CreateLoginStartInfo(folder, EmailOf(person)),
                "copilot" => GitHubCopilotUsageClient.CreateLoginStartInfo(),
                "gemini" => AgyUsageProbe.CreateLoginStartInfo(),
                _ => null,
            };
            return login is not null && InTerminal(login) is { } startInfo ? Opener(startInfo) : null;
        }
        catch (CodexUsageException)
        {
            return null;
        }
    }

    /// <summary>
    /// The email at the start of a person's description ("me@example.com (Team)"), for the login page
    /// to fill in. Only plain address characters pass: it comes from a login folder's own files and
    /// ends up on a command line.
    /// </summary>
    internal static string? EmailOf(string? person) =>
        person is { Length: <= 320 } && LeadingEmail().Match(person) is { Success: true } match ? match.Value : null;

    /// <summary>
    /// The same command in a console window of its own, which closes when the sign-in succeeds and
    /// waits for a key when it fails, so the CLI's error can be read. Null when a part could not be
    /// quoted for cmd: inside quotes only <c>%</c> and <c>"</c> still mean something.
    /// </summary>
    internal static ProcessStartInfo? InTerminal(ProcessStartInfo login)
    {
        var parts = login.ArgumentList.Prepend(login.FileName).ToArray();
        if (parts.Any(part => part.Any(character => character is '"' or '%' || char.IsControl(character))))
        {
            return null;
        }

        // /d skips AutoRun, /v:off keeps ! literal, and /s strips exactly the outer pair of quotes.
        var command = new StringBuilder("/d /v:off /s /c \"")
            .AppendJoin(' ', parts.Select(part => $"\"{part}\""))
            .Append(" || pause\"");
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = command.ToString(),
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = login.WorkingDirectory,
        };
        startInfo.Environment.Clear();
        foreach (var (name, value) in login.Environment)
        {
            startInfo.Environment[name] = value;
        }

        // Set for children whose output UsageAI reads; a person reads this one.
        startInfo.Environment.Remove("NO_COLOR");
        return startInfo;
    }

    private static Task? OpenWindow(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo) is { } process ? WaitAsync(process) : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task WaitAsync(Process process)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
        }
    }
}
