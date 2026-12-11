using System.Reflection;
using System.Text.Json;
using Microsoft.Win32;

namespace Contentverse.Capture.Agent;

public sealed record AgentConfiguration(string ApiBaseUrl, string? PreferredDeviceId)
{
    private const int MaximumSettingsBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static string RootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contentverse", "CaptureAgent");
    private static string SettingsPath => Path.Combine(RootDirectory, "settings.json");

    public static AgentConfiguration Load()
    {
        if (!File.Exists(SettingsPath))
            throw new InvalidOperationException("The Contentverse capture agent is not configured. Run --register-protocol --api <url> first.");
        return JsonSerializer.Deserialize<AgentConfiguration>(
            BoundedLocalTextFile.Read(SettingsPath, MaximumSettingsBytes), JsonOptions)
            ?? throw new InvalidDataException("The capture agent settings file is invalid.");
    }

    public static void RegisterProtocol(string apiBaseUrl, string? preferredDeviceId)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Protocol registration is currently available for Windows.");
        if (!Uri.TryCreate(apiBaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var api) || api.Scheme is not ("http" or "https"))
            throw new ArgumentException("The capture API URL must be an absolute HTTP or HTTPS address.", nameof(apiBaseUrl));

        Directory.CreateDirectory(RootDirectory);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(
            new AgentConfiguration(apiBaseUrl.TrimEnd('/'), preferredDeviceId), JsonOptions));

        using var protocol = Registry.CurrentUser.CreateSubKey(@"Software\Classes\contentverse-capture", true)
            ?? throw new InvalidOperationException("The Contentverse protocol registration key could not be created.");
        protocol.SetValue(string.Empty, "URL:Contentverse Capture Protocol");
        protocol.SetValue("URL Protocol", string.Empty);
        using var icon = protocol.CreateSubKey("DefaultIcon", true);
        icon?.SetValue(string.Empty, $"{ExecutablePath()},0");
        using var command = protocol.CreateSubKey(@"shell\open\command", true)
            ?? throw new InvalidOperationException("The Contentverse protocol command could not be registered.");
        command.SetValue(string.Empty, $"{ExecutableCommand()} --launch \"%1\"");
    }

    private static string ExecutablePath()
    {
        var assemblyPath = Assembly.GetExecutingAssembly().Location;
        if (string.IsNullOrWhiteSpace(assemblyPath))
            throw new InvalidOperationException("The capture agent executable path is unavailable.");
        return assemblyPath;
    }

    private static string ExecutableCommand()
    {
        var assemblyPath = ExecutablePath();
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            !string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            return $"\"{processPath}\"";
        return $"\"dotnet\" \"{assemblyPath}\"";
    }
}

public sealed record CaptureLaunchUri(Guid SessionId, string Token)
{
    public static CaptureLaunchUri Parse(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "contentverse-capture", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "start", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(uri.AbsolutePath.Trim('/'), out var sessionId))
            throw new ArgumentException("The Contentverse capture launch URI is invalid.", nameof(value));
        var token = ParseQuery(uri.Query).GetValueOrDefault("token");
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("The capture launch token is missing.", nameof(value));
        return new CaptureLaunchUri(sessionId, token);
    }

    private static Dictionary<string, string> ParseQuery(string query) => query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(part => part.Split('=', 2))
        .ToDictionary(part => Uri.UnescapeDataString(part[0]), part => Uri.UnescapeDataString(part.ElementAtOrDefault(1) ?? string.Empty), StringComparer.OrdinalIgnoreCase);
}

public sealed record WatchLaunchUri(Guid WatchId, string Token)
{
    public static bool IsWatch(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, "contentverse-capture", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.Host, "watch", StringComparison.OrdinalIgnoreCase);

    public static WatchLaunchUri Parse(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "contentverse-capture", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "watch", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(uri.AbsolutePath.Trim('/'), out var watchId))
            throw new ArgumentException("The Contentverse watched-folder launch URI is invalid.", nameof(value));
        var token = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(part => part.Length > 0)
            .ToDictionary(part => Uri.UnescapeDataString(part[0]),
                part => Uri.UnescapeDataString(part.ElementAtOrDefault(1) ?? string.Empty),
                StringComparer.OrdinalIgnoreCase).GetValueOrDefault("token");
        if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("The watched-folder enrollment token is missing.", nameof(value));
        return new WatchLaunchUri(watchId, token);
    }
}

public static class AgentLog
{
    private const long MaximumLogBytes = 5L * 1024 * 1024;
    private static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Contentverse", "CaptureAgent", "capture-agent.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Error(Exception exception) => Write("ERROR", $"Operation failed with {exception.GetType().Name}.");

    private static void Write(string level, string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= MaximumLogBytes)
                File.Move(LogPath, LogPath + ".1", overwrite: true);
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {level} {message}{Environment.NewLine}");
        }
        catch { /* Logging must not hide the capture error. */ }
    }
}
