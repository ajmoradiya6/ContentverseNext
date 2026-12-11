using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;
using Contentverse.Modules.Capture;

namespace Contentverse.Capture.Agent;

public sealed record WatchedFolderBatch(
    string Key,
    string Name,
    string RelativePath,
    string SourcePath,
    IReadOnlyList<string> Files,
    IReadOnlyList<string> SidecarFiles,
    bool IsSingleFile,
    string Signature);

public static class WatchedFolderDiscovery
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".tif", ".tiff", ".pdf" };

    public static IReadOnlyList<WatchedFolderBatch> Discover(
        string inputPath, CaptureFolderGroupingMode grouping, string processedFolder, string errorFolder)
    {
        var root = Path.GetFullPath(inputPath);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Watched folder was not found: {root}");
        var excluded = new[] { Path.Combine(root, processedFolder), Path.Combine(root, errorFolder) }
            .Select(Path.GetFullPath).ToArray();
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => Extensions.Contains(Path.GetExtension(path)))
            .Where(path => !excluded.Any(folder => IsWithin(path, folder)))
            .ToArray();
        var sidecars = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(path => CaptureSidecarMetadata.IsSupportedFileName(path))
            .Where(path => !excluded.Any(folder => IsWithin(path, folder)))
            .ToArray();
        IEnumerable<IGrouping<string, string>> groups = grouping switch
        {
            CaptureFolderGroupingMode.File => files.GroupBy(path => Path.GetFullPath(path), StringComparer.OrdinalIgnoreCase),
            CaptureFolderGroupingMode.LeafFolder => files.GroupBy(path => Path.GetDirectoryName(path)!, StringComparer.OrdinalIgnoreCase),
            _ => files.GroupBy(path => FirstLevelGroup(root, path), StringComparer.OrdinalIgnoreCase)
        };
        return groups.Select(group => Create(root, group.Key, group.ToArray(), sidecars, grouping))
            .OrderBy(item => item.RelativePath, NaturalPathComparer.Instance).ToArray();
    }

    private static WatchedFolderBatch Create(
        string root, string key, IReadOnlyList<string> sourceFiles, IReadOnlyList<string> availableSidecars,
        CaptureFolderGroupingMode grouping)
    {
        var ordered = sourceFiles.OrderBy(path => Path.GetRelativePath(root, path), NaturalPathComparer.Instance).ToArray();
        var single = grouping == CaptureFolderGroupingMode.File ||
            (ordered.Length == 1 && string.Equals(Path.GetDirectoryName(ordered[0]), root, StringComparison.OrdinalIgnoreCase));
        var sourcePath = single ? ordered[0] : key;
        var name = single ? Path.GetFileNameWithoutExtension(ordered[0]) : Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar));
        var relative = single
            ? Path.GetDirectoryName(Path.GetRelativePath(root, ordered[0])) ?? Path.GetFileName(root)
            : Path.GetRelativePath(root, sourcePath);
        if (relative is "." or "") relative = Path.GetFileName(root);
        var sidecars = availableSidecars.Where(path => IsSidecarForBatch(path, sourcePath, ordered, single))
            .OrderBy(path => path, NaturalPathComparer.Instance).ToArray();
        var signatureFiles = ordered.Concat(sidecars).ToArray();
        var signature = string.Join('|', signatureFiles.Select(path =>
        {
            var info = new FileInfo(path);
            return $"{Path.GetRelativePath(root, path)}:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        }));
        return new(Path.GetFullPath(sourcePath), name, relative.Replace('\\', '/'), sourcePath,
            ordered, sidecars, single, CaptureSecurity.HashAgentToken(signature));
    }

    private static bool IsSidecarForBatch(
        string sidecar, string sourcePath, IReadOnlyList<string> pages, bool single)
    {
        if (single)
        {
            var page = pages.Single();
            return string.Equals(Path.GetDirectoryName(sidecar), Path.GetDirectoryName(page), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileNameWithoutExtension(sidecar), Path.GetFileNameWithoutExtension(page),
                    StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(Path.GetDirectoryName(sidecar), sourcePath, StringComparison.OrdinalIgnoreCase) &&
            CaptureSidecarMetadata.IsGroupSidecarFileName(sidecar);
    }

    private static string FirstLevelGroup(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var first = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return relative.Contains(Path.DirectorySeparatorChar) || relative.Contains(Path.AltDirectorySeparatorChar)
            ? Path.Combine(root, first)
            : Path.GetFullPath(path);
    }

    private static bool IsWithin(string path, string folder)
    {
        var full = Path.GetFullPath(path);
        return full.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class WatchedFolderStabilityTracker
{
    private readonly Dictionary<string, (string Signature, DateTimeOffset ChangedAt)> _observed =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<WatchedFolderBatch> Observe(
        IReadOnlyList<WatchedFolderBatch> batches, DateTimeOffset now, TimeSpan stability)
    {
        var active = batches.Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var removed in _observed.Keys.Where(key => !active.Contains(key)).ToArray()) _observed.Remove(removed);
        var ready = new List<WatchedFolderBatch>();
        foreach (var batch in batches)
        {
            if (!_observed.TryGetValue(batch.Key, out var state) || state.Signature != batch.Signature)
            {
                _observed[batch.Key] = (batch.Signature, now);
                continue;
            }
            if (now - state.ChangedAt >= stability) ready.Add(batch);
        }
        return ready;
    }

    public void Forget(string key) => _observed.Remove(key);
}

public static class WatchedFolderSourceFingerprint
{
    public static async ValueTask<string> ComputeAsync(
        WatchedFolderBatch batch, CancellationToken cancellationToken = default)
    {
        var manifest = new StringBuilder();
        manifest.Append("v1\nsource:").Append(Normalize(batch.RelativePath)).Append('\n');
        foreach (var file in batch.Files.Select(path => (Kind: "page", Path: path))
                     .Concat(batch.SidecarFiles.Select(path => (Kind: "sidecar", Path: path))))
        {
            var before = new FileInfo(file.Path);
            var expectedLength = before.Length;
            var expectedWriteTime = before.LastWriteTimeUtc;
            await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var digest = await SHA256.HashDataAsync(stream, cancellationToken);
            before.Refresh();
            if (before.Length != expectedLength || before.LastWriteTimeUtc != expectedWriteTime)
                throw new IOException($"Watched source changed while its fingerprint was being calculated: {file.Path}");
            var relative = batch.IsSingleFile
                ? Path.GetFileName(file.Path)
                : Path.GetRelativePath(batch.SourcePath, file.Path);
            manifest.Append(file.Kind).Append(':').Append(Normalize(relative)).Append(':')
                .Append(expectedLength).Append(':').Append(Convert.ToHexStringLower(digest)).Append('\n');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));
    }

    private static string Normalize(string value) => value.Replace('\\', '/').Trim().ToUpperInvariant();
}

public static class WatchedFolderAgent
{
    public static async Task<int> RunAsync(
        string api, Guid watchId, string token, CancellationToken cancellationToken = default)
    {
        var tracker = new WatchedFolderStabilityTracker();
        var state = WatchCompletionState.Load(watchId);
        AgentLog.Info($"Starting watched-folder enrollment {watchId:D}.");
        while (!cancellationToken.IsCancellationRequested)
        {
            CaptureWatchedFolderSettings? settings = null;
            try
            {
                var configuration = await CaptureSessionUploader.GetWatchAsync(api, watchId, token, cancellationToken);
                settings = CaptureWatchedFolderSettings.From(configuration.ScannerSettings);
                if (!Path.IsPathFullyQualified(settings.InputPath))
                    throw new InvalidDataException("The watched-folder input path must be absolute or a UNC network path.");
                Directory.CreateDirectory(settings.InputPath);
                Directory.CreateDirectory(Path.Combine(settings.InputPath, settings.ProcessedFolder));
                Directory.CreateDirectory(Path.Combine(settings.InputPath, settings.ErrorFolder));
                var grouping = CaptureFolderImportSettings.GroupingMode(configuration.ScannerSettings);
                var batches = WatchedFolderDiscovery.Discover(settings.InputPath, grouping,
                    settings.ProcessedFolder, settings.ErrorFolder);
                var ready = tracker.Observe(batches, DateTimeOffset.UtcNow,
                    TimeSpan.FromSeconds(settings.StabilitySeconds));
                foreach (var batch in ready)
                {
                    await ProcessBatchAsync(api, watchId, token, settings, batch, state, cancellationToken);
                    tracker.Forget(batch.Key);
                }
                await CaptureSessionUploader.HeartbeatWatchAsync(api, watchId, token, null, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (CaptureWatchEnrollmentUnavailableException exception)
            {
                AgentLog.Info("Watch enrollment is unavailable.");
                return 4;
            }
            catch (Exception exception)
            {
                AgentLog.Error(exception);
                try { await CaptureSessionUploader.HeartbeatWatchAsync(api, watchId, token, "Watched-folder processing failed.", cancellationToken); }
                catch (Exception heartbeatError) { AgentLog.Error(heartbeatError); }
            }
            await Task.Delay(TimeSpan.FromSeconds(settings?.PollSeconds ?? 5), cancellationToken);
        }
        return 0;
    }

    private static async Task ProcessBatchAsync(
        string api, Guid watchId, string watchToken, CaptureWatchedFolderSettings settings,
        WatchedFolderBatch batch, WatchCompletionState state, CancellationToken cancellationToken)
    {
        if (state.Contains(batch.Signature))
        {
            MoveBatch(batch, Path.Combine(settings.InputPath, settings.ProcessedFolder));
            state.Remove(batch.Signature);
            return;
        }
        var sourceFingerprint = await WatchedFolderSourceFingerprint.ComputeAsync(batch, cancellationToken);
        Exception? failure = null;
        for (var attempt = 0; attempt <= settings.RetryCount; attempt++)
        {
            if (state.Contains(batch.Signature))
            {
                try
                {
                    MoveBatch(batch, Path.Combine(settings.InputPath, settings.ProcessedFolder));
                    state.Remove(batch.Signature);
                    return;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    failure = exception;
                    if (attempt < settings.RetryCount)
                        await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt + 1))), cancellationToken);
                    continue;
                }
            }
            CaptureAgentCreatedSession? created = null;
            try
            {
                created = await CaptureSessionUploader.CreateWatchedSessionAsync(api, watchId, watchToken,
                    batch.Name, batch.RelativePath, sourceFingerprint, batch.Files.Count,
                    await ReadSidecarMetadataAsync(batch.SidecarFiles, cancellationToken), cancellationToken);
                if (!created.UploadRequired)
                {
                    MoveBatch(batch, Path.Combine(settings.InputPath, settings.ProcessedFolder));
                    state.Remove(batch.Signature);
                    AgentLog.Info($"Watched-folder duplicate '{batch.RelativePath}' matched session {created.Session.SessionId:D}; no document was recreated.");
                    return;
                }
                await CaptureSessionUploader.UploadFilesAsync(api, created, batch.Files, cancellationToken);
                state.Add(batch.Signature);
                MoveBatch(batch, Path.Combine(settings.InputPath, settings.ProcessedFolder));
                state.Remove(batch.Signature);
                AgentLog.Info($"Watched-folder batch '{batch.RelativePath}' queued with {batch.Files.Count} file(s).");
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException and not CaptureWatchEnrollmentUnavailableException)
            {
                failure = exception;
                if (created is not null)
                    await CaptureSessionUploader.TryReportFailureAsync(api, created.Session.SessionId,
                        created.AgentToken, "WatchedFolderImportFailed", "Watched-folder import failed.", CancellationToken.None);
                if (attempt < settings.RetryCount)
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt + 1))), cancellationToken);
            }
        }
        var moved = MoveBatch(batch, Path.Combine(settings.InputPath, settings.ErrorFolder));
        state.Remove(batch.Signature);
        var errorPath = batch.IsSingleFile ? moved + ".error.txt" : Path.Combine(moved, ".contentverse-error.txt");
        File.WriteAllText(errorPath,
            $"{DateTimeOffset.UtcNow:O}{Environment.NewLine}Watched-folder import failed ({failure?.GetType().Name ?? "UnknownError"}).");
        throw new InvalidOperationException($"Watched-folder batch '{batch.RelativePath}' moved to errors after all retries.", failure);
    }

    private static string MoveBatch(WatchedFolderBatch batch, string destinationRoot)
    {
        Directory.CreateDirectory(destinationRoot);
        var name = Path.GetFileName(batch.SourcePath.TrimEnd(Path.DirectorySeparatorChar));
        var destination = UniquePath(Path.Combine(destinationRoot, name), batch.IsSingleFile);
        if (batch.IsSingleFile)
        {
            File.Move(batch.SourcePath, destination);
            foreach (var sidecar in batch.SidecarFiles)
                File.Move(sidecar, UniquePath(Path.Combine(destinationRoot, Path.GetFileName(sidecar)), true));
        }
        else Directory.Move(batch.SourcePath, destination);
        return destination;
    }

    private static async ValueTask<IReadOnlyDictionary<string, string?>> ReadSidecarMetadataAsync(
        IReadOnlyList<string> sidecars, CancellationToken cancellationToken)
    {
        var parsed = new List<IReadOnlyDictionary<string, string?>>(sidecars.Count);
        foreach (var sidecar in sidecars)
            parsed.Add(await CaptureSidecarMetadata.ReadFileAsync(sidecar, cancellationToken));
        return CaptureSidecarMetadata.Merge(parsed);
    }

    private static string UniquePath(string desired, bool file)
    {
        if (!File.Exists(desired) && !Directory.Exists(desired)) return desired;
        var suffix = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
        return file
            ? Path.Combine(Path.GetDirectoryName(desired)!, $"{Path.GetFileNameWithoutExtension(desired)}-{suffix}{Path.GetExtension(desired)}")
            : $"{desired}-{suffix}";
    }
}

public sealed class WatchCompletionState
{
    private const int MaximumStateBytes = 1_048_576;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly HashSet<string> _completed;
    private WatchCompletionState(string path, IEnumerable<string> completed)
    {
        _path = path;
        _completed = completed.ToHashSet(StringComparer.Ordinal);
    }

    public static WatchCompletionState Load(Guid watchId)
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Contentverse", "CaptureAgent", "watches");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, $"{watchId:N}.json");
        try
        {
            var values = File.Exists(path)
                ? JsonSerializer.Deserialize<string[]>(BoundedLocalTextFile.Read(path, MaximumStateBytes), JsonOptions)
                : null;
            return new(path, values ?? []);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        { return new(path, []); }
    }

    public bool Contains(string signature) => _completed.Contains(signature);
    public void Add(string signature) { _completed.Add(signature); Save(); }
    public void Remove(string signature) { if (_completed.Remove(signature)) Save(); }
    private void Save() => File.WriteAllText(_path, JsonSerializer.Serialize(_completed.Order(), JsonOptions));
}

internal sealed partial class NaturalPathComparer : IComparer<string>
{
    public static NaturalPathComparer Instance { get; } = new();
    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right)) return 0;
        if (left is null) return -1;
        if (right is null) return 1;
        var a = Parts().Matches(left).Select(match => match.Value).ToArray();
        var b = Parts().Matches(right).Select(match => match.Value).ToArray();
        for (var index = 0; index < Math.Min(a.Length, b.Length); index++)
        {
            var comparison = long.TryParse(a[index], out var an) && long.TryParse(b[index], out var bn)
                ? an.CompareTo(bn)
                : StringComparer.OrdinalIgnoreCase.Compare(a[index], b[index]);
            if (comparison != 0) return comparison;
        }
        return a.Length.CompareTo(b.Length);
    }

    [GeneratedRegex(@"\d+|\D+", RegexOptions.CultureInvariant)]
    private static partial Regex Parts();
}
