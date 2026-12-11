using System.Net;
using System.Text;
using System.Text.Json;
using System.Runtime.Versioning;
using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

public sealed record ScannerSetupLaunchUri(string Nonce, string Origin)
{
    public static bool IsSetup(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, "contentverse-capture", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.Host, "setup", StringComparison.OrdinalIgnoreCase);

    public static ScannerSetupLaunchUri Parse(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "contentverse-capture", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "setup", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The scanner setup launch URI is invalid.", nameof(value));
        var nonce = uri.AbsolutePath.Trim('/');
        var query = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .ToDictionary(part => Uri.UnescapeDataString(part[0]),
                part => Uri.UnescapeDataString(part.ElementAtOrDefault(1) ?? string.Empty),
                StringComparer.OrdinalIgnoreCase);
        var origin = query.GetValueOrDefault("origin") ?? string.Empty;
        if (nonce.Length is < 24 or > 128 || nonce.Any(character => !char.IsLetterOrDigit(character) && character is not '-' and not '_'))
            throw new ArgumentException("The scanner setup nonce is invalid.", nameof(value));
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsedOrigin) || parsedOrigin.Scheme is not ("http" or "https") ||
            !string.Equals(parsedOrigin.GetLeftPart(UriPartial.Authority), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The scanner setup origin is invalid.", nameof(value));
        return new ScannerSetupLaunchUri(nonce, origin.TrimEnd('/'));
    }
}

[SupportedOSPlatform("windows")]
public static class LocalScannerBridge
{
    public const int Port = 17843;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task RunAsync(ScannerSetupLaunchUri launch, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Local scanner discovery currently requires Windows WIA.");
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        listener.Start();
        AgentLog.Info($"Scanner discovery bridge started for {launch.Origin}.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        while (!timeout.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync().WaitAsync(timeout.Token); }
            catch (OperationCanceledException) { break; }
            if (await HandleAsync(context, launch, timeout.Token)) break;
        }
    }

    private static async Task<bool> HandleAsync(HttpListenerContext context, ScannerSetupLaunchUri launch, CancellationToken cancellationToken)
    {
        var completed = false;
        try
        {
            AddCorsHeaders(context.Response, launch.Origin);
            if (context.Request.HttpMethod == "OPTIONS")
            {
                context.Response.StatusCode = StatusCodes.NoContent;
                return false;
            }
            if (!string.Equals(context.Request.Headers["Origin"], launch.Origin, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(context.Request.QueryString["nonce"], launch.Nonce, StringComparison.Ordinal))
            {
                await WriteJsonAsync(context.Response, HttpStatusCode.Forbidden,
                    new { error = "ScannerBridgeAccessDenied" }, cancellationToken);
                return false;
            }
            if (context.Request.HttpMethod != "GET" || context.Request.Url?.AbsolutePath != "/scanners")
            {
                await WriteJsonAsync(context.Response, HttpStatusCode.NotFound,
                    new { error = "ScannerBridgeRouteNotFound" }, cancellationToken);
                return false;
            }
            var adapter = new WiaScannerAdapter();
            var devices = await adapter.DiscoverAsync(cancellationToken);
            var result = new List<object>();
            foreach (var device in devices)
            {
                var capabilities = await adapter.GetCapabilitiesAsync(device.DeviceId, cancellationToken);
                result.Add(new { device.DeviceId, device.DisplayName, device.AdapterType, device.HasFeeder,
                    device.SupportsDuplex, capabilities.Resolutions, capabilities.ColorModes });
            }
            await WriteJsonAsync(context.Response, HttpStatusCode.OK, new { devices = result }, cancellationToken);
            completed = true;
        }
        catch (Exception exception)
        {
            AgentLog.Error(exception);
            if (!context.Response.OutputStream.CanWrite) return true;
            await WriteJsonAsync(context.Response, HttpStatusCode.InternalServerError,
                new { error = "ScannerDiscoveryFailed", message = "Scanner discovery failed." }, CancellationToken.None);
            completed = true;
        }
        finally { context.Response.Close(); }
        return completed;
    }

    private static void AddCorsHeaders(HttpListenerResponse response, string origin)
    {
        response.Headers["Access-Control-Allow-Origin"] = origin;
        response.Headers["Access-Control-Allow-Methods"] = "GET, OPTIONS";
        response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        response.Headers["Access-Control-Allow-Private-Network"] = "true";
        response.Headers["Vary"] = "Origin";
        response.Headers["Cache-Control"] = "no-store";
    }

    private static async Task WriteJsonAsync(HttpListenerResponse response, HttpStatusCode statusCode, object value,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(value, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(payload);
        response.StatusCode = (int)statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, cancellationToken);
    }

    private static class StatusCodes
    {
        public const int NoContent = 204;
    }
}
