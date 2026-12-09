using System.Text.RegularExpressions;

namespace QSPacket.Core.Node;

/// <summary>
/// Removes secrets from text that leaves this computer: a log file a sysop
/// sends you, or a diagnostics file.
/// <para>
/// The Winlink password, the RMS telnet password and the sysop password live in
/// the configuration
/// because the gateway has to read them. Nothing else needs to see them, so
/// anywhere the configuration or a console line is copied out, the value is
/// replaced with a marker. The marker says a value was set, because "empty" and
/// "set" are very different answers when a login fails.
/// </para>
/// </summary>
public static partial class SecretRedaction
{
    /// <summary>Shown in place of a secret that is present.</summary>
    public const string Marker = "(hidden)";

    /// <summary>
    /// Config keys whose value is a secret. Written as KEY=value in the file,
    /// so the value runs to the end of the line.
    /// </summary>
    private static readonly string[] SecretKeys =
    [
        "CMSPASSWORD",
        "RMSTELNETPASSWORD",
        "APRSISPASSCODE",
        "SYSOPPASSWORD",
    ];

    /// <summary>
    /// A whole config line. The value runs to the end of the line, which is how
    /// the file writes it, so a value with spaces is removed in full. Only
    /// spaces and tabs are allowed around the key, or the match would run on
    /// into the next line.
    /// </summary>
    [GeneratedRegex(
        @"^[ \t]*(?<key>(?:CMSPASSWORD|RMSTELNETPASSWORD|APRSISPASSCODE|SYSOPPASSWORD)[ \t]*=[ \t]*)(?<value>[^\r\n]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex SecretLine();

    /// <summary>
    /// The same key inside a sentence, as a console line may print it. The
    /// value cannot be told from the words after it, so one word is removed.
    /// </summary>
    [GeneratedRegex(
        @"\b(?<key>CMSPASSWORD|RMSTELNETPASSWORD|APRSISPASSCODE|SYSOPPASSWORD)=(?<value>[^\s,;]+)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SecretInline();

    /// <summary>
    /// Replaces every secret's value with <see cref="Marker"/>, keeping the key
    /// and the layout so the result still reads like a configuration.
    /// </summary>
    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        string redacted = SecretInline().Replace(text, match =>
            match.Groups["key"].Value + "=" + Marker);

        return SecretLine().Replace(redacted, match =>
        {
            string value = match.Groups["value"].Value;

            // An empty value is not a secret; leave it empty so a sysop sees
            // that nothing is set.
            return value.Trim().Length == 0
                ? match.Value
                : match.Groups["key"].Value + Marker;
        });
    }

    /// <summary>True when the text holds a key whose value is a secret.</summary>
    public static bool ContainsSecret(string text) => SecretKeys.Any(key =>
        text.Contains(key + "=", StringComparison.OrdinalIgnoreCase));
}
