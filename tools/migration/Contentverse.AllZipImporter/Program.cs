using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Contentverse.AllZipImporter;
using Contentverse.Infrastructure.PostgreSql;
using Contentverse.Infrastructure.Storage;
using Contentverse.Modules.Repository;
using Contentverse.Modules.Audit;
using Npgsql;

var arguments = ParseArgs(args);
var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
if (!arguments.TryGetValue("archive", out var archivePath) || !File.Exists(archivePath))
    return Fail("--archive must identify an existing all.zip file.");
if (!arguments.TryGetValue("tenant", out var tenantId) || string.IsNullOrWhiteSpace(tenantId))
    return Fail("--tenant is required.");
if (!arguments.TryGetValue("legacy-document-id", out var legacyDocumentId) || string.IsNullOrWhiteSpace(legacyDocumentId))
    return Fail("--legacy-document-id is required.");

var apply = arguments.ContainsKey("apply");
var roomId = arguments.TryGetValue("room-id", out var roomValue) && Guid.TryParse(roomValue, out var parsedRoom) ? parsedRoom : (Guid?)null;
var name = arguments.GetValueOrDefault("name") ?? $"Legacy document {legacyDocumentId}";
var actor = arguments.GetValueOrDefault("actor") ?? "legacy-allzip-importer";
var documentId = DeterministicDocumentId(tenantId, roomId, legacyDocumentId);

using var archive = ZipFile.OpenRead(archivePath);
var candidates = archive.Entries.Where(x => !string.IsNullOrEmpty(x.Name)).Select((entry, ordinal) =>
{
    var classification = LegacyArtifactClassifier.Classify(entry.FullName);
    return new { Entry = entry, Classification = classification, Ordinal = ordinal };
}).ToList();

var report = new
{
    mode = apply ? "Apply" : "DryRun",
    archive = Path.GetFullPath(archivePath),
    tenantId,
    roomId,
    legacyDocumentId,
    documentId,
    totalEntries = candidates.Count,
    importableEntries = candidates.Count(x => !x.Classification.Skip),
    skippedEntries = candidates.Count(x => x.Classification.Skip),
    totalPlaintextBytes = candidates.Where(x => !x.Classification.Skip).Sum(x => x.Entry.Length),
    entries = candidates.Select(x => new
    {
        x.Entry.FullName,
        x.Entry.Length,
        artifactType = x.Classification.ArtifactType.ToString(),
        x.Classification.PageNumber,
        x.Classification.Skip,
        x.Classification.Reason
    })
};

if (!apply)
{
    Console.WriteLine(JsonSerializer.Serialize(report, jsonOptions));
    return 0;
}

foreach (var required in new[] { "connection", "storage-root", "key-id", "key" })
    if (!arguments.ContainsKey(required)) return Fail($"--{required} is required with --apply.");

await using var dataSource = NpgsqlDataSource.Create(arguments["connection"]);
var repository = new PostgreSqlDocumentRepository(dataSource);
if (await repository.FindByIdAsync(tenantId, documentId) is not null)
{
    Console.WriteLine(JsonSerializer.Serialize(new { mode = "Apply", status = "AlreadyImported", tenantId, documentId, legacyDocumentId }, jsonOptions));
    return 0;
}

var storageOptions = new StorageOptions
{
    Enabled = true,
    Provider = "Filesystem",
    StorageId = arguments.GetValueOrDefault("storage-id") ?? "primary",
    DisplayName = arguments.GetValueOrDefault("storage-name") ?? "Primary encrypted storage",
    RootPath = arguments["storage-root"],
    CurrentKeyId = arguments["key-id"],
    EncryptionKeys = new Dictionary<string, string> { [arguments["key-id"]] = arguments["key"] }
};
var objectStore = new EncryptedFilesystemObjectStore(storageOptions, new ConfigurationObjectEncryptionKeyProvider(storageOptions));
var service = new DocumentContentService(repository, objectStore);
var streams = new List<Stream>();
try
{
    var uploads = candidates.Where(x => !x.Classification.Skip).Select(x =>
    {
        var stream = x.Entry.Open();
        streams.Add(stream);
        return new DocumentArtifactUpload(stream, Path.GetFileName(x.Entry.FullName), x.Classification.MediaType,
            x.Classification.ArtifactType, x.Classification.PageNumber, x.Ordinal);
    }).ToList();
    var manifest = await service.CreateAsync(new CreateDocumentContentCommand(
        tenantId, roomId, documentId, name, $"Imported from legacy document {legacyDocumentId}", actor, uploads));
    await new PostgreSqlAuditTrail(dataSource).AppendAsync(new AuditEvent(
        Guid.NewGuid(), tenantId, actor, AuditAction.LegacyDocumentImported, "Document", documentId.ToString(), true, null,
        new Dictionary<string, string>
        {
            ["legacyDocumentId"] = legacyDocumentId,
            ["versionId"] = manifest.Version.VersionId.ToString(),
            ["artifactCount"] = manifest.Artifacts.Count.ToString(),
            ["skippedEntryCount"] = candidates.Count(x => x.Classification.Skip).ToString()
        }, DateTimeOffset.UtcNow));
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        mode = "Apply",
        status = "Imported",
        tenantId,
        legacyDocumentId,
        documentId = manifest.Document.DocumentId,
        versionId = manifest.Version.VersionId,
        artifactCount = manifest.Artifacts.Count,
        skippedEntries = candidates.Count(x => x.Classification.Skip)
    }, jsonOptions));
}
finally
{
    foreach (var stream in streams) stream.Dispose();
}
return 0;

static Dictionary<string, string> ParseArgs(string[] values)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < values.Length; i++)
    {
        var key = values[i].TrimStart('-');
        if (i + 1 < values.Length && !values[i + 1].StartsWith("--", StringComparison.Ordinal)) result[key] = values[++i];
        else result[key] = "true";
    }
    return result;
}

static Guid DeterministicDocumentId(string tenantId, Guid? roomId, string legacyDocumentId)
{
    var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId}\n{roomId}\n{legacyDocumentId}"));
    Span<byte> bytes = stackalloc byte[16];
    hash.AsSpan(0, 16).CopyTo(bytes);
    bytes[6] = (byte)((bytes[6] & 0x0f) | 0x50);
    bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
    return new Guid(bytes);
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine("Dry run: --archive <all.zip> --tenant <tenant> --legacy-document-id <id> [--room-id <uuid>] [--name <name>]");
    Console.Error.WriteLine("Apply additionally requires: --apply --connection <postgres> --storage-root <path> --key-id <id> --key <base64-32-byte-key>");
    return 2;
}
