using System.Net;
using System.Text;

namespace QSPacket.Core.Tests;

/// <summary>
/// Answers HTTP requests from a function, so a service can be tested against
/// the exact JSON its upstream sends without a network or a key.
/// </summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, string> route) : HttpMessageHandler
{
    private int _calls;

    /// <summary>How many requests have been made, for the caching tests.</summary>
    public int Calls => Volatile.Read(ref _calls);

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(route(request), Encoding.UTF8, "application/json"),
        });
    }
}
