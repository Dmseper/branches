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
        string? unused = null;
        return SaveChanges(record, ref revision, null, ref unused);
    }

    // Check both revisions under the same writer lock. Stage both files before publishing either.
    public bool SaveChanges(QuestionListRecord source, ref string? revision,
        QuestionListRecord? destination, ref string? destinationRevision)
    {
        var path = ListPath(source.Id);
        var target = destination is null ? null : ListPath(destination.Id);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        var pending = temporary + ".target";
        var backup = temporary + ".backup";
        var published = false;
        try
        {
            Directory.CreateDirectory(directory);
            using var lease = LockHistory();
            if (!Matches(path, revision) || (target is not null && !Matches(target, destinationRevision))) return false;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(source);
            File.WriteAllBytes(temporary, bytes);
            if (target is not null)
            {
                var other = JsonSerializer.SerializeToUtf8Bytes(destination);
                File.WriteAllBytes(pending, other);
                if (destinationRevision is null) File.Move(pending, target);
                else File.Replace(pending, target, backup);
                try { File.Move(temporary, path, overwrite: revision is not null); }
                catch
                {
                    if (destinationRevision is null) File.Delete(target);
                    else File.Move(backup, target, overwrite: true);
                    throw;
                }
                destinationRevision = Convert.ToHexString(SHA256.HashData(other));
            }
            else File.Move(temporary, path, overwrite: revision is not null);
            published = true;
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
            Cleanup(temporary);
            if (target is not null) Cleanup(pending);
            if (target is not null && published) Cleanup(backup);
        }

        static void Cleanup(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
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
