using QSPacket.Core.Internet;

namespace QSPacket.Core.Services;

/// <summary>
/// Joins the telnet listener to the node's command surface.
/// <para>
/// A console caller is given a synthetic port number rather than sharing a
/// radio port: the node keys state by (port, callsign), and a telnet user who
/// happens to share a callsign with a station on the air must not be mistaken
/// for that station. The numbers start well above any configured port so the
/// two can never meet.
/// </para>
/// </summary>
public sealed class NodeTelnetConsole : ITelnetConsole
{
    /// <summary>First synthetic port. Real ports are numbered from 1.</summary>
    public const int FirstConsolePort = 10_000;

    private readonly NodeCommandServer _server;
    private int _nextPort = FirstConsolePort;

    public NodeTelnetConsole(NodeCommandServer server)
    {
        _server = server ?? throw new ArgumentNullException(nameof(server));
    }

    /// <summary>How many console stations are attached right now.</summary>
    public int LiveStations { get; private set; }

    public ITelnetStation Attach(string callsign, Action<string> send)
    {
        int port = Interlocked.Increment(ref _nextPort);

        _server.AttachTextStation(port, callsign, send);
        LiveStations++;

        return new Station(this, _server, callsign, port);
    }

    private void Detached(Station station)
    {
        _server.DetachTextStation(station.PortNum, station.Callsign);
        LiveStations--;
    }

    /// <summary>One console caller. Detaching twice is harmless.</summary>
    private sealed class Station : ITelnetStation
    {
        private readonly NodeTelnetConsole _owner;
        private readonly NodeCommandServer _server;
        private bool _detached;

        public Station(NodeTelnetConsole owner, NodeCommandServer server, string callsign, int portNum)
        {
            _owner = owner;
            _server = server;
            Callsign = callsign;
            PortNum = portNum;
        }

        public string Callsign { get; }

        public int PortNum { get; }

        public void Receive(string line) => _server.ReceiveText(PortNum, Callsign, line);

        public void Detach()
        {
            if (_detached) return;
            _detached = true;
            _owner.Detached(this);
        }
    }
}
