using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Branches.App.ViewModels;

namespace Branches.App.Services;

internal sealed record QuestionRecord(string Repository, IReadOnlyList<QuestionLocation> Locations, string Excerpt, string Question);
internal sealed record QuestionListRecord(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<QuestionRecord> Items, bool IsArchived = false, string? ProjectPath = null, string? ProjectName = null)
{
    [JsonIgnore] public string? Revision { get; init; }
}

internal sealed class QuestionHistoryStore(string directory)
{
    public static QuestionHistoryStore OpenDefault() => new(Path.Combine(Path.GetDirectoryName(JsonSettingsService.DefaultFilePath)!, "questions"));

    public IReadOnlyList<QuestionListRecord> Load()
    {
        var records = new List<QuestionListRecord>();
        if (!Directory.Exists(directory)) return records;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (JsonSerializer.Deserialize<QuestionListRecord>(stream) is not { Name: not null, Items: not null } record
                        || record.Id != id || !record.Items.All(IsValid))
                        throw new JsonException($"Invalid question list {id:N}");
                    stream.Position = 0;
                    records.Add(record with { Revision = Fingerprint(stream) });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Write(ex); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write(ex); }
        return records;
    }

    private static bool IsValid(QuestionRecord item) =>
        item is { Repository: not null, Excerpt: not null, Question: not null, Locations: not null }
        && item.Locations.All(location => location is { Path: not null, Revision: not null, Lines: not null });

    private static string Fingerprint(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));

    // Hold the same lock across comparison and publication, including deletion by another instance.
    private FileStream LockHistory() => new(Path.Combine(directory, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);

    private static bool Matches(string path, string? revision)
    {
        if (revision is null) return !File.Exists(path);
        using var stream = File.OpenRead(path);
        return Fingerprint(stream) == revision;
    }

    public bool Save(QuestionListRecord record, ref string? revision)
    {
        var path = ListPath(record.Id);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            using var lease = LockHistory();
            if (!Matches(path, revision)) return false;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(record);
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: revision is not null);
            revision = Convert.ToHexString(SHA256.HashData(bytes));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write(ex);
            return false;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write(ex); }
        }
    }

    public bool Delete(Guid id, string? revision)
    {
        try
        {
            var path = ListPath(id);
            if (!Directory.Exists(directory)) return revision is null;
            using var lease = LockHistory();
            if (!Matches(path, revision)) return false;
            File.Delete(path + ".tmp");
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Write(ex);
            return false;
        }
    }

    private string ListPath(Guid id) => Path.Combine(directory, $"{id:N}.json");
}
