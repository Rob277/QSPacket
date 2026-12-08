using System.Text;

namespace QSPacket.Core.Yapp;

/// <summary>Where a YAPP transfer has got to.</summary>
public enum YappState
{
    /// <summary>Nothing in progress; the session is a plain terminal.</summary>
    Idle,

    /// <summary>Sender: SI sent, waiting for RR.</summary>
    SendInit,

    /// <summary>Sender: header sent, waiting for RF / RT / RE.</summary>
    SendHeader,

    /// <summary>Sender: pushing data blocks.</summary>
    Sending,

    /// <summary>Sender: EF sent, waiting for AF.</summary>
    SendEndOfFile,

    /// <summary>Sender: ET sent, waiting for AT.</summary>
    SendEndOfSession,

    /// <summary>Receiver: armed for a sender's SI.</summary>
    WaitForSender,

    /// <summary>Receiver: RR sent, waiting for the header.</summary>
    ReceiveHeader,

    /// <summary>Receiver: taking data blocks.</summary>
    Receiving,

    /// <summary>Finished successfully.</summary>
    Done,

    /// <summary>Finished with an error.</summary>
    Failed,
}

/// <summary>Settings a transfer needs from its host.</summary>
public sealed class YappOptions
{
    /// <summary>Where received files are written.</summary>
    public required string ReceiveDirectory { get; init; }

    /// <summary>
    /// Data bytes per block. A block goes out as one frame, so this must leave
    /// room for the 2-3 byte frame header inside the link's paclen: 200 fits a
    /// 236-byte paclen with room to spare and is a sane default for a KISS port.
    /// </summary>
    public int BlockSize { get; init; } = 200;

    /// <summary>
    /// Continue a partially received file from where it stopped.
    /// <para>
    /// Off by default: YAPP identifies a file by name and size alone, so a
    /// *different* file that happens to share the name would be appended to
    /// rather than kept. Somebody has to say "resume this one" before that is a
    /// reasonable thing to do.
    /// </para>
    /// </summary>
    public bool AllowResume { get; init; }

    /// <summary>
    /// Ask for YappC (a checksum on every block) when receiving. Off by
    /// default: plain RF is what classic YAPP stations expect, and a sender
    /// that has never heard of RT will not answer one.
    /// </summary>
    public bool PreferChecksum { get; init; }
}

/// <summary>
/// One YAPP (WA7MBL Rev 1.1) file transfer, with the YappC checksum and
/// crash-recovery resume extensions, as a byte-stream state machine.
/// <para>
/// Sans I/O: text is fed in with <see cref="Feed"/> and taken out one frame at
/// a time with <see cref="TryTakeFrame"/>. The caller puts each returned frame
/// on the link as a single transmission, so a YAPP block never has to be
/// re-split to fit a paclen.
/// </para>
/// <para>
/// The frame codes matter for interoperability: AF is <c>ACK 03</c> and AT is
/// <c>ACK 04</c>, checksum mode is requested with <c>ACK ACK</c>, and a resume
/// request carries <c>R NUL offset NUL [C NUL]</c> — not the offset first.
/// </para>
/// </summary>
public sealed class YappSession
{
    /// <summary>
    /// The AX.25 PID YAPP travels under. YAPP is not a Layer-3 protocol, so its
    /// frames go as "no layer 3" — the same PID a plain terminal uses, which is
    /// why the application has to keep the two apart.
    /// </summary>
    public const byte Pid = 0xF0;

    // Control characters.
    private const byte Soh = 0x01;
    private const byte Stx = 0x02;
    private const byte Etx = 0x03;
    private const byte Eot = 0x04;
    private const byte Enq = 0x05;
    private const byte Ack = 0x06;
    private const byte Dle = 0x10;
    private const byte Nak = 0x15;
    private const byte Can = 0x18;

    // ACK subtypes.
    private const byte Rr = 0x01;   // receive ready
    private const byte Rf = 0x02;   // receive file (plain)
    private const byte Af = 0x03;   // acknowledge end of file
    private const byte At = 0x04;   // acknowledge end of session
    private const byte Ca = 0x05;   // cancel acknowledged

    /// <summary>A data block length byte of zero means 256 bytes.</summary>
    private const int FullBlock = 256;

    private readonly YappOptions _options;
    private readonly List<byte> _incoming = [];
    private readonly Queue<byte[]> _outgoing = new();

    private FileStream? _file;
    private long _total;
    private long _transferred;
    private int _siRetries;
    private TimeSpan _deadline;
    private string? _message;

    public YappSession(YappOptions options)
    {
        _options = options;
        if (options.BlockSize is < 1 or > 250)
            throw new ArgumentOutOfRangeException(nameof(options), "BlockSize must be 1..250.");
    }

    /// <summary>Raised whenever the state, progress or message changes.</summary>
    public event EventHandler? Updated;

    /// <summary>Raised for each control event worth showing the operator.</summary>
    public event EventHandler<string>? Log;

    public YappState State { get; private set; } = YappState.Idle;

    /// <summary>File being sent or received; empty until a header is known.</summary>
    public string FileName { get; private set; } = "";

    /// <summary>Size the far end announced, or the size we are sending.</summary>
    public long TotalBytes => _total;

    /// <summary>Bytes moved so far, including a resumed offset.</summary>
    public long BytesTransferred => _transferred;

    /// <summary>True once the far end asked for, or we asked for, YappC blocks.</summary>
    public bool UseChecksum { get; private set; }

    /// <summary>Why the transfer ended, for the log and the UI.</summary>
    public string? Message => _message;

    public bool IsActive => State is not (YappState.Idle or YappState.Done or YappState.Failed);

    public bool IsFinished => State is YappState.Done or YappState.Failed;

    /// <summary>True when the transfer finished without error.</summary>
    public bool Succeeded => State == YappState.Done;

    /// <summary>Arms the session to receive a file. Nothing is sent until an SI arrives.</summary>
    public void StartReceive()
    {
        if (IsActive) throw new InvalidOperationException("A transfer is already in progress.");

        Directory.CreateDirectory(_options.ReceiveDirectory);
        _incoming.Clear();
        _outgoing.Clear();
        _message = null;
        FileName = "";
        _total = 0;
        _transferred = 0;
        UseChecksum = false;
        State = YappState.WaitForSender;
        Arm(TimeSpan.FromMinutes(10));
        Raise();
    }

    /// <summary>Begins sending a file. The first frame is SI.</summary>
    public void StartSend(string filePath)
    {
        if (IsActive) throw new InvalidOperationException("A transfer is already in progress.");

        var info = new FileInfo(filePath);
        if (!info.Exists) throw new FileNotFoundException("No such file.", filePath);

        _file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        FileName = info.Name;
        _total = info.Length;
        _transferred = 0;
        _siRetries = 0;
        UseChecksum = false;
        _message = null;
        _incoming.Clear();
        _outgoing.Clear();
        State = YappState.SendInit;

        Send([Enq, 0x01]);
        Note($"Sending {FileName} ({_total} bytes)");
        Arm(TimeSpan.FromSeconds(20));
        Raise();
    }

    /// <summary>Takes bytes from the link. Handles arbitrary chunking.</summary>
    public void Feed(ReadOnlySpan<byte> incoming)
    {
        if (incoming.IsEmpty) return;

        foreach (byte b in incoming) _incoming.Add(b);
        Parse();
        Raise();
    }

    /// <summary>
    /// Takes the next frame to transmit, or returns false when there is
    /// nothing to send. Each frame belongs in one transmission of its own.
    /// </summary>
    public bool TryTakeFrame(out byte[] frame)
    {
        if (_outgoing.Count > 0)
        {
            frame = _outgoing.Dequeue();
            return true;
        }

        // The data blocks are produced on demand rather than queued up front:
        // a large file would otherwise sit in memory and the caller would lose
        // the frame boundaries it needs to respect the paclen.
        if (State == YappState.Sending && _file is not null)
        {
            var block = new byte[Math.Min(_options.BlockSize, Math.Max(0, _total - _transferred))];
            int read = block.Length == 0 ? 0 : _file.Read(block, 0, block.Length);

            if (read == 0)
            {
                _file.Dispose();
                _file = null;
                Send([Etx, 0x01]);
                State = YappState.SendEndOfFile;
                Arm(TimeSpan.FromSeconds(60));
                Note("End of file sent");
                Raise();
            }
            else
            {
                var buffer = new List<byte>(read + 4) { Stx, (byte)(read == FullBlock ? 0 : read) };
                for (int i = 0; i < read; i++) buffer.Add(block[i]);

                if (UseChecksum)
                {
                    byte sum = 0;
                    for (int i = 0; i < read; i++) sum = unchecked((byte)(sum + block[i]));
                    buffer.Add(sum);
                }

                _transferred += read;
                frame = [.. buffer];
                Raise();
                return true;
            }
        }

        // Reaching the end of the file above queued the ET. Hand it back in this
        // same call: a caller that stops at the first false would otherwise
        // leave the far end waiting for an end-of-file nobody sends.
        if (_outgoing.Count > 0)
        {
            frame = _outgoing.Dequeue();
            return true;
        }

        frame = [];
        return false;
    }

    /// <summary>Cancels the transfer and tells the far end why.</summary>
    public void Cancel(string reason = "Cancelled")
    {
        if (!IsActive) return;

        SendCancel(reason);
        Finish(false, reason);
    }

    /// <summary>Advances the inactivity timer.</summary>
    public void Tick(TimeSpan elapsed)
    {
        if (!IsActive) return;

        // A sender pushing blocks has its own pace; only the control exchanges
        // are timed.
        if (State == YappState.Sending) return;

        _deadline -= elapsed;
        if (_deadline > TimeSpan.Zero) return;

        if (State == YappState.SendInit && _siRetries < 5)
        {
            _siRetries++;
            Send([Enq, 0x01]);
            Note($"No answer, retrying SI ({_siRetries}/5)");
            Arm(TimeSpan.FromSeconds(20));
            Raise();
            return;
        }

        SendCancel("Timeout");
        Finish(false, "Timeout: no response from the far end");
    }

    /// <summary>Returns the session to idle so the terminal can carry on.</summary>
    public void Reset()
    {
        _file?.Dispose();
        _file = null;
        _incoming.Clear();
        _outgoing.Clear();
        _siRetries = 0;
        _total = 0;
        _transferred = 0;
        UseChecksum = false;
        State = YappState.Idle;
        Raise();
    }

    // ------------------------------------------------------------------ parsing

    private void Parse()
    {
        while (_incoming.Count >= 2 && IsActive)
        {
            byte first = _incoming[0];
            byte second = _incoming[1];

            // The far end can cancel at any point, in any state.
            if (first == Can)
            {
                if (_incoming.Count < 2 + second) return;
                string reason = Text(_incoming.GetRange(2, second));
                _incoming.RemoveRange(0, 2 + second);
                Note($"Cancelled by the far end: {reason}");
                Send([Ack, Ca]);
                Finish(false, string.IsNullOrEmpty(reason) ? "Cancelled by the far end" : reason);
                return;
            }

            // Text frames carry display text, not protocol; swallow them whole.
            if (first == Dle)
            {
                if (_incoming.Count < 2 + second) return;
                Note($"Text: {Text(_incoming.GetRange(2, second))}");
                _incoming.RemoveRange(0, 2 + second);
                continue;
            }

            bool consumed = State switch
            {
                YappState.SendInit or YappState.SendHeader or YappState.Sending
                    or YappState.SendEndOfFile or YappState.SendEndOfSession
                    => ParseAnswer(first, second),
                YappState.WaitForSender or YappState.ReceiveHeader => ParseControl(first, second),
                YappState.Receiving => ParseData(first, second),
                _ => Resync(),
            };

            if (!consumed) return;
        }
    }

    /// <summary>Answers a sender waits for: RR, RF, RT, RE, AF, AT, CA, NR.</summary>
    private bool ParseAnswer(byte first, byte second)
    {
        if (first == Ack)
        {
            _incoming.RemoveRange(0, 2);

            switch (second)
            {
                case Rr:
                    Note("RR: far end ready");
                    if (State == YappState.SendInit) SendHeader();
                    break;

                case Rf:
                case Ack:
                    // RT (ACK ACK) means the far end wants YappC blocks.
                    UseChecksum = second == Ack;
                    Note(UseChecksum ? "RT: sending with checksums" : "RF: sending plain");
                    if (State is YappState.SendInit or YappState.SendHeader) StartBlocks(0);
                    break;

                case Af:
                    Note("AF: end of file accepted");
                    if (State == YappState.SendEndOfFile)
                    {
                        Send([Eot, 0x01]);
                        State = YappState.SendEndOfSession;
                        Arm(TimeSpan.FromSeconds(60));
                    }
                    break;

                case At:
                    Note("AT: session accepted");
                    if (State == YappState.SendEndOfSession)
                        Finish(true, $"Sent {FileName} ({_transferred} bytes)");
                    break;

                case Ca:
                    Note("CA: far end acknowledged the cancel");
                    if (IsActive) Finish(false, "Cancelled by the far end");
                    break;

                default:
                    Note($"Ignored ACK {second:X2}");
                    break;
            }

            return true;
        }

        if (first == Nak)
        {
            if (_incoming.Count < 2 + second) return false;

            var payload = _incoming.GetRange(2, second);
            _incoming.RemoveRange(0, 2 + second);

            // RE (resume) is R NUL offset NUL, optionally followed by C NUL.
            if (payload.Count >= 2 && payload[0] == (byte)'R' && payload[1] == 0x00)
            {
                HandleResume(payload);
                return true;
            }

            string reason = Text(payload);
            Note($"NR: not ready: {reason}");
            Finish(false, string.IsNullOrEmpty(reason) ? "Far end not ready" : reason);
            return true;
        }

        return Resync();
    }

    /// <summary>The receiver's side: SI, HD, ET.</summary>
    private bool ParseControl(byte first, byte second)
    {
        if (first == Enq && second == 0x01)
        {
            _incoming.RemoveRange(0, 2);
            Note("SI: far end wants to send");
            Send([Ack, Rr]);
            State = YappState.ReceiveHeader;
            Arm(TimeSpan.FromSeconds(60));
            return true;
        }

        if (first == Soh && State == YappState.ReceiveHeader)
        {
            if (_incoming.Count < 2 + second) return false;
            var payload = _incoming.GetRange(2, second);
            _incoming.RemoveRange(0, 2 + second);
            AcceptHeader(payload);
            return true;
        }

        if (first == Eot && second == 0x01)
        {
            _incoming.RemoveRange(0, 2);
            Note("ET: end of session");
            CloseFile();
            Send([Ack, At]);
            Finish(true, $"Received {FileName} ({_transferred} bytes)");
            return true;
        }

        return Resync();
    }

    /// <summary>The receiver's data blocks.</summary>
    private bool ParseData(byte first, byte second)
    {
        if (first == Stx)
        {
            int length = second == 0 ? FullBlock : second;
            int extra = UseChecksum ? 1 : 0;

            if (_incoming.Count < 2 + length + extra) return false;

            var data = _incoming.GetRange(2, length);

            if (UseChecksum)
            {
                byte expected = _incoming[2 + length];
                byte sum = 0;
                foreach (byte b in data) sum = unchecked((byte)(sum + b));

                if (sum != expected)
                {
                    _incoming.RemoveRange(0, 2 + length + extra);
                    SendCancel("Checksum error");
                    Finish(false, "Checksum error in a data block");
                    return true;
                }
            }

            _incoming.RemoveRange(0, 2 + length + extra);

            try
            {
                _file!.Write([.. data]);
            }
            catch (Exception ex)
            {
                SendCancel("Write error");
                Finish(false, $"Could not write the file: {ex.Message}");
                return true;
            }

            _transferred += length;
            Arm(TimeSpan.FromSeconds(180));
            Raise();
            return true;
        }

        if (first == Etx && second == 0x01)
        {
            _incoming.RemoveRange(0, 2);
            Note("EF: end of file");

            long received = _transferred;
            CloseFile();

            if (_total > 0 && received != _total)
                Note($"Size mismatch: received {received}, header said {_total}");
            else
                Note($"File received: {FileName} ({received} bytes)");

            Send([Ack, Af]);
            State = YappState.ReceiveHeader;
            Arm(TimeSpan.FromSeconds(60));
            return true;
        }

        return Resync();
    }

    // ------------------------------------------------------------- sender side

    private void SendHeader()
    {
        var payload = new List<byte>();
        payload.AddRange(Encoding.ASCII.GetBytes(SanitiseName(FileName)));
        payload.Add(0x00);
        payload.AddRange(Encoding.ASCII.GetBytes(_total.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        payload.Add(0x00);

        Send([Soh, (byte)payload.Count, .. payload]);
        State = YappState.SendHeader;
        Note($"Header sent: {FileName} {_total} bytes");
        Arm(TimeSpan.FromSeconds(60));
    }

    private void HandleResume(List<byte> payload)
    {
        // R NUL offset NUL [C NUL]
        var fields = payload.ToArray();
        string text = Encoding.ASCII.GetString(fields);
        string[] parts = text.Split('\0');

        long offset = 0;
        if (parts.Length > 1) long.TryParse(parts[1], out offset);
        if (offset < 0 || offset > _total) offset = 0;

        UseChecksum = parts.Length > 2 && parts[2] == "C";
        Note($"RE: resuming at byte {offset}");
        StartBlocks(offset);
    }

    private void StartBlocks(long offset)
    {
        try
        {
            _file!.Seek(offset, SeekOrigin.Begin);
        }
        catch (IOException)
        {
            offset = 0;
            _file!.Seek(0, SeekOrigin.Begin);
        }

        _transferred = offset;
        State = YappState.Sending;
        Raise();
    }

    // ------------------------------------------------------------ receive side

    private void AcceptHeader(List<byte> payload)
    {
        string text = Encoding.ASCII.GetString([.. payload]);
        string[] parts = text.Split('\0');

        string name = SanitiseName(parts.Length > 0 ? parts[0] : "");
        long size = 0;
        if (parts.Length > 1) long.TryParse(parts[1], out size);

        if (name.Length == 0)
        {
            SendNotReady("Invalid filename");
            Finish(false, "The header had no usable filename");
            return;
        }

        _total = size;
        _transferred = 0;

        // The plain name, deliberately not made unique yet: a partial file has
        // to be found under the name the sender used, or a resume never happens.
        string path = Path.Combine(_options.ReceiveDirectory, name);

        // A partial file from an interrupted transfer can be continued, but
        // only if it is genuinely a prefix of what is about to arrive.
        long existing = File.Exists(path) ? new FileInfo(path).Length : 0;

        if (_options.AllowResume && existing > 0 && size > 0 && existing < size)
        {
            _file = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
            _transferred = existing;
            UseChecksum = true;

            var request = new List<byte>();
            request.Add((byte)'R');
            request.Add(0x00);
            request.AddRange(Encoding.ASCII.GetBytes(existing.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            request.Add(0x00);
            request.Add((byte)'C');
            request.Add(0x00);

            Send([Nak, (byte)request.Count, .. request]);
            FileName = Path.GetFileName(path);
            State = YappState.Receiving;
            Note($"Resuming {FileName} at byte {existing}");
            Arm(TimeSpan.FromSeconds(180));
            return;
        }

        // A fresh receive never overwrites: a second file of the same name gets
        // a suffix, so nothing on the sysop's disk disappears.
        path = UniquePath(path);
        _file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        FileName = Path.GetFileName(path);
        UseChecksum = _options.PreferChecksum;
        State = YappState.Receiving;

        if (UseChecksum) Send([Ack, Ack]);
        else Send([Ack, Rf]);

        Note($"Receiving {FileName} ({size} bytes){(UseChecksum ? ", checksums on" : "")}");
        Arm(TimeSpan.FromSeconds(180));
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;

        string directory = Path.GetDirectoryName(path) ?? ".";
        string baseName = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);

        for (int n = 1; ; n++)
        {
            string candidate = Path.Combine(directory, $"{baseName}_{n}{extension}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private static string SanitiseName(string name)
    {
        string bare = name.Replace('\\', '/');
        int slash = bare.LastIndexOf('/');
        if (slash >= 0) bare = bare[(slash + 1)..];

        var sb = new StringBuilder(bare.Length);
        foreach (char c in bare)
            sb.Append(c < 32 || "<>:\"|?*".Contains(c, StringComparison.Ordinal) ? '_' : c);

        return sb.ToString().Trim().Trim('.');
    }

    // ------------------------------------------------------------------ plumbing

    private void Send(params byte[] frame) => _outgoing.Enqueue(frame);

    private void SendCancel(string reason)
    {
        byte[] text = Encoding.ASCII.GetBytes(reason.Length > 200 ? reason[..200] : reason);
        Send([Can, (byte)text.Length, .. text]);
    }

    private void SendNotReady(string reason)
    {
        byte[] text = Encoding.ASCII.GetBytes(reason);
        Send([Nak, (byte)text.Length, .. text]);
    }

    private void Arm(TimeSpan timeout) => _deadline = timeout;

    private bool Resync()
    {
        _incoming.RemoveAt(0);
        return true;
    }

    private void CloseFile()
    {
        _file?.Dispose();
        _file = null;
    }

    private void Finish(bool success, string message)
    {
        CloseFile();
        _message = message;
        State = success ? YappState.Done : YappState.Failed;
        Note(message);
        Raise();
    }

    private void Note(string message) => Log?.Invoke(this, message);

    private void Raise() => Updated?.Invoke(this, EventArgs.Empty);

    private static string Text(List<byte> bytes) => Encoding.ASCII.GetString([.. bytes]);
}
