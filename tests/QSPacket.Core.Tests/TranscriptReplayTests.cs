using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Replays the recorded B2F sessions in <c>Transcripts/</c> against the gateway.
/// <para>
/// Each file is a session as it crossed the wire, with the mailbox it was
/// recorded against in its heading. The test rebuilds that mailbox, feeds the
/// station's writes to <see cref="RmsExchange"/> in order, and requires the
/// gateway to produce exactly the bytes in the file. A change to the SID, the
/// FS answer, the FBB blocks or the end of a session therefore shows up as a
/// diff against a real session rather than as a test that quietly changed too.
/// </para>
/// <para>
/// Adding a recording needs no code: type <c>TEST</c> inside the RMS application
/// (or <c>RMS TEST</c> at the node prompt), and save the transcript it prints as
/// a <c>.txt</c> file here. The <c># mail:</c> lines are what the test puts in
/// the mailbox before replaying, so a transcript taken against a real mailbox
/// replays by listing the mail it offered.
/// </para>
/// </summary>
public sealed class TranscriptReplayTests
{
    /// <summary>Every recorded session, by file name.</summary>
    public static TheoryData<string> Corpus
    {
        get
        {
            var data = new TheoryData<string>();
            string directory = Path.Combine(AppContext.BaseDirectory, "Transcripts");

            if (Directory.Exists(directory))
            {
                foreach (string file in Directory
                             .GetFiles(directory, "*.txt")
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    data.Add(Path.GetFileName(file));
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public async Task A_Recorded_Session_Replays_Byte_For_Byte(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Transcripts", fileName);
        var file = RmsTranscriptFile.Parse(await File.ReadAllTextAsync(path));

        Assert.NotEmpty(file.Transcript.Chunks);

        string directory =
            Path.Combine(Path.GetTempPath(), "qspacket-replay-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            var store = new BbsStore(Path.Combine(directory, "bbs.json"), file.Gateway);
            await store.LoadAsync();

            foreach (var mail in file.Mail) await store.StoreAsync(mail.ToMessage());

            var exchange = new RmsExchange(store, file.Gateway, file.Peer, () => file.Page);
            var gatewayBytes = new List<byte>();

            gatewayBytes.AddRange((await exchange.StartAsync()).Chunks.SelectMany(chunk => chunk));

            foreach (var chunk in file.Transcript.Chunks.Where(chunk => chunk.FromPeer))
            {
                var update = await exchange.ReceiveAsync(chunk.Data);
                gatewayBytes.AddRange(update.Chunks.SelectMany(sent => sent));
            }

            // Compared as bytes: a B2F body is binary, and decoding it as text
            // here would hide the very bytes a replay is meant to pin.
            byte[] expected = [.. file.Transcript.Chunks
                .Where(chunk => !chunk.FromPeer)
                .SelectMany(chunk => chunk.Data)];

            Assert.Equal(expected, gatewayBytes);

            Assert.True(exchange.IsComplete, $"{fileName} left the session open.");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }
}
