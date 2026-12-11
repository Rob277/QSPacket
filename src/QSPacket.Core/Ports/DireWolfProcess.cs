using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using QSPacket.Core.Config;

namespace QSPacket.Core.Ports;

/// <summary>
/// A KISS TCP transport that launches and manages a Dire Wolf subprocess.
/// <para>
/// This wraps the KISS TCP protocol used by Dire Wolf, QtSoundModem, and other
/// soundcard modems. The subprocess is started on <c>OpenAsync</c> and killed
/// on <c>DisposeAsync</c>. The KISS TCP connection is to <c>127.0.0.1:8001</c>
/// by default (Dire Wolf's default KISS port).
/// </para>
/// <para>
/// The Dire Wolf binary must be installed separately or bundled with the
/// application. Its path is configured via <see cref="QspacketConfig.DireWolfPath"/>.
/// </para>
/// </summary>
public sealed class DireWolfProcess : IPortTransport
{
    private readonly string _binaryPath;
    private readonly string _configFile;
    private readonly int _kissPort;
    private readonly ModemParameters _params;
    private Process? _process;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private CancellationTokenSource? _cts;
    private bool _disposed;

    /// <summary>The KISS port Dire Wolf listens on. Defaults to 8001.</summary>
    public const int DefaultKissPort = 8001;

    /// <summary>
    /// Dire Wolf's own reading of the received audio, from its line
    /// <c>audio level = 12 [....] ||||____</c>. It is relative and not
    /// calibrated, so the card shows the number and says where it came from.
    /// </summary>
    private int _audioLevel = -1;

    /// <summary>The last audio level Dire Wolf reported, or null until it says.</summary>
    public int? AudioLevel => Volatile.Read(ref _audioLevel) is var value and >= 0 ? value : null;

    private static readonly Regex AudioLevelPattern =
        new(@"audio level\s*=\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The level in one line of Dire Wolf output, or null when it is not that line.</summary>
    public static int? ParseAudioLevel(string? line)
    {
        if (string.IsNullOrEmpty(line)) return null;

        var match = AudioLevelPattern.Match(line);

        return match.Success && int.TryParse(match.Groups[1].Value, out int level) ? level : null;
    }

    /// <summary>Marks the start of the settings QSPacket owns and rewrites.</summary>
    public const string ManagedBlockStart =
        "# ---- QSPacket managed settings (rewritten on start; put your own edits outside this block) ----";

    /// <summary>Marks the end of the settings QSPacket owns.</summary>
    public const string ManagedBlockEnd =
        "# ---- end QSPacket managed settings ----";

    /// <summary>
    /// Directives QSPacket writes and therefore owns. Everything else in a
    /// sysop's file is left exactly as they wrote it.
    /// </summary>
    private static readonly HashSet<string> ManagedDirectives = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADEVICE", "CHANNEL", "MODEM", "MYCALL", "KISSPORT", "PTT", "FX25TX", "IL2PTX",
    };

    /// <summary>
    /// Generates the managed block of Dire Wolf configuration for one port.
    /// <para>
    /// The block is delimited so <see cref="MergeConfig"/> can replace exactly
    /// those lines on the next start and leave a sysop's hand edits — extra
    /// channels, DWAIT and other tuning, comments — untouched.
    /// </para>
    /// </summary>
    public static string GenerateConfig(
        string audioDevice, int modemSpeed, int kissPort,
        string pttMethod = "", int pttGpioPin = 0, string pttPort = "", int fx25Tx = 0,
        int il2pTx = 0)
    {
        // 300 baud is the HF packet modem: narrow mark/space tones and the long
        // bit-recovery settings Dire Wolf documents for HF. The bare `MODEM 300`
        // would use VHF tones and demodulate an HF signal badly.
        string modem = modemSpeed switch
        {
            9600 => "9600",
            300 => "300 1600:1800 7@30 /4 D",
            _ => "1200",
        };

        // Dire Wolf's serial PTT form is `PTT device RTS`, not `PTT RTS device`.
        // A serial PTT with no device named cannot work, and writing the line
        // anyway would stop Dire Wolf starting, so it is left out.
        string upperPtt = pttMethod.Trim().ToUpperInvariant();
        string pttLine = upperPtt switch
        {
            "CM108" => "PTT CM108\n",
            "GPIO" => $"PTT GPIO {pttGpioPin}\n",
            "RTS" or "DTR" when pttPort.Trim().Length > 0 =>
                $"PTT {pttPort.Trim()} {upperPtt}\n",
            _ => "",
        };

        // An empty ADEVICE is a syntax error; 0.0.0.0 means the system default.
        string device = audioDevice.Trim().Length > 0 ? audioDevice.Trim() : "0.0.0.0";

        var sb = new System.Text.StringBuilder();
        sb.Append(ManagedBlockStart).Append('\n');
        sb.Append("# Audio device, modem, KISS port, PTT, FX.25 and IL2P for this QSPacket port.\n");
        sb.Append($"ADEVICE {device}\n");
        sb.Append("CHANNEL 0\n");
        sb.Append($"MODEM {modem}\n");
        sb.Append("MYCALL NOCALL\n");
        sb.Append($"KISSPORT {kissPort}\n");
        sb.Append(pttLine);

        // 0 is Dire Wolf's default, so it is left out rather than written.
        // IL2P goes after FX.25 because Dire Wolf sends IL2P in preference when
        // both are set, and the file then reads in the order they take effect.
        if (fx25Tx > 0)
            sb.Append($"FX25TX {fx25Tx}\n");

        // 1 is the recommended FEC; 2 selects the weaker, older one.
        if (il2pTx > 0)
            sb.Append(il2pTx == 2 ? "IL2PTX 0\n" : "IL2PTX 1\n");

        sb.Append(ManagedBlockEnd).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Merges freshly generated managed settings into an existing configuration
    /// file without destroying what the sysop put there.
    /// <para>
    /// Everything outside the managed block is kept verbatim: comments, extra
    /// channels, DWAIT and any other tuning. A file written by an older build
    /// has no markers, so the directives QSPacket owns are dropped from it and
    /// the new block is appended — that is the one-time migration, and the
    /// sysop's other lines survive it.
    /// </para>
    /// <para>
    /// Line endings follow the existing file, so a Windows-created config stays
    /// Windows-formatted.
    /// </para>
    /// </summary>
    public static string MergeConfig(string existing, string managedText)
    {
        string managed = managedText.Replace("\r\n", "\n").TrimEnd('\n');

        if (string.IsNullOrWhiteSpace(existing))
            return managed + "\n";

        string newline = existing.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();

        int start = lines.FindIndex(line => line.Trim() == ManagedBlockStart);
        if (start >= 0)
        {
            int end = lines.FindIndex(start + 1, line => line.Trim() == ManagedBlockEnd);

            var merged = new List<string>(lines.Count + 4);
            merged.AddRange(lines.Take(start));
            merged.AddRange(managed.Split('\n'));

            if (end >= 0)
            {
                merged.AddRange(lines.Skip(end + 1));
            }
            else
            {
                // The sysop (or an interrupted write) removed the end marker.
                // Drop the old block's own directives and keep everything else,
                // rather than discarding the rest of the file with it.
                var tail = new List<string>();
                var seenTail = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in lines.Skip(start + 1))
                {
                    if (TryGetManagedDirective(line, out string name) && seenTail.Add(name))
                        continue;
                    tail.Add(line);
                }

                if (tail.Count > 0 && tail[0].Trim().Length > 0) merged.Add(string.Empty);
                merged.AddRange(tail);
            }

            TrimTrailingBlankLines(merged);
            return string.Join(newline, merged) + newline;
        }

        // Legacy file, written before the block existed: drop the first
        // occurrence of each directive we wrote, keep every other line in place,
        // then add the block. Only the first occurrence: a second CHANNEL, MODEM
        // or PTT belongs to a channel the sysop added, and must survive.
        var kept = new List<string>(lines.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (TryGetManagedDirective(line, out string name) && seen.Add(name))
                continue;
            kept.Add(line);
        }

        TrimTrailingBlankLines(kept);
        if (kept.Count > 0) kept.Add(string.Empty);
        kept.AddRange(managed.Split('\n'));

        return string.Join(newline, kept) + newline;
    }

    /// <summary>
    /// Recognises a line that sets a directive QSPacket owns, returning the
    /// directive name so callers can count occurrences per directive.
    /// </summary>
    private static bool TryGetManagedDirective(string line, out string name)
    {
        name = "";
        string trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] == '#') return false;

        int end = 0;
        while (end < trimmed.Length && !char.IsWhiteSpace(trimmed[end]) && trimmed[end] != '=')
            end++;

        string candidate = trimmed[..end];
        if (!ManagedDirectives.Contains(candidate)) return false;

        name = candidate;
        return true;
    }

    private static void TrimTrailingBlankLines(List<string> lines)
    {
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            lines.RemoveAt(lines.Count - 1);
    }

    /// <param name="binaryPath">Path to the Dire Wolf executable.</param>
    /// <param name="configFile">Path to the Dire Wolf configuration file.</param>
    /// <param name="kissPort">KISS TCP port (must match KISSPORT in config).</param>
    /// <param name="parameters">Modem timing parameters.</param>
    /// <param name="audioDevice">Audio device name for ADEVICE.</param>
    /// <param name="modemSpeed">Modem baud rate (1200 or 9600).</param>
    public DireWolfProcess(
        string binaryPath,
        string configFile,
        int kissPort = DefaultKissPort,
        ModemParameters? parameters = null,
        string audioDevice = "0.0.0.0",
        int modemSpeed = 1200,
        string pttMethod = "",
        int pttGpioPin = 0,
        string pttPort = "",
        int fx25Tx = 0,
        int il2pTx = 0)
    {
        _binaryPath = binaryPath ?? throw new ArgumentNullException(nameof(binaryPath));
        _configFile = configFile ?? throw new ArgumentNullException(nameof(configFile));
        _kissPort = kissPort > 0 ? kissPort : DefaultKissPort;
        _params = parameters ?? new ModemParameters();
        _configText = GenerateConfig(
            audioDevice, modemSpeed, _kissPort, pttMethod, pttGpioPin, pttPort, fx25Tx, il2pTx);
    }

    public string Description => $"Dire Wolf (KISS TCP :{_kissPort})";
    public bool IsOpen => _process is { HasExited: false } && _client?.Connected == true;
    public bool ModemStripsFcs => false;

    private readonly string _configText;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(DireWolfProcess));

        // Merge the managed settings into whatever is already there: the sysop's
        // audio device, modem speed, PTT method and FX.25 choice come from
        // QSPacket, while anything they added by hand outside the managed block
        // survives every start. The file is written only when the merge changes
        // it.
        var configDir = Path.GetDirectoryName(_configFile);
        if (!string.IsNullOrEmpty(configDir)) Directory.CreateDirectory(configDir);

        string existing = File.Exists(_configFile)
            ? await File.ReadAllTextAsync(_configFile, cancellationToken)
            : "";

        string merged = MergeConfig(existing, _configText);
        if (merged != existing)
            await File.WriteAllTextAsync(_configFile, merged, cancellationToken);

        // Start Dire Wolf.
        var psi = new ProcessStartInfo
        {
            FileName = _binaryPath,
            Arguments = $"-c \"{_configFile}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        _process = new Process { StartInfo = psi };
        _process.Start();

        // Capture stdout/stderr so the process does not hang when its buffers
        // fill (no async reader = deadlock once the pipe buffer is full).
        _ = Task.Run(() =>
        {
            try { _process!.StandardOutput.ReadToEnd(); } catch { }
        });
        // The error stream is read line by line because Dire Wolf reports the
        // received audio level there. Reading it to the end would keep the
        // number hidden behind a pipe that is never drained.
        _ = Task.Run(() =>
        {
            try
            {
                while (_process!.StandardError.ReadLine() is { } line)
                {
                    if (ParseAudioLevel(line) is { } level) Volatile.Write(ref _audioLevel, level);
                }
            }
            catch { }
        });

        // Allow time for it to open its KISS port, then connect.
        // A faster approach would be to parse the output for "Ready", but
        // a fixed delay is simpler and reliable enough for the launch path.
        await Task.Delay(2000, cancellationToken);

        _client = new TcpClient();
        await _client.ConnectAsync("127.0.0.1", _kissPort, cancellationToken);
        _stream = _client.GetStream();
        _cts = new CancellationTokenSource();

        // Send KISS parameters (TXDELAY, PERSIST, SLOTTIME, TXTAIL).
        await SendKissCommandAsync(KissCommand.TxDelay, _params.TxDelayMs / 10, cancellationToken);
        await SendKissCommandAsync(KissCommand.Persistence, _params.Persist, cancellationToken);
        await SendKissCommandAsync(KissCommand.SlotTime, _params.SlotTimeMs / 10, cancellationToken);
        await SendKissCommandAsync(KissCommand.TxTail, _params.TxTailMs / 10, cancellationToken);
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_stream is null) yield break;

        var buffer = new byte[4096];

        while (!cancellationToken.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await _stream.ReadAsync(buffer, cancellationToken);
            }
            catch (OperationCanceledException) { yield break; }
            catch (IOException) { yield break; }
            catch (ObjectDisposedException) { yield break; }

            if (read <= 0) yield break;

            // Each read may contain one or more complete KISS frames.
            int offset = 0;
            while (offset < read)
            {
                // Find FEND (0xC0): end of one frame, start of next.
                int end = Array.IndexOf(buffer, (byte)0xC0, offset);
                if (end < 0) break; // incomplete frame, wait for more data

                int frameLen = end - offset + 1;
                if (frameLen >= 2)
                {
                    var frame = new byte[frameLen];
                    Array.Copy(buffer, offset, frame, 0, frameLen);
                    // Strip KISS framing (FEND + command byte) to get the AX.25 frame.
                    var ax25Frame = UnwrapKiss(frame);
                    if (ax25Frame is not null)
                        yield return ax25Frame;
                }

                offset = end + 1;
            }
        }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        if (_stream is null) throw new InvalidOperationException("The transport is not open.");
        var kiss = WrapKiss(frame);
        await _stream.WriteAsync(kiss, cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// Sends a KISS command byte to the modem.
    /// </summary>
    private async Task SendKissCommandAsync(byte command, int value, CancellationToken cancellationToken)
    {
        if (_stream is null) return;
        // KISS command format: FEND Cmd Value FEND
        var bytes = new byte[4];
        bytes[0] = 0xC0; // FEND
        bytes[1] = command;
        bytes[2] = (byte)Math.Clamp(value, 0, 255);
        bytes[3] = 0xC0; // FEND
        await _stream.WriteAsync(bytes, cancellationToken);
        await _stream.FlushAsync(cancellationToken);
    }

    /// <summary>Wraps an AX.25 frame in KISS framing for sending.</summary>
    private static byte[] WrapKiss(ReadOnlyMemory<byte> ax25)
    {
        // KISS: FEND + command(0x00 = data) + escaped payload + FEND
        var result = new List<byte>(ax25.Length + 6) { 0xC0, 0x00 };
        foreach (var b in ax25.Span)
        {
            if (b == 0xC0) { result.Add(0xDB); result.Add(0xDC); }      // FEND escape
            else if (b == 0xDB) { result.Add(0xDB); result.Add(0xDD); } // FESC escape
            else result.Add(b);
        }
        result.Add(0xC0);
        return result.ToArray();
    }

    /// <summary>Unwraps a KISS frame to get the raw AX.25 frame.</summary>
    private static byte[]? UnwrapKiss(byte[] kissFrame)
    {
        if (kissFrame.Length < 3 || kissFrame[0] != 0xC0 || kissFrame[^1] != 0xC0)
            return null;

        int start = 1; // skip FEND
        byte command = kissFrame[start];
        start++; // skip command byte

        // Only data frames (command 0x00) are useful at this level.
        if (command != 0x00) return null;

        // Unescape.
        var result = new List<byte>(kissFrame.Length);
        for (int i = start; i < kissFrame.Length - 1; i++) // skip trailing FEND
        {
            if (kissFrame[i] == 0xDB && i + 1 < kissFrame.Length - 1)
            {
                if (kissFrame[i + 1] == 0xDC) { result.Add(0xC0); i++; }
                else if (kissFrame[i + 1] == 0xDD) { result.Add(0xDB); i++; }
                else result.Add(kissFrame[i]);
            }
            else result.Add(kissFrame[i]);
        }

        return result.Count > 0 ? result.ToArray() : null;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;

        _cts?.Cancel();
        _stream?.Close();
        _client?.Close();

        if (_process is { HasExited: false })
        {
            try
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
            catch { }
        }

        _process?.Dispose();
        _cts?.Dispose();
        _stream?.Dispose();
        _client?.Dispose();

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// KISS command port numbers, as defined by the KISS protocol.
    /// </summary>
    private static class KissCommand
    {
        public const byte Data = 0x00;
        public const byte TxDelay = 0x01;
        public const byte Persistence = 0x02;
        public const byte SlotTime = 0x03;
        public const byte TxTail = 0x04;
        public const byte FullDuplex = 0x05;
        public const byte SetHardware = 0x06;
    }

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    public async Task CloseAsync()
    {
        await DisposeAsync().AsTask();
    }

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);
}