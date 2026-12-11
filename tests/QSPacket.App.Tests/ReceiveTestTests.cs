using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The wizard's ten-second listen says what it found, in one sentence. The
/// waiting part needs a running node; these hold the words.
/// </summary>
public class ReceiveTestTests
{
    [Fact]
    public void Frames_that_come_in_and_decode_are_good_news()
    {
        Assert.Equal(
            "Good: heard 3 frames on vhf in 10 seconds.",
            SetupWizardViewModel.ReceiveSentence("vhf", 3, 0));
    }

    [Fact]
    public void One_frame_is_singular()
    {
        Assert.Equal(
            "Good: heard 1 frame on vhf in 10 seconds.",
            SetupWizardViewModel.ReceiveSentence("vhf", 1, 0));
    }

    [Fact]
    public void Silence_names_the_three_things_to_check()
    {
        string sentence = SetupWizardViewModel.ReceiveSentence("vhf", 0, 0);

        Assert.Contains("Heard nothing", sentence);
        Assert.Contains("antenna", sentence);
        Assert.Contains("squelch", sentence);
        Assert.Contains("audio level", sentence);
    }

    [Fact]
    public void Frames_that_do_not_decode_point_at_the_audio_and_the_speed()
    {
        string sentence = SetupWizardViewModel.ReceiveSentence("vhf", 4, 2);

        Assert.Contains("4 frame(s)", sentence);
        Assert.Contains("2 did not decode", sentence);
        Assert.Contains("modem speed", sentence);
    }
}
