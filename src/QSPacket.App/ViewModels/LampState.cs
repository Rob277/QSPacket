namespace QSPacket.App.ViewModels;

/// <summary>
/// What a status lamp means: a thing that is off, a thing that is up, or a
/// thing that was expected and has failed.
/// <para>
/// A boolean cannot tell a choice from a fault. An application the sysop never
/// turned on and a port that was configured and then died are both "not up",
/// but only one of them is news. The state is decided where the model knows the
/// reason, so the view never has to guess.
/// </para>
/// </summary>
public enum LampState
{
    /// <summary>Switched off, or never asked for. Not a fault.</summary>
    Off,

    /// <summary>Running and answering.</summary>
    Up,

    /// <summary>Expected to be up, but it is not: a timeout, a refused start.</summary>
    Fault,
}
