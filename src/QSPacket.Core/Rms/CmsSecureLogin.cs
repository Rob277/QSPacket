using System.Security.Cryptography;
using System.Text;

namespace QSPacket.Core.Rms;

/// <summary>
/// The Winlink secure-login challenge response.
/// <para>
/// The CMS sends <c>;PQ: &lt;challenge&gt;</c>; the client answers
/// <c>;PR: &lt;8 digits&gt;</c>, an MD5 over the challenge, the account password
/// and the fixed salt paclink-unix introduced. This is a direct port of
/// wl2k-go's <c>fbb/secure.go</c> (MIT), whose own test vectors are reproduced
/// in this project's tests. Do not substitute another hash or salt: the CMS
/// computes the expected value, so an invented one can never authenticate.
/// </para>
/// </summary>
public static class CmsSecureLogin
{
    /// <summary>
    /// The Winlink salt, as published in paclink-unix and carried by wl2k-go.
    /// </summary>
    private static readonly byte[] Salt =
    [
        77, 197, 101, 206, 190, 249,
        93, 200, 51, 243, 93, 237,
        71, 94, 239, 138, 68, 108,
        70, 185, 225, 137, 217, 16,
        51, 122, 193, 48, 194, 195,
        198, 175, 172, 169, 70, 84,
        61, 62, 104, 186, 114, 52,
        61, 168, 66, 129, 192, 208,
        187, 249, 232, 193, 41, 113,
        41, 45, 240, 16, 29, 228,
        208, 228, 61, 20,
    ];

    /// <summary>
    /// Computes the eight-digit response for one CMS challenge. The password is
    /// the account's Winlink password, not the API access key.
    /// </summary>
    public static string Response(string challenge, string password)
    {
        ArgumentNullException.ThrowIfNull(challenge);
        ArgumentNullException.ThrowIfNull(password);

        byte[] challengeBytes = Encoding.ASCII.GetBytes(challenge);
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);

        var payload = new byte[challengeBytes.Length + passwordBytes.Length + Salt.Length];
        challengeBytes.CopyTo(payload, 0);
        passwordBytes.CopyTo(payload, challengeBytes.Length);
        Salt.CopyTo(payload, challengeBytes.Length + passwordBytes.Length);

        byte[] sum = MD5.HashData(payload);

        // 30 bits: six from the fourth byte, then the first three bytes, most
        // significant first - exactly wl2k-go's int32 assembly.
        long value = sum[3] & 0x3f;

        for (int i = 2; i >= 0; i--)
            value = (value << 8) | sum[i];

        return value.ToString("D8")[^8..];
    }
}
