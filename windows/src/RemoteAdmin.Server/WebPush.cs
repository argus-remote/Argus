using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteAdmin.Server;

/// <summary>URL-safe base64 without padding, as used by the Web Push protocol.</summary>
public static class Base64Url
{
    public static string Encode(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        text = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
        return Convert.FromBase64String(text);
    }
}

/// <summary>
/// Web Push message encryption (RFC 8188 / RFC 8291) and VAPID authentication
/// (RFC 8292), implemented with the .NET crypto primitives only.
/// </summary>
public static class WebPush
{
    /// <summary>Browser push subscription: endpoint plus the user agent keys.</summary>
    public sealed record Subscription(string Endpoint, string P256dh, string Auth);

    public const string Subject = "mailto:argus@example.com";

    /// <summary>
    /// Encrypts one push message. Salt and ephemeral key are injectable so the
    /// RFC 8291 test vector can be reproduced exactly.
    /// </summary>
    public static byte[] Encrypt(
        byte[] userPublicKey,
        byte[] authSecret,
        byte[] payload,
        byte[]? salt = null,
        ECParameters? ephemeral = null)
    {
        if (userPublicKey.Length != 65 || userPublicKey[0] != 4)
        {
            throw new ArgumentException("Invalid user agent public key", nameof(userPublicKey));
        }

        if (authSecret.Length != 16)
        {
            throw new ArgumentException("Invalid authentication secret", nameof(authSecret));
        }

        using var sender = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        if (ephemeral is { } parameters)
        {
            sender.ImportParameters(parameters);
        }

        var senderPublic = ExportPublic(sender.ExportParameters(false));
        using var receiver = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = userPublicKey[1..33],
                Y = userPublicKey[33..65]
            }
        });
        var sharedSecret = sender.DeriveRawSecretAgreement(receiver.PublicKey);
        salt ??= RandomNumberGenerator.GetBytes(16);

        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), userPublicKey, senderPublic);
        var inputKeyingMaterial = HKDF.DeriveKey(HashAlgorithmName.SHA256, sharedSecret, 32, authSecret, keyInfo);
        var pseudoRandomKey = HKDF.Extract(HashAlgorithmName.SHA256, inputKeyingMaterial, salt);
        var contentKey = HKDF.Expand(HashAlgorithmName.SHA256, pseudoRandomKey, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, pseudoRandomKey, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));

        // Single record: payload followed by the 0x02 padding delimiter.
        var record = new byte[payload.Length + 1];
        payload.CopyTo(record, 0);
        record[^1] = 2;
        var ciphertext = new byte[record.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(contentKey, 16))
        {
            aes.Encrypt(nonce, record, ciphertext, tag);
        }

        const uint recordSize = 4096;
        var body = new byte[16 + 4 + 1 + 65 + ciphertext.Length + 16];
        salt.CopyTo(body, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(16), recordSize);
        body[20] = 65;
        senderPublic.CopyTo(body, 21);
        ciphertext.CopyTo(body, 86);
        tag.CopyTo(body, 86 + ciphertext.Length);
        return body;
    }

    public static byte[] ExportPublic(ECParameters parameters) =>
        Concat(new byte[] { 4 }, parameters.Q.X!, parameters.Q.Y!);

    /// <summary>Posts an encrypted notification to the push service.</summary>
    public static async Task<HttpStatusCode> SendAsync(
        HttpClient http,
        VapidKeys keys,
        Subscription subscription,
        string payload,
        string subject = Subject,
        CancellationToken cancellationToken = default)
    {
        var body = Encrypt(
            Base64Url.Decode(subscription.P256dh),
            Base64Url.Decode(subscription.Auth),
            Encoding.UTF8.GetBytes(payload));
        using var request = new HttpRequestMessage(HttpMethod.Post, subscription.Endpoint)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("TTL", "3600");
        request.Headers.TryAddWithoutValidation("Urgency", "normal");
        request.Headers.TryAddWithoutValidation("Authorization", keys.CreateAuthorization(subscription.Endpoint, subject));
        using var response = await http.SendAsync(request, cancellationToken);
        return response.StatusCode;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }

        return result;
    }
}

/// <summary>VAPID application server key pair, persisted next to the server configuration.</summary>
public sealed class VapidKeys : IDisposable
{
    private readonly ECDsa _key;

    private VapidKeys(ECDsa key)
    {
        _key = key;
        PublicKey = Base64Url.Encode(WebPush.ExportPublic(key.ExportParameters(false)));
    }

    /// <summary>Uncompressed P-256 public point, base64url (sent to the browser).</summary>
    public string PublicKey { get; }

    public static VapidKeys Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    public static VapidKeys LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                var publicKey = Base64Url.Decode(document.RootElement.GetProperty("publicKey").GetString() ?? "");
                var privateKey = Base64Url.Decode(document.RootElement.GetProperty("privateKey").GetString() ?? "");
                var key = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    D = privateKey,
                    Q = new ECPoint
                    {
                        X = publicKey[1..33],
                        Y = publicKey[33..65]
                    }
                });
                return new VapidKeys(key);
            }
            catch
            {
                // Corrupt or incomplete file: regenerate below.
            }
        }

        var created = Create();
        created.Save(path);
        return created;
    }

    public void Save(string path)
    {
        var parameters = _key.ExportParameters(true);
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["publicKey"] = PublicKey,
            ["privateKey"] = Base64Url.Encode(parameters.D!)
        }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
    }

    /// <summary>Builds the <c>vapid t=..., k=...</c> Authorization header value.</summary>
    public string CreateAuthorization(string endpoint, string subject)
    {
        var audience = new Uri(endpoint).GetLeftPart(UriPartial.Authority);
        var header = Base64Url.Encode(Encoding.UTF8.GetBytes("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"));
        var claims = Base64Url.Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience,
            ["exp"] = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(),
            ["sub"] = subject
        }));
        var signingInput = Encoding.ASCII.GetBytes(header + "." + claims);
        var signature = _key.SignData(signingInput, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return "vapid t=" + header + "." + claims + "." + Base64Url.Encode(signature) + ", k=" + PublicKey;
    }

    public void Dispose() => _key.Dispose();
}

/// <summary>Push subscriptions stored in a JSON file next to the server executable.</summary>
public static class PushStore
{
    private static readonly object Gate = new();

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "push-subscriptions.json");

    public static IReadOnlyList<WebPush.Subscription> Load()
    {
        lock (Gate)
        {
            if (!File.Exists(FilePath))
            {
                return Array.Empty<WebPush.Subscription>();
            }

            try
            {
                return JsonSerializer.Deserialize<WebPush.Subscription[]>(File.ReadAllText(FilePath))
                       ?? Array.Empty<WebPush.Subscription>();
            }
            catch
            {
                return Array.Empty<WebPush.Subscription>();
            }
        }
    }

    public static void Add(WebPush.Subscription subscription)
    {
        lock (Gate)
        {
            var list = Load().Where(item => item.Endpoint != subscription.Endpoint).ToList();
            list.Add(subscription);
            Save(list);
        }
    }

    public static bool Remove(string endpoint)
    {
        lock (Gate)
        {
            var list = Load().ToList();
            var removed = list.RemoveAll(item => item.Endpoint == endpoint) > 0;
            Save(list);
            return removed;
        }
    }

    private static void Save(IReadOnlyList<WebPush.Subscription> list) =>
        File.WriteAllText(FilePath, JsonSerializer.Serialize(list, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
}
