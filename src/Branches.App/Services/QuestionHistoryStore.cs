using System.Text.Json;
using Branches.App.ViewModels;

namespace Branches.App.Services;

internal sealed record QuestionRecord(string Repository, IReadOnlyList<QuestionLocation> Locations, string Excerpt, string Question);
internal sealed record QuestionListRecord(Guid Id, string Name, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<QuestionRecord> Items, bool IsArchived = false);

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
                    if (JsonSerializer.Deserialize<QuestionListRecord>(stream) is { Name: not null, Items: not null } record && record.Id == id)
                        records.Add(record);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { AppLog.Write(ex); }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write(ex); }
        return records;
    }

    public bool Save(QuestionListRecord record)
    {
        var path = ListPath(record.Id);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(directory);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, record);
            File.Move(temporary, path, overwrite: true);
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

    public bool Delete(Guid id)
    {
        try
        {
            var path = ListPath(id);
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
