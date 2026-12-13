using Konscious.Security.Cryptography;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LuxDsp.Server.Security;

/// <summary>
/// Argon2id password hashes in PHC string format, <c>$argon2id$v=19$m=…,t=…,p=…$salt$hash</c>, with the
/// parameters and the encoding the sessions file has always held
/// </summary>
public static class PasswordHash
{
    #region Constants

    /// <summary>
    /// Memory cost of a new hash, in KiB
    /// </summary>
    private const int MemoryKib = 19456;

    /// <summary>
    /// Iterations of a new hash
    /// </summary>
    private const int Iterations = 2;

    /// <summary>
    /// Lanes of a new hash
    /// </summary>
    private const int Lanes = 1;

    /// <summary>
    /// Bytes of the salt of a new hash
    /// </summary>
    private const int SaltBytes = 16;

    /// <summary>
    /// Bytes of a new hash
    /// </summary>
    private const int HashBytes = 32;

    #endregion

    #region Public methods

    /// <summary>
    /// The hash of the password given in the environment: <paramref name="saved"/> while the password still matches
    /// it, so that the saved sessions stay open, otherwise a new one with a random salt
    /// </summary>
    /// <param name="password">The password of the environment</param>
    /// <param name="saved">The hash the sessions file holds, if any</param>
    /// <returns>The PHC string of the hash</returns>
    public static string ForEnvironment(string password, string? saved)
    {
        if (saved is not null && Matches(saved, password))
            return saved;

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Compute(password, salt, MemoryKib, Iterations, Lanes, HashBytes);
        // Base64 without padding, as PHC strings write it
        string encodedSalt = Convert.ToBase64String(salt).TrimEnd('=');
        string encodedHash = Convert.ToBase64String(hash).TrimEnd('=');
        return $"$argon2id$v=19$m={MemoryKib},t={Iterations},p={Lanes}${encodedSalt}${encodedHash}";
    }

    /// <summary>
    /// Whether <paramref name="password"/> matches <paramref name="hash"/>; a hash that cannot be read matches nothing
    /// </summary>
    /// <param name="hash">The PHC string of the hash</param>
    /// <param name="password">The password to check</param>
    /// <returns>Whether the password matches</returns>
    public static bool Matches(string hash, string password)
    {
        // "", "argon2id", "v=19", "m=…,t=…,p=…", salt, hash
        string[] fields = hash.Split('$');
        if (fields.Length != 6 || fields[0].Length != 0 || fields[1] != "argon2id" || fields[2] != "v=19")
            return false;
        string salt = fields[4];
        string expected = fields[5];

        Dictionary<string, int> values = new Dictionary<string, int>();
        foreach (string parameter in fields[3].Split(','))
        {
            string[] pair = parameter.Split('=', 2);
            if (pair.Length != 2 || !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out int value))
                return false;
            values[pair[0]] = value;
        }
        if (!values.TryGetValue("m", out int memory) || !values.TryGetValue("t", out int iterations)
            || !values.TryGetValue("p", out int lanes))
        {
            return false;
        }

        byte[] saltBytes;
        byte[] expectedBytes;
        // Base64 written without padding
        try
        {
            saltBytes = Convert.FromBase64String(salt.PadRight((salt.Length + 3) / 4 * 4, '='));
            expectedBytes = Convert.FromBase64String(expected.PadRight((expected.Length + 3) / 4 * 4, '='));
        }
        catch (FormatException)
        {
            return false;
        }
        byte[] actual = Compute(password, saltBytes, memory, iterations, lanes, expectedBytes.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expectedBytes);
    }

    #endregion

    #region Private methods

    /// <summary>
    /// The Argon2id hash of <paramref name="password"/>
    /// </summary>
    /// <param name="password">The password</param>
    /// <param name="salt">The salt</param>
    /// <param name="memoryKib">The memory cost, in KiB</param>
    /// <param name="iterations">The iterations</param>
    /// <param name="lanes">The lanes</param>
    /// <param name="length">The bytes of the hash</param>
    /// <returns>The hash</returns>
    private static byte[] Compute(string password, byte[] salt, int memoryKib, int iterations, int lanes, int length)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            using Argon2id argon = new Argon2id(bytes)
            {
                Salt = salt,
                MemorySize = memoryKib,
                Iterations = iterations,
                DegreeOfParallelism = lanes,
            };
            return argon.GetBytes(length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    #endregion
}
