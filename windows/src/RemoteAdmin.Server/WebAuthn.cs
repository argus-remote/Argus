using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>
/// Minimal WebAuthn (passkeys) support for the dashboard: ES256 credentials,
/// attestation "none", user presence verification. CBOR is decoded locally.
/// </summary>
public static class WebAuthn
{
    public sealed record ClientData(string Type, string Challenge, string Origin);

    public sealed record AuthenticatorData(byte[] RpIdHash, byte Flags, uint SignCount, byte[]? CredentialId, byte[]? CoseKey);

    // ------------------------------------------------------------------ CBOR

    private static object? ReadCbor(byte[] data, ref int offset)
    {
        if (offset >= data.Length)
        {
            throw new FormatException("Truncated CBOR");
        }

        var initial = data[offset++];
        var major = initial >> 5;
        var additional = initial & 0x1F;
        long value;
        switch (additional)
        {
            case < 24:
                value = additional;
                break;
            case 24:
                value = data[offset++];
                break;
            case 25:
                value = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                break;
            case 26:
                value = ((long)data[offset] << 24) | ((long)data[offset + 1] << 16) | ((long)data[offset + 2] << 8) | data[offset + 3];
                offset += 4;
                break;
            case 27:
                value = 0;
                for (var index = 0; index < 8; index++)
                {
                    value = (value << 8) | data[offset++];
                }

                break;
            default:
                throw new FormatException("Unsupported CBOR length");
        }

        switch (major)
        {
            case 0:
                return value;
            case 1:
                return -1 - value;
            case 2:
            {
                var bytes = data.AsSpan(offset, (int)value).ToArray();
                offset += (int)value;
                return bytes;
            }
            case 3:
            {
                var text = Encoding.UTF8.GetString(data, offset, (int)value);
                offset += (int)value;
                return text;
            }
            case 4:
            {
                var list = new List<object?>();
                for (var index = 0; index < value; index++)
                {
                    list.Add(ReadCbor(data, ref offset));
                }

                return list;
            }
            case 5:
            {
                var map = new Dictionary<object, object?>();
                for (var index = 0; index < value; index++)
                {
                    var key = ReadCbor(data, ref offset);
                    var item = ReadCbor(data, ref offset);
                    map[key!] = item;
                }

                return map;
            }
            case 7:
                return additional switch
                {
                    20 => false,
                    21 => true,
                    22 => null,
                    _ => value
                };
            default:
                throw new FormatException("Unsupported CBOR major type");
        }
    }

    public static Dictionary<object, object?> DecodeCborMap(byte[] data)
    {
        var offset = 0;
        return ReadCbor(data, ref offset) as Dictionary<object, object?>
               ?? throw new FormatException("Expected a CBOR map");
    }

    // ------------------------------------------------------------------ parsing

    public static ECDsa ParseCoseKey(byte[] cose)
    {
        var map = DecodeCborMap(cose);
        long Number(long key) => map.TryGetValue(key, out var value) && value is long number
            ? number
            : throw new FormatException("Missing COSE field " + key);
        if (Number(1) != 2) throw new FormatException("Only EC2 keys are supported");
        if (Number(3) != -7) throw new FormatException("Only ES256 is supported");
        if (Number(-1L) != 1) throw new FormatException("Only P-256 is supported");
        var x = map[-2L] as byte[] ?? throw new FormatException("Missing COSE x");
        var y = map[-3L] as byte[] ?? throw new FormatException("Missing COSE y");
        return ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = x, Y = y }
        });
    }

    public static AuthenticatorData ParseAuthenticatorData(byte[] data)
    {
        if (data.Length < 37)
        {
            throw new FormatException("Authenticator data too short");
        }

        var rpIdHash = data[..32];
        var flags = data[32];
        var signCount = (uint)((data[33] << 24) | (data[34] << 16) | (data[35] << 8) | data[36]);
        byte[]? credentialId = null;
        byte[]? coseKey = null;
        if ((flags & 0x40) != 0)
        {
            var offset = 37 + 16;
            if (offset + 2 > data.Length)
            {
                throw new FormatException("Truncated attested credential data");
            }

            var length = (data[offset] << 8) | data[offset + 1];
            offset += 2;
            if (offset + length > data.Length)
            {
                throw new FormatException("Truncated credential id");
            }

            credentialId = data[offset..(offset + length)];
            offset += length;
            coseKey = data[offset..];
        }

        return new AuthenticatorData(rpIdHash, flags, signCount, credentialId, coseKey);
    }

    public static ClientData ParseClientData(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        return new ClientData(
            document.RootElement.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
            document.RootElement.TryGetProperty("challenge", out var challenge) ? challenge.GetString() ?? "" : "",
            document.RootElement.TryGetProperty("origin", out var origin) ? origin.GetString() ?? "" : "");
    }

    private static byte[] HashRpId(string rpId) => SHA256.HashData(Encoding.UTF8.GetBytes(rpId));

    // ------------------------------------------------------------------ verification

    public static (byte[] CredentialId, ECDsa PublicKey) VerifyRegistration(
        byte[] clientDataJson,
        byte[] attestationObject,
        string expectedChallenge,
        string expectedOrigin,
        string rpId)
    {
        var clientData = ParseClientData(clientDataJson);
        if (clientData.Type != "webauthn.create") throw new InvalidOperationException("Wrong client data type");
        if (clientData.Challenge != expectedChallenge) throw new InvalidOperationException("Wrong challenge");
        if (!string.Equals(clientData.Origin, expectedOrigin, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Wrong origin");

        var attestation = DecodeCborMap(attestationObject);
        if (attestation["authData"] is not byte[] authData) throw new FormatException("Missing authData");
        var parsed = ParseAuthenticatorData(authData);
        if (!parsed.RpIdHash.SequenceEqual(HashRpId(rpId))) throw new InvalidOperationException("Wrong RP ID");
        if ((parsed.Flags & 0x01) == 0) throw new InvalidOperationException("User presence missing");
        if ((parsed.Flags & 0x40) == 0 || parsed.CredentialId is null || parsed.CoseKey is null) throw new InvalidOperationException("No attested credential");
        return (parsed.CredentialId, ParseCoseKey(parsed.CoseKey));
    }

    public static uint VerifyAssertion(
        byte[] clientDataJson,
        byte[] authenticatorData,
        byte[] signature,
        string expectedChallenge,
        string expectedOrigin,
        string rpId,
        ECDsa publicKey,
        uint storedSignCount)
    {
        var clientData = ParseClientData(clientDataJson);
        if (clientData.Type != "webauthn.get") throw new InvalidOperationException("Wrong client data type");
        if (clientData.Challenge != expectedChallenge) throw new InvalidOperationException("Wrong challenge");
        if (!string.Equals(clientData.Origin, expectedOrigin, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Wrong origin");

        var parsed = ParseAuthenticatorData(authenticatorData);
        if (!parsed.RpIdHash.SequenceEqual(HashRpId(rpId))) throw new InvalidOperationException("Wrong RP ID");
        if ((parsed.Flags & 0x01) == 0) throw new InvalidOperationException("User presence missing");

        var signed = new byte[authenticatorData.Length + 32];
        authenticatorData.CopyTo(signed, 0);
        SHA256.HashData(clientDataJson).CopyTo(signed, authenticatorData.Length);
        if (!publicKey.VerifyData(signed, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
        {
            throw new InvalidOperationException("Invalid signature");
        }

        if (parsed.SignCount != 0 && storedSignCount != 0 && parsed.SignCount <= storedSignCount)
        {
            throw new InvalidOperationException("Replayed assertion");
        }

        return parsed.SignCount;
    }
}

/// <summary>Passkey credentials stored next to the server configuration.</summary>
public static class PasskeyStore
{
    public sealed record Entry(string Id, string Name, string X, string Y, uint SignCount, long Created);

    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "passkeys.json");

    public static Entry[] Load()
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath))
            {
                return Array.Empty<Entry>();
            }

            try
            {
                return JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(FilePath), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                       ?? Array.Empty<Entry>();
            }
            catch
            {
                return Array.Empty<Entry>();
            }
        }
    }

    public static bool Add(Entry entry)
    {
        lock (Gate)
        {
            var list = Load().Where(item => item.Id != entry.Id).ToList();
            list.Add(entry);
            Save(list);
            return true;
        }
    }

    public static bool Remove(string id)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            var removed = list.RemoveAll(item => item.Id == id) > 0;
            Save(list);
            return removed;
        }
    }

    public static void UpdateSignCount(string id, uint signCount)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            var index = list.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return;
            }

            list[index] = list[index] with { SignCount = signCount };
            Save(list);
        }
    }

    private static void Save(IReadOnlyList<Entry> list) =>
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
}
