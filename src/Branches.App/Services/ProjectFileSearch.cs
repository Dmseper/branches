using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Branches.App.Services;

/// <summary>Enumerates filesystem results off the UI thread with bounded buffering.</summary>
internal static class ProjectFileSearch
{
    internal static async IAsyncEnumerable<IReadOnlyList<ProjectFileSearchResult>> ReadBatchesAsync(
        IProjectFilesService service, string root, string query, bool showIgnored,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;
        var channel = Channel.CreateBounded<ProjectFileSearchResult>(256);
        var producer = Task.Run(async () =>
        {
            try
            {
                await foreach (var result in service.SearchAsync(root, query, showIgnored, token).ConfigureAwait(false))
                    await channel.Writer.WriteAsync(result, token).ConfigureAwait(false);
                channel.Writer.TryComplete();
            }
            catch (Exception ex) { channel.Writer.TryComplete(ex); }
        }, CancellationToken.None);

        try
        {
            while (await channel.Reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                var batch = new List<ProjectFileSearchResult>();
                while (batch.Count < 128 && channel.Reader.TryRead(out var result))
                    batch.Add(result);
                yield return batch;
            }
        }
        finally
        {
            stop.Cancel();
            await producer.ConfigureAwait(false);
        }
    }
}
