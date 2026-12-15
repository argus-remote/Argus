using System.Security.Cryptography;
using System.Text;

namespace RemoteAdmin.Server;

/// <summary>RFC 6238 time-based one-time passwords (SHA-1, 30 s, 6 digits) for authenticator apps.</summary>
public static class Totp
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateSecret() => Base32Encode(RandomNumberGenerator.GetBytes(20));

    public static string Compute(string secret, DateTimeOffset? at = null)
    {
        var key = Base32Decode(secret);
        var counter = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds() / 30;
        var counterBytes = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian)
        {
            Array.Reverse(counterBytes);
        }

        var hash = HMACSHA1.HashData(key, counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                     | (hash[offset + 1] << 16)
                     | (hash[offset + 2] << 8)
                     | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>Accepts the code for the current 30 s step, plus one step of clock tolerance.</summary>
    public static bool Validate(string secret, string code, DateTimeOffset? at = null)
    {
        code = (code ?? "").Replace(" ", "").Trim();
        if (code.Length != 6 || string.IsNullOrWhiteSpace(secret))
        {
            return false;
        }

        var now = at ?? DateTimeOffset.UtcNow;
        for (var offset = -1; offset <= 1; offset++)
        {
            if (string.Equals(Compute(secret, now.AddSeconds(offset * 30)), code, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string GetOtpAuthUrl(string secret, string account = "dashboard") =>
        $"otpauth://totp/Argus:{account}?secret={secret}&issuer=Argus&digits=6&period=30";

    private static string Base32Encode(byte[] data)
    {
        var result = new StringBuilder((data.Length + 4) / 5 * 8);
        int buffer = 0, bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                result.Append(Alphabet[(buffer >> (bitsLeft - 5)) & 0x1F]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            result.Append(Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return result.ToString();
    }

    private static byte[] Base32Decode(string text)
    {
        text = text.Trim().TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bitsLeft = 0;
        foreach (var c in text)
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0)
            {
                continue;
            }

            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                output.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return output.ToArray();
    }
}
