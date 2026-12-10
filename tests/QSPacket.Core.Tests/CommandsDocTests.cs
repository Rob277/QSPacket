using System.Text;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The command reference in docs/commands.md is generated from the same lists
/// HELP prints. This test keeps the two from drifting: change a command, and
/// the test fails until the file is regenerated.
/// </summary>
public sealed class CommandsDocTests
{
    private const string AppsPlaceholder = "Apps: <the aliases you configure>";

    [Fact]
    public void The_command_reference_matches_the_command_server()
    {
        string expected = Render();
        string path = Path.Combine(RepoRoot(), "docs", "commands.md");
        string actual = File.ReadAllText(path);

        if (Environment.GetEnvironmentVariable("QSPACKET_WRITE_DOCS") == "1")
        {
            File.WriteAllText(path, expected);
            return;
        }

        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// The whole file, so the prose around the list is checked too. The list
    /// sits between the first and the last fence.
    /// </summary>
    private static string Render()
    {
        var text = new StringBuilder();
        AppendLineFixed(text, "# Node command reference");
        AppendLineFixed(text);
        AppendLineFixed(text, "This file is generated from the command server. Do not edit it by hand.");
        AppendLineFixed(text);
        AppendLineFixed(text, "`HELP` at the node prompt prints exactly the list below. The `Apps:` line");
        AppendLineFixed(text, "depends on your configuration: it names the aliases you gave your applications");
        AppendLineFixed(text, "(BBS, chat, RMS and so on), so the line in this file is a placeholder.");
        AppendLineFixed(text);
        AppendLineFixed(text, "BBS commands and forwarding commands have their own table in the README.");
        AppendLineFixed(text);
        AppendLineFixed(text, "```");
        foreach (var line in NodeCommandServer.HelpBeforeApps)
        {
            AppendLineFixed(text, line);
        }

        AppendLineFixed(text, AppsPlaceholder);

        foreach (var line in NodeCommandServer.HelpAfterApps)
        {
            AppendLineFixed(text, line);
        }

        AppendLineFixed(text, "```");
        AppendLineFixed(text);
        AppendLineFixed(text, "To regenerate it after a command change, run the test with the write flag set,");
        AppendLineFixed(text, "then commit the file:");
        AppendLineFixed(text);
        AppendLineFixed(text, "```");
        AppendLineFixed(text, "QSPACKET_WRITE_DOCS=1 dotnet test tests/QSPacket.Core.Tests --filter CommandsDoc");
        AppendLineFixed(text, "```");
        return text.ToString();
    }

    // Fixed line endings: the file is committed as LF and CI runs on Linux,
    // so Environment.NewLine would make the expected text differ by platform.
    private static StringBuilder AppendLineFixed(StringBuilder text, string line = "") =>
        text.Append(line).Append((char)10);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "QSPacket.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
