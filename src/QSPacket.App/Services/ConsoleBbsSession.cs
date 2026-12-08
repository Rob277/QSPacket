using QSPacket.Core.Bbs;
using QSPacket.Core.Node;

namespace QSPacket.App.Services;

/// <summary>
/// The mailbox as the sysop's console sees it: the same service a station
/// reaches over RF, driven from the desktop instead of a radio.
/// <para>
/// Nothing here is a second implementation. The console gets the same banner,
/// the same commands and the same composer, so a message written from the
/// desktop and one written on the air are stored by the same code path.
/// </para>
/// </summary>
public sealed class ConsoleBbsSession
{
    private readonly BbsService _bbs;
    private readonly string _call;
    private readonly List<string> _body = [];
    private BbsService.ComposerRequest? _composer;

    public ConsoleBbsSession(BbsService bbs, string call)
    {
        _bbs = bbs ?? throw new ArgumentNullException(nameof(bbs));
        _call = call;
    }

    /// <summary>True while the console is in the mailbox.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>True while a message body is being typed.</summary>
    public bool IsComposing => _composer is not null;

    /// <summary>Enters the mailbox and returns the banner.</summary>
    public IReadOnlyList<string> Enter()
    {
        IsOpen = true;
        _composer = null;
        _body.Clear();
        return _bbs.Enter(User()).ToList();
    }

    /// <summary>
    /// Handles one line typed at the console and returns what the mailbox says
    /// back. While composing, every line is body until a single dot.
    /// </summary>
    public async Task<IReadOnlyList<string>> LineAsync(
        string line,
        CancellationToken cancellationToken = default)
    {
        if (!IsOpen) return [];

        if (_composer is not null)
        {
            if (line.Trim() != ".")
            {
                _body.Add(line);
                return [];
            }

            return await FinishAsync(cancellationToken).ConfigureAwait(false);
        }

        var reply = _bbs.Handle(line, User());
        var lines = new List<string>(reply.Lines);

        if (reply.Leave)
        {
            IsOpen = false;
            return lines;
        }

        if (reply.Compose is not null)
        {
            _composer = reply.Compose;
            _body.Clear();

            lines.Add(reply.Compose.Subject.Length == 0
                ? "Enter a subject line, then the message text."
                : $"Subject: {reply.Compose.Subject}");

            lines.Add("End the message with a single dot on its own line.");
        }

        return lines;
    }

    private async Task<IReadOnlyList<string>> FinishAsync(CancellationToken cancellationToken)
    {
        var composer = _composer!;
        _composer = null;

        // When the send command carried no subject, the first body line is it.
        string subject = composer.Subject;
        string body;

        if (subject.Length == 0 && _body.Count > 0)
        {
            subject = _body[0];
            body = string.Join("\r", _body.Skip(1));
        }
        else
        {
            body = string.Join("\r", _body);
        }

        _body.Clear();

        try
        {
            var (lines, _) = await _bbs
                .CompleteMessageAsync(composer, _call, subject, body, cancellationToken)
                .ConfigureAwait(false);

            return lines;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [$"The message could not be stored: {ex.Message}"];
        }
    }

    private UserSession User() => new()
    {
        Call = _call,
        Port = 0,
        PortId = "console",
        Mode = "BBS",
    };
}
