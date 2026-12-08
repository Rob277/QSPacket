using QSPacket.Core.Chat;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class ChatServiceTests
{
    private static ChatService Room() => new("GB7TST-4", "CHAT", () => new DateTimeOffset(2026, 12, 7, 20, 15, 0, TimeSpan.Zero));

    [Fact]
    public void Joining_NamesTheRoomAndSaysWhoIsThere()
    {
        var chat = Room();

        var join = chat.Join("M0ABC", 1, "2m", isSysop: false);

        Assert.True(join.Entered);
        Assert.Contains(join.Lines, line => line.Contains("GB7TST-4 chat room"));
        Assert.Contains(join.Lines, line => line.Contains("only station"));
        Assert.True(chat.IsPresent("m0abc"));
    }

    [Fact]
    public void AStationRoutedInFromAnotherPort_SharesTheSameRoom()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);

        // Same callsign space regardless of how the station arrived: HF, a
        // NET/ROM circuit or a 9600 backbone all land in one conversation.
        var join = chat.Join("G4XYZ", 3, "9600 backbone", isSysop: false);

        Assert.True(join.Entered);
        Assert.Contains(join.Lines, line => line.Contains("2 stations here"));
        Assert.Contains(join.Others, member => member.Callsign == "M0ABC");
        Assert.Equal(2, chat.Members.Count);
    }

    [Fact]
    public void ALineReachesEveryStationInTheRoom_IncludingTheSpeaker()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);
        chat.Join("G4XYZ", 3, "9600", isSysop: false);

        var said = chat.Say("M0ABC", "morning all");

        Assert.True(said.Said);
        Assert.Equal(2, said.Recipients.Count);
        Assert.Contains(said.Recipients, member => member.Callsign == "G4XYZ");
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 20, 15, 0, TimeSpan.Zero), said.Line!.At);
        Assert.EndsWith(" M0ABC: morning all", said.Line.Format());
    }

    [Fact]
    public void AReconnectOnAnotherPort_KeepsTheStationInTheRoom()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);

        var again = chat.Join("M0ABC", 4, "9600", isSysop: false);

        Assert.True(again.Entered);
        Assert.Empty(again.Others);
        Assert.Single(chat.Members);
        Assert.Equal("9600", chat.Members[0].PortId);
    }

    [Fact]
    public void APrivateLineGoesOnlyToTheSenderAndTheStationNamed()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);
        chat.Join("G4XYZ", 3, "9600", isSysop: false);
        chat.Join("2E0ZZZ", 1, "2m", isSysop: false);

        var said = chat.Private("M0ABC", "G4XYZ", "meet you on 40m");

        Assert.True(said.Said);
        Assert.Equal(2, said.Recipients.Count);
        Assert.DoesNotContain(said.Recipients, member => member.Callsign == "2E0ZZZ");
        Assert.Contains("(to G4XYZ)", said.Line!.Text);
    }

    [Fact]
    public void APrivateLineToSomebodyNotHere_IsRefused()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);

        var said = chat.Private("M0ABC", "G4XYZ", "hello");

        Assert.False(said.Said);
        Assert.Contains("not in the room", said.Refusal);
    }

    [Fact]
    public void LeavingTellsTheOthers()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);
        chat.Join("G4XYZ", 3, "9600", isSysop: false);

        var left = chat.Leave("M0ABC");

        Assert.NotNull(left);
        Assert.Single(left!.Others);
        Assert.Equal("G4XYZ", left.Others[0].Callsign);
        Assert.False(chat.IsPresent("M0ABC"));
        Assert.Equal("*** M0ABC left", left.Notice!.Format());
    }

    [Fact]
    public void TheTopicIsKeptAndShownToWhoeverJoinsLater()
    {
        var chat = Room();
        chat.SetTopic("night net at 20:00");

        var join = chat.Join("M0ABC", 1, "2m", isSysop: false);

        Assert.Contains(join.Lines, line => line == "Topic: night net at 20:00");
    }

    [Fact]
    public void AnOverlongLineIsRefusedRatherThanCut()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);

        var said = chat.Say("M0ABC", new string('x', ChatService.MaxMessageLength + 1));

        Assert.False(said.Said);
        Assert.Contains("too long", said.Refusal);
    }

    [Fact]
    public void TheRoomRefusesMoreStationsThanItCanCarry()
    {
        var chat = Room();

        for (int i = 0; i <= ChatService.MaxMembers; i++)
            chat.Join($"M0{i:000}", 1, "2m", isSysop: false);

        Assert.Equal(ChatService.MaxMembers, chat.Members.Count);
        Assert.False(chat.Join("M0999", 1, "2m", isSysop: false).Entered);
    }

    [Fact]
    public void TheHistoryKeepsOnlyTheNewestLines()
    {
        var chat = Room();
        chat.Join("M0ABC", 1, "2m", isSysop: false);

        for (int i = 0; i < ChatService.MaxLines + 30; i++) chat.Say("M0ABC", $"line {i}");

        var recent = chat.Recent(ChatService.MaxLines + 30);
        Assert.Equal(ChatService.MaxLines, recent.Count);
        Assert.Contains($"line {ChatService.MaxLines + 29}", recent[^1].Text);
    }
}
