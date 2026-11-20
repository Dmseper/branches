using System.Text.RegularExpressions;
using Branches.App.Models;

namespace Branches.App.ViewModels;

internal static class LogQueryBuilder
{
    private static readonly Regex HashPattern = new("^[0-9a-fA-F]{7,40}$", RegexOptions.Compiled);

    internal static bool IsHashLike(string text) => HashPattern.IsMatch(text.Trim());

    internal static LogQuery Build(IReadOnlyList<string> refs, string textFilter, string authorFilter,
        string pathFilter, DateTime? since, DateTime? until)
    {
        var text = IsHashLike(textFilter) ? null : textFilter.Trim();
        var paths = pathFilter.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new LogQuery(refs, string.IsNullOrEmpty(text) ? null : text,
            string.IsNullOrWhiteSpace(authorFilter) ? null : authorFilter.Trim(),
            since?.Date, until?.Date.AddDays(1).AddSeconds(-1), paths.Length == 0 ? null : paths);
    }

    internal static string Signature(LogQuery query, string? repositoryFilter, IReadOnlyCollection<string>? branchSources) =>
        string.Join('\u001f', string.Join(',', query.Refs), query.Text, query.Author, query.Since?.ToString("O"),
            query.Until?.ToString("O"), string.Join(';', query.Paths ?? []), repositoryFilter,
            branchSources is null ? "" : string.Join(';', branchSources));
}
