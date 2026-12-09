using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The password lives in the configuration because the gateway reads it, but it
/// must not leave this computer when a sysop sends a log or a diagnostics file.
/// </summary>
public class SecretRedactionTests
{
    [Fact]
    public void TheWinlinkPasswordIsReplacedAndTheRestIsKept()
    {
        string config = """
            NODECALL=GB7TST-7
            WINLINKRMS=1
            CMSPASSWORD=hunter2-and-a-long-one
            CMSPOLL=30
            """;

        string redacted = SecretRedaction.Redact(config);

        Assert.DoesNotContain("hunter2", redacted);
        Assert.Contains("CMSPASSWORD=(hidden)", redacted);

        // The keys around it are untouched, so the file still reads as a config.
        Assert.Contains("NODECALL=GB7TST-7", redacted);
        Assert.Contains("CMSPOLL=30", redacted);
    }

    /// <summary>
    /// An empty value is not a secret. Leaving it empty tells the sysop that
    /// nothing is set, which is the answer when a login is refused.
    /// </summary>
    [Fact]
    public void AnEmptyPasswordIsLeftEmpty()
    {
        string redacted = SecretRedaction.Redact("CMSPASSWORD=\nNODECALL=GB7TST");

        Assert.Contains("CMSPASSWORD=", redacted);
        Assert.DoesNotContain(SecretRedaction.Marker, redacted);
    }

    [Fact]
    public void TheTelnetPasswordIsReplacedToo()
    {
        string redacted = SecretRedaction.Redact("RMSTELNETPASSWORD=letmein\n");

        Assert.DoesNotContain("letmein", redacted);
        Assert.Contains("RMSTELNETPASSWORD=(hidden)", redacted);
    }

    [Fact]
    public void TextWithNoSecretIsUnchanged()
    {
        const string line = "BBS started: GB7TST-1 (BBS), 0 message(s) held";

        Assert.Equal(line, SecretRedaction.Redact(line));
        Assert.False(SecretRedaction.ContainsSecret(line));
    }

    [Fact]
    public void ADiagnosticsFileWithAConsoleCopyOfThePasswordIsCleaned()
    {
        string text = """
            ---- Configuration, secrets hidden ----
            CMSPASSWORD=(hidden)
            ---- Console ----
            Error: CMS login refused for CMSPASSWORD=oops-a-real-one
            """;

        string redacted = SecretRedaction.Redact(text);

        Assert.DoesNotContain("oops-a-real-one", redacted);
    }
}
