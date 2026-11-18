using System.Diagnostics;
using System.Text;
using Branches.App.Models;

namespace Branches.App.Git;

/// <summary>Shared process runner with a timeout: terminates an unresponsive process and its children.</summary>
internal static class ProcessRunner
{
    public static void ApplyGitEnvironment(IDictionary<string, string?> environment)
    {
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
        int? outputLimit = null, string? standardInput = null)
    {
        using var process = StartProcess(startInfo, notFoundMessage);

        if (standardInput is null) process.StandardInput.Close();
        using var limitSource = new CancellationTokenSource();
        var stdout = new BoundedReader(process.StandardOutput, outputLimit ?? int.MaxValue, limitSource.Cancel);
        var stderr = new BoundedReader(process.StandardError, MaxErrorCharacters, null);

        using var timeoutSource = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token, limitSource.Token);
        async Task WriteInputAsync()
        {
            if (standardInput is null) return;
            try { await process.StandardInput.WriteAsync(standardInput.AsMemory(), linked.Token); }
            catch (IOException) { /* Git can exit early, for example on an invalid repository. */ }
            finally { process.StandardInput.Close(); }
        }
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(linked.Token), WriteInputAsync());
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await WaitForExitAfterKillAsync(process);
            await DrainAsync(stdout, stderr);
            if (cancellationToken.IsCancellationRequested) throw;
            if (stdout.Truncated) return new GitResult(false, stdout.Text, stderr.Text, -1, OutputTruncated: true);
            return new GitResult(false, stdout.Text, stderr.Text, -1, TimedOut: true);
        }

        await DrainAsync(stdout, stderr);
        if (stdout.Truncated) return new GitResult(false, stdout.Text, stderr.Text, -1, OutputTruncated: true);
        return new GitResult(process.ExitCode == 0, stdout.Text, stderr.Text, process.ExitCode);
    }

    /// <summary>Bounded raw stdout; never pass image bytes through a text decoder.</summary>
    public static async Task<BinaryGitResult> RunBinaryAsync(ProcessStartInfo startInfo, string notFoundMessage,
        TimeSpan timeout, CancellationToken cancellationToken, int outputLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputLimit);
        cancellationToken.ThrowIfCancellationRequested();
        using var process = StartProcess(startInfo, notFoundMessage);
        process.StandardInput.Close();
        using var limitSource = new CancellationTokenSource();
        using var output = new MemoryStream();
        var truncated = false;
        async Task ReadBytesAsync()
        {
            var buffer = new byte[8192];
            try
            {
                int count;
                while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer)) > 0)
                {
                    var room = outputLimit - (int)output.Length;
                    output.Write(buffer, 0, Math.Min(count, room));
                    if (count <= room) continue;
                    truncated = true;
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
        try { await process.WaitForExitAsync(linked.Token); }
        catch (OperationCanceledException)
        {
            Kill(process);
            await WaitForExitAfterKillAsync(process);
            timedOut = timeoutSource.IsCancellationRequested;
        }
        // Close inherited pipes after a bounded grace period before disposing the byte buffer.
        try { await Task.WhenAll(stdout, stderr.Completion).WaitAsync(Grace); }
        catch (TimeoutException)
        {
            process.StandardOutput.Close();
            process.StandardError.Close();
            await stdout;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var exit = process.HasExited ? process.ExitCode : -1;
        return new BinaryGitResult(!truncated && !timedOut && exit == 0, output.ToArray(), stderr.Text,
            exit, timedOut, truncated);
    }

    private static Process StartProcess(ProcessStartInfo startInfo, string notFoundMessage)
    {
        var process = new Process { StartInfo = startInfo };
        try
        {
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
    }

    private static async Task WaitForExitAfterKillAsync(Process process)
    {
        using var grace = new CancellationTokenSource(Grace);
        try { await process.WaitForExitAsync(grace.Token); }
        catch (OperationCanceledException) { }
    }

    private static async Task DrainAsync(BoundedReader stdout, BoundedReader stderr)
    {
        using var grace = new CancellationTokenSource(Grace);
        try { await Task.WhenAll(stdout.Completion, stderr.Completion).WaitAsync(grace.Token); }
        catch (OperationCanceledException) { }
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

        public BoundedReader(StreamReader reader, int limit, Action? onLimit) => Completion = ReadAsync(reader, limit, onLimit);

        public Task Completion { get; }

        public bool Truncated => _truncated;

        public string Text
        {
            get { lock (_gate) return _text.ToString(); }
        }

        private async Task ReadAsync(StreamReader reader, int limit, Action? onLimit)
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
                        var room = limit - _text.Length;
                        _text.Append(buffer, 0, Math.Min(count, room));
                        if (count <= room) continue;
                        _truncated = true;
                    }
                    if (onLimit is null) continue;
                    onLimit();
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The process was terminated or the stream closed; retain the data already read.
            }
        }
    }
}
