using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// The assistant and the modem program the node starts.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> AssistantGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["LLMENABLED"] = (c, v, _) => c.LlmEnabled = ParseBool(v),
            ["LLMMODEL"] = (c, v, _) => c.LlmModelPath = v,
            // A bare name means "find it on PATH", which is how Dire Wolf is
            // installed on Linux and how most sysops start. A blank value is
            // the same as the default rather than an error: no soundcard port
            // can guess a program, so the name is the honest fallback.
            ["DIREWOLFPATH"] = (c, v, _) =>
                c.DireWolfPath = v.Trim().Length > 0 ? v.Trim() : "direwolf",
        };
}
