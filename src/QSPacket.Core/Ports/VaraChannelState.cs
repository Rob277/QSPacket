namespace QSPacket.Core.Ports;

/// <summary>
/// What a VARA HF channel is doing, as the setup window and the health feed
/// report it.
/// </summary>
public enum VaraChannelStatus
{
    /// <summary>No control connection to the modem: nothing can be sent or heard.</summary>
    Down,

    /// <summary>
    /// Connected to the modem and ready: an inbound call will be answered, and
    /// an outbound frame will dial.
    /// </summary>
    Listening,

    /// <summary>A VARA session is up, one station to one station.</summary>
    Busy,

    /// <summary>
    /// The modem connection failed or ended with a reason. The reason is kept
    /// until the channel is opened again.
    /// </summary>
    Faulted,
}
