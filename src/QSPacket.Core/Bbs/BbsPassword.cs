using System.Security.Cryptography;

namespace QSPacket.Core.Bbs;

/// <summary>
/// The password a caller may set on their own mailbox profile.
/// <para>
/// A call sign on AX.25 says which station a link came from, and no more. It is
/// not a secret: anyone who knows a call sign can type it into a telnet console
/// or claim it on a radio. A mailbox password is what stops a stranger reading
/// someone else's mail, so it is the password's job, not the call sign's.
/// </para>
/// <para>
/// The board never stores the password. It stores a PBKDF2-SHA256 hash, with a
/// random salt and an iteration count, in a form that names its own algorithm so
/// a later change stays readable. A slow hash is the point: a copied user list
/// gives an attacker nothing to try quickly.
/// </para>
/// </summary>
public static class BbsPassword
{
    /// <summary>Shortest password the board accepts. Long enough to be a secret.</summary>
    public const int MinimumLength = 4;

    private const string Prefix = "pbkdf2-sha256";

    /// <summary>
    /// Deliberately slow. A mailbox password is typed a few times a day, so the
    /// board can afford a hash that costs an attacker the same per guess.
    /// </summary>
    private const int Iterations = 210_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>True for a value this class wrote, so an empty field and a hash differ.</summary>
    public static bool IsHash(string value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix + "$", StringComparison.Ordinal);

    /// <summary>Hashes a password for storage. The password itself is not kept.</summary>
    public static string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, HashAlgorithmName.SHA256, HashBytes);

        return $"{Prefix}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>
    /// Checks a typed password against a stored hash. A missing or damaged hash
    /// answers false, so a broken record locks the mailbox rather than opening it.
    /// </summary>
    public static bool Verify(string stored, string supplied)
    {
        if (!IsHash(stored) || supplied is null) return false;

        string[] parts = stored.Split('$');
        if (parts.Length != 4) return false;

        if (!int.TryParse(parts[1], out int iterations) || iterations < 1) return false;

        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        if (salt.Length == 0 || expected.Length == 0) return false;

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(
            supplied, salt, iterations, HashAlgorithmName.SHA256, expected.Length);

        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
