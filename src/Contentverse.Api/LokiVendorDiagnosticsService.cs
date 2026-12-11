using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Contentverse.Modules.Configuration;
using Contentverse.Modules.Licensing;
using Microsoft.Extensions.Options;

namespace Contentverse.Api;

public sealed class VendorDiagnosticsOptions
{
    public bool Enabled { get; set; }
    public string Endpoint { get; set; } = "http://localhost:3100";
    public string TenantHeader { get; set; } = "";
    public string TenantValue { get; set; } = "";
    public int MaximumRangeHours { get; set; } = 24;
    public int MaximumEntries { get; set; } = 500;
    public int MaximumResponseBytes { get; set; } = 16 * 1024 * 1024;
    public bool LocalFilesEnabled { get; set; } = true;
    public string LocalLogDirectory { get; set; } = "../../.local";
}

public sealed partial class LokiVendorDiagnosticsService(
    IHttpClientFactory clients, IOptions<VendorDiagnosticsOptions> options,
    IHostEnvironment environment, ILogger<LokiVendorDiagnosticsService> logger) : IVendorDiagnosticsService
{
    public const string HttpClientName = "VendorDiagnosticsLoki";

    public async ValueTask<VendorDiagnosticsSnapshot> QueryAsync(VendorDiagnosticQuery query, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var settings = options.Value;
        var to = query.To > now ? now : query.To;
        var maximumRange = TimeSpan.FromHours(Math.Clamp(settings.MaximumRangeHours, 1, 168));
        var from = query.From < to - maximumRange ? to - maximumRange : query.From;
        if (from >= to) from = to.AddMinutes(-15);
        if (!settings.Enabled || string.IsNullOrWhiteSpace(settings.Endpoint))
            return settings.LocalFilesEnabled
                ? await QueryLocalAsync(query, settings, environment.ContentRootPath, from, to, now, cancellationToken)
                : Empty(false, "Grafana Loki", "Loki is not configured. Enable VendorAdministration:Diagnostics and configure its Endpoint.", from, to, now);

        try
        {
            var limit = Math.Clamp(query.Limit, 1, Math.Clamp(settings.MaximumEntries, 1, 5000));
            var expression = BuildLogQl(query);
            var uri = $"loki/api/v1/query_range?query={Uri.EscapeDataString(expression)}&start={from.ToUnixTimeMilliseconds() * 1_000_000}&end={to.ToUnixTimeMilliseconds() * 1_000_000}&limit={limit}&direction=backward";
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (!string.IsNullOrWhiteSpace(settings.TenantHeader) && !string.IsNullOrWhiteSpace(settings.TenantValue))
                request.Headers.TryAddWithoutValidation(settings.TenantHeader, settings.TenantValue);
            using var response = await clients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return Empty(true, "Grafana Loki", $"Loki returned HTTP {(int)response.StatusCode}.", from, to, now);
            var maximumResponseBytes = Math.Clamp(settings.MaximumResponseBytes, 65_536, 64 * 1024 * 1024);
            var body = await ExternalHttpContentReader.ReadAsStringAsync(
                response.Content, maximumResponseBytes, cancellationToken);
            if (body is null)
                return Empty(true, "Grafana Loki", "Loki returned more diagnostics data than the configured safe response limit.", from, to, now);
            using var document = JsonDocument.Parse(body);
            var entries = Parse(document.RootElement).Where(value => Matches(value, query)).OrderByDescending(value => value.Timestamp).Take(limit).ToArray();
            return Snapshot(true, "Grafana Loki", null, entries, from, to, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("Vendor diagnostics query failed with {ErrorType}.", exception.GetType().Name);
            return Empty(true, "Grafana Loki", "The diagnostics backend is temporarily unavailable.", from, to, now);
        }
    }

    public async ValueTask<VendorIncidentDiagnosticsContext> QueryIncidentAsync(VendorIncidentDetail incident, CancellationToken cancellationToken = default)
    {
        var from = incident.Incident.OpenedAt.AddMinutes(-5);
        var end = incident.Incident.ResolvedAt ?? incident.Incident.LastObservedAt;
        var to = end.AddMinutes(5);
        if (to > DateTimeOffset.UtcNow) to = DateTimeOffset.UtcNow;
        var snapshot = await QueryAsync(new(null, null, null, null, VendorDiagnosticLevel.Information,
            null, null, from, to, 500), cancellationToken);
        var tenantIds = incident.AffectedCustomers.Select(x => x.TenantId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var relevant = snapshot.Entries.Where(entry => Relevant(entry, incident.Incident, tenantIds)).ToArray();
        var filtered = Snapshot(snapshot.Configured, snapshot.Backend, snapshot.UnavailableReason, relevant,
            snapshot.From, snapshot.To, snapshot.GeneratedAt);
        return new(incident.Incident.IncidentId, incident.Incident.SourceType.ToString(), incident.Incident.SourceKey,
            from, to, filtered);
    }

    private static VendorDiagnosticsSnapshot Empty(bool configured, string backend, string reason, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now) =>
        new(configured, backend, reason, [], [], [], [], 0, 0, from, to, now);

    private static async ValueTask<VendorDiagnosticsSnapshot> QueryLocalAsync(VendorDiagnosticQuery query, VendorDiagnosticsOptions settings, string contentRootPath, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var directory = Path.IsPathRooted(settings.LocalLogDirectory)
            ? Path.GetFullPath(settings.LocalLogDirectory)
            : Path.GetFullPath(Path.Combine(contentRootPath, settings.LocalLogDirectory));
        if (!Directory.Exists(directory)) return Empty(false, "Local log files", $"The configured local log directory does not exist: {directory}", from, to, now);
        var limit = Math.Clamp(query.Limit, 1, Math.Clamp(settings.MaximumEntries, 1, 5000));
        var entries = new List<VendorDiagnosticEntry>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.log", SearchOption.TopDirectoryOnly).Where(path => path.EndsWith(".stdout.log", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".stderr.log", StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var service = Path.GetFileName(path).Replace(".stdout.log", "", StringComparison.OrdinalIgnoreCase).Replace(".stderr.log", "", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(query.Service) && !string.Equals(service, query.Service, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var line in await TailAsync(path, 2_000_000, cancellationToken))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var match = ConsoleTimestampRegex().Match(line);
                var timestamp = match.Success ? ParseConsoleTimestamp(match.Value, path) : File.GetLastWriteTimeUtc(path);
                if (timestamp < from || timestamp > to) continue;
                var entry = ParseLine(timestamp, service, Environment.MachineName, "Local", default, match.Success ? line[match.Length..].Trim() : line);
                if (!Matches(entry, query)) continue;
                if (!string.IsNullOrWhiteSpace(query.Search) && !entry.Message.Contains(query.Search, StringComparison.OrdinalIgnoreCase)) continue;
                entries.Add(entry);
            }
        }
        var values = entries.OrderByDescending(value => value.Timestamp).Take(limit).ToArray();
        return Snapshot(true, "Local log files", null, values, from, to, now);
    }

    private static VendorDiagnosticsSnapshot Snapshot(bool configured, string backend, string? reason,
        IReadOnlyList<VendorDiagnosticEntry> entries, DateTimeOffset from, DateTimeOffset to, DateTimeOffset generatedAt)
    {
        var groups = entries.Where(x => x.Level is not VendorDiagnosticLevel.Information).GroupBy(Fingerprint).Select(Group)
            .OrderByDescending(value => LevelRank(value.HighestLevel)).ThenByDescending(value => value.LastSeenAt).ToArray();
        var traces = entries.Where(x => !string.IsNullOrWhiteSpace(x.TraceId)).GroupBy(x => x.TraceId!, StringComparer.OrdinalIgnoreCase)
            .Select(Trace).OrderByDescending(x => x.StartedAt).ToArray();
        return new(configured, backend, reason, groups, entries, traces,
            entries.Select(x => x.Service).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray(),
            entries.Count(x => x.Level == VendorDiagnosticLevel.Warning),
            entries.Count(x => x.Level is VendorDiagnosticLevel.Error or VendorDiagnosticLevel.Critical), from, to, generatedAt);
    }

    private static VendorDiagnosticTrace Trace(IGrouping<string, VendorDiagnosticEntry> values)
    {
        var timeline = values.OrderBy(x => x.Timestamp).ToArray();
        var started = timeline[0].Timestamp; var ended = timeline[^1].Timestamp;
        var highest = timeline.OrderByDescending(x => LevelRank(x.Level)).First().Level;
        return new(values.Key, timeline.Select(x => x.CorrelationId).FirstOrDefault(x => x is not null), highest,
            started, ended, Math.Max(0, (long)(ended - started).TotalMilliseconds),
            timeline.Select(x => x.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), timeline.Length,
            highest is VendorDiagnosticLevel.Error or VendorDiagnosticLevel.Critical, timeline);
    }

    private static bool Relevant(VendorDiagnosticEntry entry, VendorIncidentSummary incident, ISet<string> affectedTenants)
    {
        if (entry.TenantId is not null && affectedTenants.Contains(entry.TenantId)) return true;
        if (entry.Message.Contains(incident.SourceKey, StringComparison.OrdinalIgnoreCase)
            || entry.Message.Contains(incident.DisplayName, StringComparison.OrdinalIgnoreCase)) return true;
        if (incident.SourceType != VendorIncidentSourceType.Service) return false;
        var sourceTokens = Tokens(incident.SourceKey); var serviceTokens = Tokens(entry.Service);
        return sourceTokens.Count > 0 && sourceTokens.SetEquals(serviceTokens);
    }

    private static HashSet<string> Tokens(string value) => value.Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries)
        .Where(x => !x.Equals("contentverse", StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static async Task<IReadOnlyList<string>> TailAsync(string path, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.Length; var count = (int)Math.Min(length, maximumBytes); stream.Seek(-count, SeekOrigin.End);
        var buffer = new byte[count]; var read = await stream.ReadAsync(buffer, cancellationToken);
        var text = Encoding.UTF8.GetString(buffer, 0, read);
        if (length > maximumBytes) { var firstBreak = text.IndexOf('\n'); if (firstBreak >= 0) text = text[(firstBreak + 1)..]; }
        return text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static DateTimeOffset ParseConsoleTimestamp(string value, string path)
    {
        var hasZone = value.EndsWith('Z') || Regex.IsMatch(value, "[+-]\\d{2}:?\\d{2}$", RegexOptions.CultureInvariant);
        var styles = hasZone ? DateTimeStyles.AssumeUniversal : DateTimeStyles.AssumeLocal;
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, styles, out var parsed) ? parsed : File.GetLastWriteTimeUtc(path);
    }

    private static string BuildLogQl(VendorDiagnosticQuery query)
    {
        var labels = new List<string> { "job=~\"contentverse.*\"" };
        AddLabel(labels, "service", query.Service);
        AddLabel(labels, "instance", query.Instance);
        AddLabel(labels, "environment", query.Environment);
        AddLabel(labels, "tenant_id", query.TenantId);
        AddLabel(labels, "trace_id", query.TraceId);
        var expression = "{" + string.Join(',', labels) + "}";
        if (query.MinimumLevel is { } level)
            expression += $" |~ \"(?i){LevelExpression(level)}\"";
        if (!string.IsNullOrWhiteSpace(query.Search)) expression += $" |= \"{EscapeLogQl(query.Search.Trim()[..Math.Min(200, query.Search.Trim().Length)])}\"";
        return expression;
    }

    private static void AddLabel(List<string> labels, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) labels.Add($"{name}=\"{EscapeLogQl(value.Trim()[..Math.Min(200, value.Trim().Length)])}\"");
    }
    private static string EscapeLogQl(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal);
    private static string LevelExpression(VendorDiagnosticLevel level) => level switch { VendorDiagnosticLevel.Critical => "critical|fatal", VendorDiagnosticLevel.Error => "error|critical|fatal", VendorDiagnosticLevel.Warning => "warn|error|critical|fatal", _ => "info|warn|error|critical|fatal" };

    private static IEnumerable<VendorDiagnosticEntry> Parse(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("result", out var results)) yield break;
        foreach (var result in results.EnumerateArray())
        {
            var labels = result.GetProperty("stream");
            var service = Label(labels, "service") ?? Label(labels, "service_name") ?? Label(labels, "app") ?? "Contentverse";
            var instance = Label(labels, "instance") ?? Label(labels, "service_instance_id");
            var environment = Label(labels, "environment") ?? Label(labels, "deployment_environment");
            foreach (var value in result.GetProperty("values").EnumerateArray())
            {
                var timestamp = ParseTimestamp(value[0].GetString());
                var line = value[1].GetString() ?? "";
                yield return ParseLine(timestamp, service, instance, environment, labels, line);
            }
        }
    }

    private static VendorDiagnosticEntry ParseLine(DateTimeOffset timestamp, string service, string? instance, string? environment, JsonElement labels, string line)
    {
        var message = line; string? tenant = Label(labels, "tenant_id"), trace = Label(labels, "trace_id"), correlation = Label(labels, "correlation_id");
        var level = ParseLevel(Label(labels, "level"));
        try
        {
            using var json = JsonDocument.Parse(line); var root = json.RootElement;
            message = Text(root, "message") ?? Text(root, "Message") ?? Text(root, "renderedMessage") ?? line;
            service = Text(root, "service") ?? Text(root, "service.name") ?? service;
            instance = Text(root, "instance") ?? Text(root, "service.instance.id") ?? instance;
            environment = Text(root, "environment") ?? environment;
            tenant = Text(root, "tenantId") ?? Text(root, "tenant_id") ?? tenant;
            trace = Text(root, "traceId") ?? Text(root, "trace_id") ?? trace;
            correlation = Text(root, "correlationId") ?? Text(root, "correlation_id") ?? correlation;
            level = ParseLevel(Text(root, "level") ?? Text(root, "logLevel") ?? Text(root, "severity"));
        }
        catch (JsonException) { level = ParseLevelFromLine(line, level); }
        tenant ??= Field(line, "tenant_id") ?? Field(line, "tenantId");
        trace ??= Field(line, "trace_id") ?? Field(line, "traceId");
        correlation ??= Field(line, "correlation_id") ?? Field(line, "correlationId");
        trace ??= correlation;
        message = Redact(message);
        return new(timestamp, level, Clean(service, 100), CleanNullable(instance, 100), CleanNullable(environment, 50), message, Category(message), CleanNullable(tenant, 100), CleanNullable(trace, 100), CleanNullable(correlation, 200));
    }

    private static VendorDiagnosticGroup Group(IGrouping<string, VendorDiagnosticEntry> values)
    {
        var entries = values.OrderByDescending(x => x.Timestamp).ToArray(); var latest = entries[0];
        var highest = entries.OrderByDescending(x => LevelRank(x.Level)).First().Level;
        return new(values.Key, Title(latest.Message), latest.Category, highest, latest.Service, entries.Length,
            entries.Where(x => x.TenantId is not null).Select(x => x.TenantId).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            entries.Min(x => x.Timestamp), latest.Timestamp, DateTimeOffset.UtcNow - latest.Timestamp < TimeSpan.FromMinutes(5),
            Suggestion(latest.Category), latest.TraceId, latest.CorrelationId);
    }

    private static string Fingerprint(VendorDiagnosticEntry value)
    {
        var normalized = DynamicValueRegex().Replace(value.Message.ToLowerInvariant(), "#");
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{value.Service}|{value.Category}|{normalized}"));
        return Convert.ToHexString(bytes[..8]).ToLowerInvariant();
    }
    private static bool Matches(VendorDiagnosticEntry value, VendorDiagnosticQuery query) =>
        (query.MinimumLevel is null || LevelRank(value.Level) >= LevelRank(query.MinimumLevel.Value))
        && (string.IsNullOrWhiteSpace(query.TenantId) || string.Equals(value.TenantId, query.TenantId, StringComparison.OrdinalIgnoreCase))
        && (string.IsNullOrWhiteSpace(query.TraceId) || string.Equals(value.TraceId, query.TraceId, StringComparison.OrdinalIgnoreCase));
    private static int LevelRank(VendorDiagnosticLevel value) => value switch { VendorDiagnosticLevel.Critical => 4, VendorDiagnosticLevel.Error => 3, VendorDiagnosticLevel.Warning => 2, _ => 1 };
    private static VendorDiagnosticLevel ParseLevel(string? value) => value?.ToLowerInvariant() switch { "critical" or "fatal" => VendorDiagnosticLevel.Critical, "error" or "err" => VendorDiagnosticLevel.Error, "warning" or "warn" => VendorDiagnosticLevel.Warning, _ => VendorDiagnosticLevel.Information };
    private static VendorDiagnosticLevel ParseLevelFromLine(string value, VendorDiagnosticLevel fallback) => value.Contains("critical", StringComparison.OrdinalIgnoreCase) || value.Contains("fatal", StringComparison.OrdinalIgnoreCase) || value.Contains("crit:", StringComparison.OrdinalIgnoreCase) ? VendorDiagnosticLevel.Critical : value.Contains("error", StringComparison.OrdinalIgnoreCase) || value.Contains("exception", StringComparison.OrdinalIgnoreCase) || value.Contains("fail:", StringComparison.OrdinalIgnoreCase) ? VendorDiagnosticLevel.Error : value.Contains("warn", StringComparison.OrdinalIgnoreCase) ? VendorDiagnosticLevel.Warning : fallback;
    private static DateTimeOffset ParseTimestamp(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var nanoseconds) ? DateTimeOffset.FromUnixTimeMilliseconds(nanoseconds / 1_000_000) : DateTimeOffset.UtcNow;
    private static string? Label(JsonElement labels, string name) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(name, out var value) ? value.GetString() : null;
    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    private static string? Field(string value, string name) { var match = Regex.Match(value, $"(?i)(?:^|\\s){Regex.Escape(name)}=([^\\s,;]+)", RegexOptions.CultureInvariant); return match.Success ? match.Groups[1].Value.Trim('"', '\'') : null; }
    private static string Title(string message) { var value = message.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "Operational event"; return value.Length <= 160 ? value : value[..157] + "..."; }
    private static string Clean(string value, int maximum) => string.IsNullOrWhiteSpace(value) ? "Contentverse" : value.Trim()[..Math.Min(maximum, value.Trim().Length)];
    private static string? CleanNullable(string? value, int maximum) => string.IsNullOrWhiteSpace(value) ? null : value.Trim()[..Math.Min(maximum, value.Trim().Length)];
    private static string Category(string value) { if (Contains(value, "postgres", "database", "npgsql", "sql")) return "Database"; if (Contains(value, "keycloak", "authentication", "unauthorized", "token")) return "Identity"; if (Contains(value, "storage", "object", "filesystem", "s3")) return "Storage"; if (Contains(value, "timeout", "timed out", "canceled")) return "Timeout"; if (Contains(value, "queue", "worker", "job")) return "Processing"; if (Contains(value, "integration", "webhook", "http")) return "Integration"; return "Application"; }
    private static bool Contains(string value, params string[] terms) => terms.Any(term => value.Contains(term, StringComparison.OrdinalIgnoreCase));
    private static string Suggestion(string category) => category switch { "Database" => "Check PostgreSQL health, connection saturation, and the related service instance.", "Identity" => "Check Keycloak availability, client configuration, and token validation failures.", "Storage" => "Check object-storage availability, capacity, permissions, and encryption-key configuration.", "Timeout" => "Inspect downstream latency and use the trace ID to locate the slow dependency.", "Processing" => "Review queue pressure, worker heartbeat, retries, and dead-lettered jobs.", "Integration" => "Check the provider connection, recent HTTP responses, credentials, and retry state.", _ => "Open the latest sanitized events and follow the trace or correlation ID across services." };
    private static string Redact(string value) { var result = SecretRegex().Replace(value, "$1=[REDACTED]"); result = BearerRegex().Replace(result, "Bearer [REDACTED]"); result = ConnectionStringRegex().Replace(result, "$1=[REDACTED]"); result = EmailRegex().Replace(result, "[EMAIL REDACTED]"); result = UserPathRegex().Replace(result, "$1[USER REDACTED]$2"); return result.Length <= 4000 ? result : result[..4000] + "…"; }

    [GeneratedRegex("(?i)(password|passwd|pwd|secret|client_secret|api[_-]?key|access[_-]?token|refresh[_-]?token)\\s*[:=]\\s*[^,;\\s}]+")]
    private static partial Regex SecretRegex();
    [GeneratedRegex("(?i)Bearer\\s+[A-Za-z0-9._~+/-]+=*")]
    private static partial Regex BearerRegex();
    [GeneratedRegex("(?i)(Host|Server|Data Source|Username|User ID)\\s*=\\s*[^;]+")]
    private static partial Regex ConnectionStringRegex();
    [GeneratedRegex("(?i)\\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\\.[A-Z]{2,}\\b")]
    private static partial Regex EmailRegex();
    [GeneratedRegex("(?i)([A-Z]:\\\\Users\\\\)[^\\\\]+(\\\\)")]
    private static partial Regex UserPathRegex();
    [GeneratedRegex("(?i)([0-9a-f]{8}-[0-9a-f-]{27,}|[0-9a-f]{16,}|\\b\\d+\\b|https?://[^\\s]+)")]
    private static partial Regex DynamicValueRegex();
    [GeneratedRegex("^\\d{4}-\\d{2}-\\d{2}[ T]\\d{2}:\\d{2}:\\d{2}(?:\\.\\d+)?(?:Z| ?[+-]\\d{2}:?\\d{2})?")]
    private static partial Regex ConsoleTimestampRegex();
}
