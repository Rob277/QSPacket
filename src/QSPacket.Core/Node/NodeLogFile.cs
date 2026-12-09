namespace QSPacket.Core.Node;

/// <summary>
/// A plain text log of what the node did, kept beside the configuration and
/// rotated so it cannot grow without bound.
/// <para>
/// The console is a screen, not a record: it is capped and it dies with the
/// window. A sysop who reports a fault needs the lines from before it, so the
/// same lines are written here. A log that cannot be written is not a reason to
/// stop the node, so every fault is swallowed: the console still shows the line.
/// </para>
/// </summary>
public sealed class NodeLogFile : IDisposable
{
    /// <summary>One file's worth before the oldest is dropped.</summary>
    public const long DefaultMaxBytes = 1_000_000;

    /// <summary>How many rotated files are kept beside the current one.</summary>
    public const int DefaultKeep = 3;

    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly int _keep;

    private StreamWriter? _writer;
    private long _written;
    private bool _disposed;

    public NodeLogFile(string path, long maxBytes = DefaultMaxBytes, int keep = DefaultKeep)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(keep);

        _path = path;
        _maxBytes = maxBytes;
        _keep = keep;
    }

    /// <summary>The file being written now.</summary>
    public string Path => _path;

    /// <summary>True once a line has been written, so a test can tell.</summary>
    public bool HasWritten { get; private set; }

    /// <summary>
    /// Appends one line, with the time it happened. A fault is swallowed: a log
    /// that cannot be written must not take the node down with it.
    /// </summary>
    public void Write(string line)
    {
        lock (_gate)
        {
            if (_disposed) return;

            // A log is shared with other people, so a secret is never written
            // to it even if it reached the console some other way.
            string text = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {SecretRedaction.Redact(line)}{Environment.NewLine}";

            try
            {
                if (_writer is null) Open();

                // Rotate before the line that would overflow, so a single line
                // is never split across two files.
                if (_written > 0 && _written + text.Length > _maxBytes) Rotate();

                _writer!.Write(text);
                _writer.Flush();

                _written += text.Length;
                HasWritten = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
            {
                // The console still shows the line; the file is best effort.
                Close();
            }
        }
    }

    private void Open()
    {
        string? dir = System.IO.Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // Shared for read and delete: a sysop can open the log in an editor
        // while the node runs, and a cleanup can remove the file.
        _writer = new StreamWriter(
            new FileStream(
                _path, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete),
            System.Text.Encoding.UTF8);

        _written = new FileInfo(_path).Exists ? new FileInfo(_path).Length : 0;
    }

    /// <summary>
    /// Drops the oldest file and shifts the rest up, so the current file starts
    /// empty. A file that cannot be moved is skipped rather than fatal.
    /// </summary>
    private void Rotate()
    {
        Close();

        try
        {
            if (_keep == 0)
            {
                File.Delete(_path);
            }
            else
            {
                File.Delete($"{_path}.{_keep}");

                for (int i = _keep - 1; i >= 1; i--)
                {
                    string from = $"{_path}.{i}";
                    if (File.Exists(from)) File.Move(from, $"{_path}.{i + 1}", overwrite: true);
                }

                if (File.Exists(_path)) File.Move(_path, $"{_path}.1", overwrite: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Keep writing to the same file rather than lose the log.
        }

        _written = 0;
        Open();
    }

    private void Close()
    {
        try { _writer?.Dispose(); } catch (Exception) { /* closing */ }

        _writer = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;

            _disposed = true;
            Close();
        }
    }
}
