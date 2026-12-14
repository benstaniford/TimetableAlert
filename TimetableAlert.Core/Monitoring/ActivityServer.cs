using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using TimetableAlert.Core.Diagnostics;

namespace TimetableAlert.Core.Monitoring;

/// <summary>What <c>GET /api/status</c> reports.</summary>
/// <param name="Version">The app's version.</param>
/// <param name="Machine">The computer's name.</param>
/// <param name="Now">The computer's local time, <c>yyyy-MM-dd HH:mm:ss</c>.</param>
/// <param name="Enabled">Whether recording is switched on at all.</param>
/// <param name="Recording">Whether activity is being recorded right now.</param>
/// <param name="Lesson">The lesson running right now, if any.</param>
/// <param name="From">Start of the recorded hours, <c>HH:mm</c>.</param>
/// <param name="Until">End of the recorded hours, <c>HH:mm</c>.</param>
/// <param name="IntervalSeconds">How often a sample is taken.</param>
/// <param name="Camera">
/// During a lesson, whether the webcam is in use: <c>on (MSTeams)</c> naming the apps, or
/// <c>off</c>. Null outside a lesson or when the camera is not watched.
/// </param>
public sealed record ActivityStatus(
    string Version,
    string Machine,
    string Now,
    bool Enabled,
    bool Recording,
    string? Lesson,
    string From,
    string Until,
    int IntervalSeconds,
    string? Camera = null);

/// <summary>What <c>GET /api/days</c> reports.</summary>
/// <param name="Days">Every day with a record, oldest first, as <c>yyyy-MM-dd</c>.</param>
public sealed record ActivityDaysResponse(IReadOnlyList<string> Days);

/// <summary>What <c>GET /api/activity</c> reports.</summary>
/// <param name="Days">The days with matching lines, oldest first.</param>
public sealed record ActivityResponse(IReadOnlyList<ActivityDay> Days);

/// <summary>What any request that went wrong reports.</summary>
/// <param name="Error">What went wrong.</param>
public sealed record ActivityError(string Error);

/// <summary>Source-generated JSON contracts for the activity API.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ActivityStatus))]
[JsonSerializable(typeof(ActivityDaysResponse))]
[JsonSerializable(typeof(ActivityResponse))]
[JsonSerializable(typeof(ActivityError))]
public sealed partial class ActivityJsonContext : JsonSerializerContext;

/// <summary>
/// A deliberately tiny, read-only HTTP server over the activity record: GET only, one request
/// per connection, JSON out.
/// </summary>
/// <remarks>
/// Built on <see cref="TcpListener"/> rather than <c>HttpListener</c> because the app installs
/// per user without elevation, and <c>HttpListener</c> needs an administrator-granted URL ACL to
/// listen on anything but localhost — which would defeat reaching it from another machine. Kestrel
/// would work, but drags in the ASP.NET Core runtime for three GET endpoints. There is no
/// authentication: it is meant for a trusted home network.
/// </remarks>
public sealed class ActivityServer : IDisposable
{
    /// <summary>The port listened on unless the settings say otherwise.</summary>
    public const int DefaultPort = 7123;

    private const int MaxRequestBytes = 8 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private readonly ActivityLog _log;
    private readonly Func<ActivityStatus> _status;
    private readonly Func<DateOnly> _today;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stopping = new();
    private bool _disposed;

    /// <summary>Creates a server; call <see cref="Start"/> to begin listening.</summary>
    /// <param name="log">The activity record to serve.</param>
    /// <param name="status">Supplies the status report; called on a thread-pool thread.</param>
    /// <param name="port">The port, or 0 for any free one.</param>
    /// <param name="address">The address to bind, or null for every interface, IPv4 and IPv6.</param>
    /// <param name="today">Supplies the current date; the system clock when null.</param>
    public ActivityServer(ActivityLog log, Func<ActivityStatus> status, int port, IPAddress? address = null, Func<DateOnly>? today = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(status);

        _log = log;
        _status = status;
        _today = today ?? (static () => DateOnly.FromDateTime(DateTime.Now));

        if (address is null)
        {
            _listener = new TcpListener(IPAddress.IPv6Any, port);
            _listener.Server.DualMode = true;
        }
        else
        {
            _listener = new TcpListener(address, port);
        }
    }

    /// <summary>The port actually being listened on, once started.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Starts listening. Throws <see cref="SocketException"/> if the port is taken.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _listener.Start();
        Log.Info(string.Create(CultureInfo.InvariantCulture, $"Activity API: listening on port {Port}"));
        _ = AcceptLoopAsync(_stopping.Token);
    }

    /// <summary>Stops listening and releases the socket.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping.Cancel();
        _listener.Stop();
        _listener.Dispose();
        _stopping.Dispose();
    }

    /// <summary>
    /// Splits a query string into decoded parameters. A later repeat of a name wins, and
    /// <c>+</c> means a space, as browsers send it.
    /// </summary>
    /// <param name="query">The part after the <c>?</c>, without it.</param>
    public static Dictionary<string, string> ParseQuery(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? pair : pair[..equals];
            var value = equals < 0 ? string.Empty : pair[(equals + 1)..];
            parameters[Decode(name)] = Decode(value);
        }

        return parameters;
    }

    /// <summary>
    /// Answers one request, given its method and target: the pure heart of the server, which
    /// is what the tests exercise without a socket.
    /// </summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="target">The request target, such as <c>/api/activity?date=today</c>.</param>
    /// <returns>The status code and the JSON body.</returns>
    public (int StatusCode, string Body) Respond(string method, string target)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(target);

        if (!string.Equals(method, "GET", StringComparison.Ordinal))
        {
            return Error(405, $"{method} is not supported; this API is read-only");
        }

        var question = target.IndexOf('?', StringComparison.Ordinal);
        var path = (question < 0 ? target : target[..question]).TrimEnd('/');
        var parameters = ParseQuery(question < 0 ? string.Empty : target[(question + 1)..]);

        switch (path)
        {
            case "/api/status":
                return (200, Serialize(_status(), ActivityJsonContext.Default.ActivityStatus));

            case "/api/days":
                var days = _log.Days().Select(static day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
                return (200, Serialize(new ActivityDaysResponse(days), ActivityJsonContext.Default.ActivityDaysResponse));

            case "/api/activity":
                if (!ActivityQuery.TryParse(parameters, _today(), out var query, out var error))
                {
                    return Error(400, error!);
                }

                return (200, Serialize(new ActivityResponse(query!.Run(_log)), ActivityJsonContext.Default.ActivityResponse));

            default:
                return Error(404, $"Nothing at {path}; try /api/status, /api/days or /api/activity");
        }
    }

    private static (int StatusCode, string Body) Error(int statusCode, string message) =>
        (statusCode, Serialize(new ActivityError(message), ActivityJsonContext.Default.ActivityError));

    private static string Serialize<T>(T value, JsonTypeInfo<T> typeInfo) =>
        System.Text.Json.JsonSerializer.Serialize(value, typeInfo);

    private static string Decode(string text) => Uri.UnescapeDataString(text.Replace('+', ' '));

    private async Task AcceptLoopAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(stopping).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex)
            {
                if (stopping.IsCancellationRequested)
                {
                    break;
                }

                Log.Warn($"Activity API: accepting a connection failed: {ex.Message}");
                continue;
            }

            _ = HandleAsync(client, stopping);
        }

        Log.Info("Activity API: stopped listening");
    }

    private async Task HandleAsync(TcpClient client, CancellationToken stopping)
    {
        using var _ = client;
        var remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            var stream = client.GetStream();
            var head = await ReadHeadAsync(stream, timeout.Token).ConfigureAwait(false);

            int statusCode;
            string body;

            var requestLine = head?.Split("\r\n", 2)[0].Split(' ');
            if (requestLine is not { Length: 3 })
            {
                (statusCode, body) = Error(400, "That was not an HTTP request");
            }
            else
            {
                (statusCode, body) = Respond(requestLine[0], requestLine[1]);
                Log.Debug(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Activity API: {remote} {requestLine[0]} {requestLine[1]} -> {statusCode}"));
            }

            await WriteResponseAsync(stream, statusCode, body, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            Log.Debug($"Activity API: the connection from {remote} ended early: {ex.Message}");
        }
    }

    /// <summary>Reads up to the blank line ending the headers; null if it never comes.</summary>
    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken cancellation)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;

        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), cancellation).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            length += read;
            var text = Encoding.ASCII.GetString(buffer, 0, length);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text;
            }
        }

        return null;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int statusCode, string body, CancellationToken cancellation)
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            _ => "Error",
        };

        var head = string.Create(
            CultureInfo.InvariantCulture,
            $"HTTP/1.1 {statusCode} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {payload.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellation).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellation).ConfigureAwait(false);
        await stream.FlushAsync(cancellation).ConfigureAwait(false);
    }
}
