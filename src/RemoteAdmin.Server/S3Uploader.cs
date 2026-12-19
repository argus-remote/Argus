using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace RemoteAdmin.Server;

/// <summary>
/// Minimal S3 client (path-style, AWS Signature V4) without any SDK: uploads one file with
/// a single PUT. Used for captures and session exports when S3 is configured in server.json
/// (s3Endpoint, s3Bucket, s3AccessKey, s3SecretKey, optional s3Region).
/// </summary>
public static class S3Uploader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

    /// <summary>Endpoint, e.g. https://s3.amazonaws.com or http://minio:9000.</summary>
    public static string Endpoint { get; set; } = "";

    public static string Region { get; set; } = "us-east-1";

    public static string Bucket { get; set; } = "";

    public static string AccessKey { get; set; } = "";

    public static string SecretKey { get; set; } = "";

    public static bool IsConfigured =>
        Endpoint.Length > 0 && Bucket.Length > 0 && AccessKey.Length > 0 && SecretKey.Length > 0;

    /// <summary>Uploads one file to <paramref name="key"/> in the configured bucket.</summary>
    public static async Task UploadAsync(string filePath, string key, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("S3 is not configured (endpoint, bucket, access key, secret key).");
        }

        var endpoint = new Uri(Endpoint);
        var escapedKey = string.Join("/", key.Trim('/').Split('/').Select(Uri.EscapeDataString));
        var escapedBucket = Uri.EscapeDataString(Bucket);
        var canonicalPath = $"/{escapedBucket}/{escapedKey}";
        var uri = new Uri($"{endpoint.GetLeftPart(UriPartial.Authority)}{canonicalPath}");
        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        var payloadHash = await HashFileAsync(filePath, cancellationToken);
        var timestamp = DateTime.UtcNow;
        var amzDate = timestamp.ToString("yyyyMMdd'T'HHmmss'Z'");
        var dateStamp = timestamp.ToString("yyyyMMdd");

        // Canonical request: header names lower case and sorted, values trimmed.
        var canonicalHeaders = $"host:{host}\nx-amz-content-sha256:{payloadHash}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"PUT\n{canonicalPath}\n\n{canonicalHeaders}\n{signedHeaders}\n{payloadHash}";

        var scope = $"{dateStamp}/{Region}/s3/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{Sha256Hex(canonicalRequest)}";
        var signature = HmacHex(SigningKey(SecretKey, dateStamp, Region, "s3"), stringToSign);
        var authorization =
            $"AWS4-HMAC-SHA256 Credential={AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";

        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var request = new HttpRequestMessage(HttpMethod.Put, uri)
        {
            Content = new StreamContent(stream)
        };
        request.Content.Headers.ContentLength = stream.Length;
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        request.Headers.TryAddWithoutValidation("Authorization", authorization);

        using var response = await Http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"S3 upload failed ({(int)response.StatusCode}): {body}");
        }
    }

    private static async Task<string> HashFileAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)).ToLowerInvariant();
    }

    /// <summary>SHA-256 of a text, lower-case hex (part of the signature chain).</summary>
    public static string Sha256Hex(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>HMAC-SHA256 of a text with a binary key, lower-case hex.</summary>
    public static string HmacHex(byte[] key, string text) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>The AWS4 signing key: HMAC chain over date, region, service and "aws4_request".</summary>
    public static byte[] SigningKey(string secretKey, string dateStamp, string region, string service)
    {
        var date = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + secretKey), Encoding.UTF8.GetBytes(dateStamp));
        var regionKey = HMACSHA256.HashData(date, Encoding.UTF8.GetBytes(region));
        var serviceKey = HMACSHA256.HashData(regionKey, Encoding.UTF8.GetBytes(service));
        return HMACSHA256.HashData(serviceKey, Encoding.UTF8.GetBytes("aws4_request"));
    }
}
