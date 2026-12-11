using System.Diagnostics;
using System.Text;
using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Shared process runner with a timeout: terminates an unresponsive process and its children.</summary>
internal static class ProcessRunner
{
    private static readonly string[] RepositoryVariables =
    [
        "GIT_DIR", "GIT_COMMON_DIR", "GIT_WORK_TREE", "GIT_IMPLICIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX",
        "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_SHALLOW_FILE", "GIT_GRAFT_FILE", "GIT_REPLACE_REF_BASE",
        "GIT_NAMESPACE", "GIT_QUARANTINE_PATH", "GIT_LITERAL_PATHSPECS", "GIT_GLOB_PATHSPECS", "GIT_NOGLOB_PATHSPECS", "GIT_ICASE_PATHSPECS"
    ];

    public static void ApplyGitEnvironment(IDictionary<string, string?> environment)
    {
        // Branches selects the repository through its working directory, even when launched from a Git hook.
        foreach (var variable in RepositoryVariables) environment.Remove(variable);
        // Disable interactive prompts: without a console, they would wait indefinitely.
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GCM_INTERACTIVE"] = "never";
        // English output is required for GitErrorFormatter to identify failures. Use C.UTF-8 rather than C: on Linux, the C locale
        // handles case-insensitive matching only for Latin letters, so the filter "бор" would not match author "Борис". Clear LANGUAGE
        // to prevent gettext from overriding the locale. Where C.UTF-8 is unavailable (macOS), the locale falls back to C.
        environment["LC_ALL"] = "C.UTF-8";
        environment["LANGUAGE"] = "";
        // Do not launch a message editor: it would hang without a console, and the default message is suitable (merge, rebase --continue).
        environment["GIT_EDITOR"] = "true";
        environment["GIT_MERGE_AUTOEDIT"] = "no";
    }

    public static ProcessStartInfo CreateStartInfo(string fileName, string? workingDirectory) => new()
    {
        FileName = fileName,
        WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        CreateNoWindow = true,
        StandardInputEncoding = new UTF8Encoding(false),
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8
    };

    /// <summary>The stderr retention limit: errors are short, but fetch or clone progress may continue for a long time; excess output is drained and discarded.</summary>
    private const int MaxErrorCharacters = 1_000_000;

    /// <summary>How long to wait for a terminated process and its output to drain: a child that inherited the pipe must not block indefinitely.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(5);

    /// <param name="outputLimit">
    /// The stdout limit in characters (null means unlimited). Exceeding it stops the process
    /// and sets <see cref="GitResult.OutputTruncated"/> on the result, preventing git show of a large file from consuming gigabytes of memory.
    /// </param>
    public static async Task<GitResult> RunAsync(ProcessStartInfo startInfo, string notFoundMessage, TimeSpan timeout, CancellationToken cancellationToken,
        int? outputLimit = null, string? standardInput = null, IReadOnlySet<int>? outputLines = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var group = LinuxGitProcessGroup.TryCreate(startInfo);
        using var process = StartProcess(startInfo, group, notFoundMessage, out var invocation);

        if (standardInput is null) process.StandardInput.Close();
        using var limitSource = new CancellationTokenSource();
        // A requested file line can start with a UTF-8 BOM. It is part of the Git blob's text, not pipe metadata.
        using var fileOutput = outputLines is null ? null : new StreamReader(process.StandardOutput.BaseStream, new UTF8Encoding(false),
            detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        var stdout = new BoundedReader(fileOutput ?? process.StandardOutput, outputLimit ?? int.MaxValue, limitSource.Cancel, outputLines);
        var stderr = new BoundedReader(process.StandardError, MaxErrorCharacters, null);

        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token, limitSource.Token);
        async Task WriteInputAsync()
        {
            if (standardInput is null) return;
            try
            {
                using var input = process.StandardInput;
                await input.WriteAsync(standardInput.AsMemory(), linked.Token);
            }
            catch (IOException) { /* Git can exit early, for example on an invalid repository. */ }
        }
        try
        {
            await WaitForCommandAsync(process, group, invocation, Task.WhenAll(WriteInputAsync(), stdout.Completion, stderr.Completion), linked.Token);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested) throw;
            if (stdout.Truncated) return new GitResult(false, stdout.Text, stderr.Text, -1, OutputTruncated: true);
            return new GitResult(false, stdout.Text, stderr.Text, -1, TimedOut: true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (stdout.Truncated) return new GitResult(false, stdout.Text, stderr.Text, -1, OutputTruncated: true);
        return new GitResult(process.ExitCode == 0, stdout.Text, stderr.Text, process.ExitCode);
    }

    internal static async Task<GitResult> RunPreparedReferenceTransactionAsync(ProcessStartInfo startInfo, string notFoundMessage,
        string updates, Func<CancellationToken, Task<bool>> canCommit, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var group = LinuxGitProcessGroup.TryCreate(startInfo);
        using var process = StartProcess(startInfo, group, notFoundMessage, out var invocation);
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);
        var stderr = new BoundedReader(process.StandardError, MaxErrorCharacters, null);
        var response = ExchangeAsync();
        try { await WaitForCommandAsync(process, group, invocation, Task.WhenAll(response, stderr.Completion), linked.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GitResult(false, "", stderr.Text, -1, TimedOut: true);
        }

        var status = await response;
        return new GitResult(process.ExitCode == 0 && status is not null, status ?? "", stderr.Text, process.ExitCode);

        async Task<string?> ExchangeAsync()
        {
            // Git aborts an explicit transaction when stdin closes before commit.
            using var input = process.StandardInput;
            if (!await SendAsync("start\n" + updates + "prepare\n") ||
                await process.StandardOutput.ReadLineAsync(linked.Token) != "start: ok" ||
                await process.StandardOutput.ReadLineAsync(linked.Token) != "prepare: ok") return null;

            var command = await canCommit(linked.Token) ? "commit" : "abort";
            linked.Token.ThrowIfCancellationRequested();
            if (!await SendAsync(command + "\n")) return null;
            var expected = command + ": ok";
            return await process.StandardOutput.ReadLineAsync(linked.Token) == expected ? expected : null;

            async Task<bool> SendAsync(string line)
            {
                try
                {
                    await input.WriteAsync(line.AsMemory(), linked.Token);
                    await input.FlushAsync(linked.Token);
                    return true;
                }
                catch (IOException) { return false; }
            }
        }
    }

    /// <summary>Bounded raw stdout; never pass image bytes through a text decoder.</summary>
    public static async Task<BinaryGitResult> RunBinaryAsync(ProcessStartInfo startInfo, string notFoundMessage,
        TimeSpan timeout, CancellationToken cancellationToken, int outputLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputLimit);
        cancellationToken.ThrowIfCancellationRequested();
        using var group = LinuxGitProcessGroup.TryCreate(startInfo);
        using var process = StartProcess(startInfo, group, notFoundMessage, out var invocation);
        process.StandardInput.Close();
        using var limitSource = new CancellationTokenSource();
        using var output = new MemoryStream();
        var truncated = false;
        var reading = true;
        async Task ReadBytesAsync()
        {
            var buffer = new byte[8192];
            try
            {
                int count;
                while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer)) > 0)
                {
                    lock (output)
                    {
                        if (!reading) return;
                        var room = outputLimit - (int)output.Length;
                        output.Write(buffer, 0, Math.Min(count, room));
                        if (count <= room) continue;
                        truncated = true;
                    }
                    limitSource.Cancel();
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
        var stdout = ReadBytesAsync();
        var stderr = new BoundedReader(process.StandardError, MaxErrorCharacters, null);
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token, limitSource.Token);
        var timedOut = false;
        try { await WaitForCommandAsync(process, group, invocation, Task.WhenAll(stdout, stderr.Completion), linked.Token); }
        catch (OperationCanceledException)
        {
            timedOut = timeoutSource.IsCancellationRequested;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var exit = process.HasExited ? process.ExitCode : -1;
        lock (output)
        {
            reading = false;
            return new BinaryGitResult(!truncated && !timedOut && exit == 0, output.ToArray(), stderr.Text,
                exit, timedOut, truncated);
        }
    }

    private static Process StartProcess(ProcessStartInfo original, LinuxGitProcessGroup? group, string notFoundMessage, out string? invocation)
    {
        invocation = LinuxGitCommandChildren.NewInvocation(original.FileName);
        var startInfo = group?.StartInfo ?? original;
        var process = new Process { StartInfo = startInfo };
        string? previous = null;
        var hadPrevious = invocation is not null && startInfo.Environment.TryGetValue(LinuxGitCommandChildren.Variable, out previous);
        try
        {
            if (invocation is not null) startInfo.Environment[LinuxGitCommandChildren.Variable] = invocation;
            process.Start();
            return process;
        }
        catch (Exception ex)
        {
            process.Dispose();
            if (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
                throw new InvalidOperationException(notFoundMessage, ex);
            throw;
        }
        finally
        {
            if (invocation is not null)
            {
                if (hadPrevious) startInfo.Environment[LinuxGitCommandChildren.Variable] = previous;
                else startInfo.Environment.Remove(LinuxGitCommandChildren.Variable);
            }
        }
    }

    private static async Task WaitForCommandAsync(Process process, LinuxGitProcessGroup? group, string? invocation, Task streams, CancellationToken token)
    {
        var completion = Task.WhenAll(process.WaitForExitAsync(), FinishStreamsAsync());
        try
        {
            await completion.WaitAsync(token);
            group?.Complete();
        }
        catch (OperationCanceledException)
        {
            if (group is null) Kill(process);
            else group.Cancel();
            if (group?.UsesSupervisor != true)
                LinuxGitCommandChildren.Terminate(process, invocation, matchForegroundPipes: group is null);
            try { await completion.WaitAsync(Grace); }
            catch (TimeoutException)
            {
                Kill(process);
                if (group?.UsesSupervisor == true)
                    LinuxGitCommandChildren.Terminate(process, invocation, matchForegroundPipes: false);
            }
            catch (OperationCanceledException) { }
            throw;
        }

        async Task FinishStreamsAsync()
        {
            try { await streams; }
            finally
            {
                if (token.IsCancellationRequested) group?.Cancel();
                else group?.OutputDrained();
            }
        }
    }

    private static void Kill(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    /// <summary>
    /// Reads a stream to the end while retaining no more than the limit. With <c>onLimit</c>, calls it and stops reading when exceeded (the process will be terminated);
    /// without <c>onLimit</c>, drains and discards excess data so the process cannot block on a full pipe.
    /// </summary>
    private sealed class BoundedReader
    {
        private readonly StringBuilder _text = new();
        private readonly object _gate = new();
        private volatile bool _truncated;
        private int _line = 1;

        public BoundedReader(StreamReader reader, int limit, Action? onLimit, IReadOnlySet<int>? outputLines = null) =>
            Completion = ReadAsync(reader, limit, onLimit, outputLines);

        public Task Completion { get; }

        public bool Truncated => _truncated;

        public string Text
        {
            get { lock (_gate) return _text.ToString(); }
        }

        private async Task ReadAsync(StreamReader reader, int limit, Action? onLimit, IReadOnlySet<int>? outputLines)
        {
            var buffer = new char[8192];
            try
            {
                int count;
                while ((count = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    if (_truncated) continue;
                    lock (_gate)
                    {
                        if (outputLines is null) AppendBounded(buffer.AsSpan(0, count), limit);
                        else AppendSelectedLines(buffer.AsSpan(0, count), limit, outputLines);
                    }
                    if (!_truncated || onLimit is null) continue;
                    onLimit();
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The process was terminated or the stream closed; retain the data already read.
            }
        }

        private void AppendBounded(ReadOnlySpan<char> text, int limit)
        {
            var room = limit - _text.Length;
            _text.Append(text[..Math.Min(text.Length, room)]);
            _truncated = text.Length > room;
        }

        private void AppendSelectedLines(ReadOnlySpan<char> text, int limit, IReadOnlySet<int> outputLines)
        {
            while (!text.IsEmpty && !_truncated)
            {
                var newline = text.IndexOf('\n');
                var count = newline < 0 ? text.Length : newline + 1;
                if (outputLines.Contains(_line)) AppendBounded(text[..count], limit);
                if (newline >= 0) _line++;
                text = text[count..];
            }
        }
    }
}
