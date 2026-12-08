using QSPacket.Core.Bbs;

namespace QSPacket.Core.Rms;

/// <summary>
/// Periodically exchanges the mailbox with the Winlink CMS.
/// <para>
/// One session at a time, because the mailbox and the CMS link are shared: a
/// second exchange while the first is offering messages could mark a message
/// sent twice. A failed attempt leaves everything queued and is retried after
/// the same interval; the node itself keeps serving radio clients meanwhile.
/// </para>
/// </summary>
public sealed class CmsRelay : IAsyncDisposable
{
    private readonly CmsOptions _options;
    private readonly BbsStore _store;
    private readonly TimeSpan _interval;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;

    public CmsRelay(
        CmsOptions options, BbsStore store, TimeSpan interval, Action<string>? log = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _log = log;

        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "The poll interval must be positive.");

        _interval = interval;
    }

    public void Start()
    {
        if (_loop is not null) throw new InvalidOperationException("The CMS relay is already running.");

        _loop = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = new CmsClient(_options, _store, _log);
                CmsResult result = await client.ExchangeAsync(cancellationToken)
                    .ConfigureAwait(false);

                if (!result.Success)
                {
                    _log?.Invoke(
                        $"CMS exchange failed: {result.Failure ?? "login rejected"}; mail stays queued.");
                }
                else
                {
                    _log?.Invoke(
                        $"CMS exchange complete: {result.Sent} sent, {result.Received} received.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // A relay is a background convenience; an unexpected failure
                // must be reported and retried, never take the node down.
                _log?.Invoke($"CMS relay error: {ex.Message}; retrying in {_interval.TotalMinutes:0} min.");
            }

            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync().ConfigureAwait(false);

        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        _cts.Dispose();
    }
}
