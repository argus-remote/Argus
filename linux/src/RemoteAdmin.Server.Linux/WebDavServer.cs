using System.Net;
using System.Text;
using System.Xml;
using RemoteAdmin.Shared;

namespace RemoteAdmin.Server;

/// <summary>
/// Read-only WebDAV endpoint on the loopback interface that exposes a remote folder
/// (through the agent), so it can be browsed or mounted by any WebDAV client.
/// </summary>
public sealed class WebDavServer : IDisposable
{
    private readonly AgentConnection _connection;
    private readonly HttpListener _listener = new();
    private readonly string _root;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;

    public WebDavServer(AgentConnection connection, int port, string root)
    {
        _connection = connection;
        _root = root;
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        Port = port;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    public int Port { get; }

    /// <summary>Remote folder exposed by this endpoint.</summary>
    public string Root => _root;

    public string Url => $"http://localhost:{Port}/";

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch
            {
                break;
            }

            _ = HandleAsync(context);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        var request = context.Request;
        var response = context.Response;
        try
        {
            var remotePath = MapPath(_root, request.Url?.AbsolutePath ?? "/");
            switch (request.HttpMethod.ToUpperInvariant())
            {
                case "OPTIONS":
                    response.AddHeader("DAV", "1");
                    response.AddHeader("Allow", "OPTIONS, PROPFIND, GET, HEAD");
                    response.StatusCode = 200;
                    break;

                case "PROPFIND":
                    await PropFindAsync(remotePath, request, response);
                    break;

                case "GET":
                case "HEAD":
                    await GetAsync(remotePath, request.HttpMethod.Equals("HEAD", StringComparison.OrdinalIgnoreCase), request, response);
                    break;

                default:
                    response.StatusCode = 405;
                    break;
            }
        }
        catch (Exception exception)
        {
            try
            {
                response.StatusCode = 500;
                var body = Encoding.UTF8.GetBytes(exception.Message);
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body);
            }
            catch
            {
                // Response already gone.
            }
        }
        finally
        {
            try
            {
                response.Close();
            }
            catch
            {
                // Already closed.
            }
        }
    }

    /// <summary>The remote root may be a Windows (\) or Linux (/) path: keep its separator.</summary>
    private char Separator => _root.Contains('\\') ? '\\' : '/';

    /// <summary>Maps the URL path onto the remote root, refusing traversal outside it.</summary>
    public static string MapPath(string root, string absolutePath)
    {
        var separator = root.Contains('\\') ? '\\' : '/';
        var relative = Uri.UnescapeDataString(absolutePath).Trim('/');
        if (relative.Length == 0)
        {
            return root;
        }

        var segments = relative.Split('/');
        if (segments.Any(segment => segment is ".." or "."))
        {
            throw new UnauthorizedAccessException("Path outside of the shared root.");
        }

        // On a Windows root, a segment with a drive or a backslash could escape the folder.
        if (separator == '\\' && segments.Any(segment => segment.Contains(':') || segment.Contains('\\')))
        {
            throw new UnauthorizedAccessException("Path outside of the shared root.");
        }

        return root.TrimEnd('/', '\\') + separator + string.Join(separator, segments);
    }

    private string Href(string fullPath, bool collection)
    {
        var rootTrimmed = _root.TrimEnd('/', '\\');
        var relative = fullPath.Length > rootTrimmed.Length ? fullPath[(rootTrimmed.Length + 1)..] : "";
        if (relative.Length == 0)
        {
            return "/";
        }

        var href = "/" + string.Join("/", relative.Split('/', '\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString));
        if (collection && !href.EndsWith('/'))
        {
            href += "/";
        }

        return href;
    }

    private async Task PropFindAsync(string remotePath, HttpListenerRequest request, HttpListenerResponse response)
    {
        var depth = request.Headers["Depth"] ?? "1";
        var entries = new List<(string FullPath, bool IsDirectory, long Size, DateTimeOffset Modified)>();

        var propertiesResponse = await _connection.RequestAsync(
            Commands.FileProperties, new { path = remotePath }, TimeSpan.FromSeconds(30));
        var properties = propertiesResponse.As<FilePropertiesDto>()
                         ?? throw new InvalidOperationException("Invalid properties response");
        entries.Add((remotePath, properties.IsDirectory, properties.Size, properties.Modified));

        if (properties.IsDirectory && !depth.Equals("0", StringComparison.Ordinal))
        {
            var listResponse = await _connection.RequestAsync(
                Commands.FileList, new { path = remotePath }, TimeSpan.FromSeconds(30));
            var list = listResponse.As<FileListDto>() ?? throw new InvalidOperationException("Invalid listing");
            entries.AddRange(list.Entries.Select(entry =>
                (remotePath.TrimEnd('/', '\\') + Separator + entry.Name, entry.IsDirectory, entry.Size, entry.Modified)));
        }

        response.StatusCode = 207;
        response.ContentType = "application/xml; charset=utf-8";
        using var writer = XmlWriter.Create(response.OutputStream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        writer.WriteStartDocument();
        writer.WriteStartElement("D", "multistatus", "DAV:");
        foreach (var (fullPath, isDirectory, size, modified) in entries)
        {
            var name = fullPath.Split('/', '\\').Last();
            writer.WriteStartElement("D", "response", "DAV:");
            writer.WriteElementString("D", "href", "DAV:", Href(fullPath, isDirectory));
            writer.WriteStartElement("D", "propstat", "DAV:");
            writer.WriteStartElement("D", "prop", "DAV:");
            writer.WriteElementString("D", "displayname", "DAV:", name);
            if (isDirectory)
            {
                writer.WriteStartElement("D", "resourcetype", "DAV:");
                writer.WriteElementString("D", "collection", "DAV:", "");
                writer.WriteEndElement();
            }
            else
            {
                writer.WriteElementString("D", "resourcetype", "DAV:", "");
                writer.WriteElementString("D", "getcontentlength", "DAV:", size.ToString());
                writer.WriteElementString("D", "getcontenttype", "DAV:", "application/octet-stream");
            }

            writer.WriteElementString("D", "getlastmodified", "DAV:", modified.ToUniversalTime().ToString("R"));
            writer.WriteEndElement(); // prop
            writer.WriteElementString("D", "status", "DAV:", "HTTP/1.1 200 OK");
            writer.WriteEndElement(); // propstat
            writer.WriteEndElement(); // response
        }

        writer.WriteEndElement(); // multistatus
        writer.WriteEndDocument();
    }

    /// <summary>MIME type by extension, so a browser can play media served by GET.</summary>
    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" => "video/mp4",
        ".webm" => "video/webm",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".mov" => "video/quicktime",
        ".mp3" => "audio/mpeg",
        ".wav" => "audio/wav",
        ".ogg" or ".oga" => "audio/ogg",
        ".opus" => "audio/opus",
        ".flac" => "audio/flac",
        ".pdf" => "application/pdf",
        ".txt" or ".log" or ".md" => "text/plain; charset=utf-8",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".json" => "application/json",
        ".html" or ".htm" => "text/html; charset=utf-8",
        _ => "application/octet-stream"
    };

    /// <summary>
    /// Serves a file, honouring HTTP Range requests: media players and browsers can then
    /// read a remote video progressively instead of downloading it completely.
    /// The agent stream starts at 0, so skipped bytes are discarded here (works with
    /// every agent version).
    /// </summary>
    private async Task GetAsync(string remotePath, bool headOnly, HttpListenerRequest request, HttpListenerResponse response)
    {
        var propertiesResponse = await _connection.RequestAsync(
            Commands.FileProperties, new { path = remotePath }, TimeSpan.FromSeconds(30));
        var properties = propertiesResponse.As<FilePropertiesDto>()
                         ?? throw new InvalidOperationException("Invalid properties response");
        if (properties.IsDirectory)
        {
            response.StatusCode = 403;
            return;
        }

        response.ContentType = ContentTypeFor(remotePath);
        response.AddHeader("Accept-Ranges", "bytes");
        response.AddHeader("Last-Modified", properties.Modified.ToUniversalTime().ToString("R"));

        var start = 0L;
        var length = properties.Size;
        var partial = false;
        var range = request.Headers["Range"];
        if (!string.IsNullOrWhiteSpace(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = range["bytes=".Length..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                var startText = spec[..dash];
                var endText = spec[(dash + 1)..];
                if (startText.Length == 0)
                {
                    // Suffix range: the last N bytes.
                    if (long.TryParse(endText, out var suffix) && suffix > 0)
                    {
                        start = Math.Max(0, properties.Size - suffix);
                        length = properties.Size - start;
                        partial = true;
                    }
                }
                else if (long.TryParse(startText, out var parsedStart) && properties.Size > 0)
                {
                    start = Math.Clamp(parsedStart, 0, properties.Size - 1);
                    var end = properties.Size - 1;
                    if (endText.Length > 0 && long.TryParse(endText, out var parsedEnd))
                    {
                        end = Math.Clamp(parsedEnd, start, properties.Size - 1);
                    }

                    length = end - start + 1;
                    partial = true;
                }
            }
        }

        if (partial)
        {
            response.StatusCode = 206;
            response.AddHeader("Content-Range", $"bytes {start}-{start + length - 1}/{properties.Size}");
        }

        response.ContentLength64 = length;
        if (headOnly)
        {
            return;
        }

        var channel = _connection.AllocateChannel();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var skipped = 0L;
        var remaining = length;
        _connection.RegisterChannel(
            channel,
            data =>
            {
                var offset = 0;
                if (skipped < start)
                {
                    var skip = (int)Math.Min(data.Length, start - skipped);
                    skipped += skip;
                    offset = skip;
                }

                if (offset >= data.Length || remaining <= 0)
                {
                    return;
                }

                var count = (int)Math.Min(data.Length - offset, remaining);
                response.OutputStream.Write(data, offset, count);
                remaining -= count;
            },
            () => finished.TrySetResult());
        await _connection.RequestAsync(
            Commands.FileDownload,
            new { path = remotePath, channel },
            TimeSpan.FromSeconds(30));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(120));
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _listener.Stop();
        }
        catch
        {
            // Already stopped.
        }

        _cts.Dispose();
    }
}
