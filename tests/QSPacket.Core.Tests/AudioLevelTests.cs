using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Dire Wolf reports the received audio level on its error stream. The node
/// reads that line rather than opening the device a second time.
/// </summary>
public class AudioLevelTests
{
    [Fact]
    public void The_level_is_read_from_the_line_Dire_Wolf_prints()
    {
        Assert.Equal(12, DireWolfProcess.ParseAudioLevel("audio level = 12   [NONE]   |||______"));
    }

    [Fact]
    public void The_line_is_found_whatever_its_case_or_spacing()
    {
        Assert.Equal(3, DireWolfProcess.ParseAudioLevel("Dire Wolf: Audio Level =  3"));
    }

    [Fact]
    public void Other_lines_give_no_level()
    {
        Assert.Null(DireWolfProcess.ParseAudioLevel("Ready to accept KISS TCP connections"));
        Assert.Null(DireWolfProcess.ParseAudioLevel(""));
        Assert.Null(DireWolfProcess.ParseAudioLevel(null));
    }

    [Fact]
    public void A_level_that_was_never_reported_is_unknown()
    {
        var wolf = new DireWolfProcess("direwolf", "unused.conf");

        Assert.Null(wolf.AudioLevel);
    }
}
