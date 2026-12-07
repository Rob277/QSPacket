using QSPacket.Core.Licensing;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Display formatting for licence data. The casing rules matter because the FCC
/// data is genuinely inconsistent: roughly half the cities are upper case and
/// half are not, and some are deliberately mixed.
/// </summary>
public class LicenseDisplayTests
{
    // ---------------------------------------------------------------- location

    [Fact]
    public void FormatLocation_JoinsCityAndState()
    {
        Assert.Equal("Newington, CT", LicenseDisplay.FormatLocation("NEWINGTON", "CT"));
    }

    [Fact]
    public void FormatLocation_HandlesAMissingCity()
    {
        Assert.Equal("CT", LicenseDisplay.FormatLocation(null, "CT"));
        Assert.Equal("CT", LicenseDisplay.FormatLocation("", "CT"));
    }

    [Fact]
    public void FormatLocation_HandlesAMissingState()
    {
        Assert.Equal("Newington", LicenseDisplay.FormatLocation("NEWINGTON", null));
        Assert.Equal("Newington", LicenseDisplay.FormatLocation("NEWINGTON", ""));
    }

    [Fact]
    public void FormatLocation_IsEmptyWhenBothAreMissing()
    {
        Assert.Equal("", LicenseDisplay.FormatLocation(null, null));
        Assert.Equal("", LicenseDisplay.FormatLocation("  ", "  "));
    }

    // ------------------------------------------------------------ city casing

    /// <summary>
    /// An all-upper city is almost certainly just shouting, so it is title-cased.
    /// </summary>
    [Theory]
    [InlineData("BEACON", "Beacon")]
    [InlineData("SAINT LOUIS", "Saint Louis")]
    [InlineData("NORTH LIBERTY", "North Liberty")]
    [InlineData("GRAND RAPIDS", "Grand Rapids")]
    public void AllUpperCaseCity_IsTitleCased(string input, string expected)
    {
        Assert.Equal(expected, LicenseDisplay.NormaliseCity(input));
    }

    /// <summary>
    /// A city that is already mixed case is the licensee's own spelling and is
    /// left exactly as entered. Blanket title-casing would damage values like
    /// "COEUR d'ALENE", which really occur in the data.
    /// </summary>
    [Theory]
    [InlineData("Oswego")]
    [InlineData("Allentown")]
    [InlineData("Coeur d'Alene")]
    [InlineData("Sault Ste Marie")]
    [InlineData("Bo. Breñas,Vega Alta")]
    public void MixedCaseCity_IsLeftAlone(string input)
    {
        Assert.Equal(input, LicenseDisplay.NormaliseCity(input));
    }

    [Theory]
    [InlineData("BATESBURG-LEESVILLE", "Batesburg-Leesville")]
    [InlineData("BROOKINGS-HARBOR", "Brookings-Harbor")]
    [InlineData("COX'S CREEK", "Cox'S Creek")]
    public void HyphensAndApostrophes_StartANewWord(string input, string expected)
    {
        Assert.Equal(expected, LicenseDisplay.NormaliseCity(input));
    }

    [Fact]
    public void City_IsTrimmed()
    {
        Assert.Equal("Beacon", LicenseDisplay.NormaliseCity("  BEACON  "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyCity_BecomesNull(string? input)
    {
        Assert.Null(LicenseDisplay.NormaliseCity(input));
    }

    // ----------------------------------------------------------- state casing

    /// <summary>
    /// Both "NY" and "Ny" appear in the live data, across 135 distinct raw
    /// spellings of about 59 real values. Normalising to upper case makes them
    /// comparable.
    /// </summary>
    [Theory]
    [InlineData("ny", "NY")]
    [InlineData("Ny", "NY")]
    [InlineData("NY", "NY")]
    [InlineData(" ca ", "CA")]
    public void State_IsNormalisedToUpperCase(string input, string expected)
    {
        Assert.Equal(expected, LicenseDisplay.NormaliseState(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void EmptyState_BecomesNull(string? input)
    {
        Assert.Null(LicenseDisplay.NormaliseState(input));
    }

    // ---------------------------------------------------------------- summary

    [Fact]
    public void Summary_NamesTheClassAndLocation()
    {
        var record = new LicenseRecord
        {
            Callsign = "K1ZZ",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            City = "COVENTRY",
            State = "ct",
        };

        Assert.Equal("K1ZZ — Amateur Extra, Coventry, CT", LicenseDisplay.FormatSummary(record));
    }

    [Fact]
    public void Summary_MarksAClubStation()
    {
        var record = new LicenseRecord
        {
            Callsign = "W1AW",
            Class = LicenseClass.Unknown,
            Status = LicenseStatus.Active,
            City = "NEWINGTON",
            State = "CT",
            IsClub = true,
        };

        Assert.Contains("club station", LicenseDisplay.FormatSummary(record));
    }

    [Fact]
    public void Summary_OmitsLocationWhenUnknown()
    {
        var record = new LicenseRecord
        {
            Callsign = "W1ABC",
            Class = LicenseClass.General,
            Status = LicenseStatus.Active,
        };

        Assert.Equal("W1ABC — General", LicenseDisplay.FormatSummary(record));
    }

    // ----------------------------------------------------------- lookup reply

    [Fact]
    public void LookupReply_IncludesTheClassStatusAndLocation()
    {
        var record = new LicenseRecord
        {
            Callsign = "K1ZZ",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            City = "COVENTRY",
            State = "CT",
            FirstName = "David",
            ExpiryDate = new DateOnly(2031, 2, 26),
        };

        string reply = LicenseDisplay.FormatLookupReply(record);

        Assert.Contains("K1ZZ: Amateur Extra (Active)", reply);
        Assert.Contains("Licence address: Coventry, CT", reply);
        Assert.Contains("Licensee: David", reply);
        Assert.Contains("26 February 2031", reply);
    }

    /// <summary>
    /// A licence address is not the operator's current position, and the reply
    /// must say so. Presenting one as the other would be a lie the node has no
    /// business telling.
    /// </summary>
    [Fact]
    public void LookupReply_StatesThatTheAddressIsFromTheLicence()
    {
        var record = new LicenseRecord
        {
            Callsign = "K1ZZ",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            City = "COVENTRY",
            State = "CT",
        };

        string reply = LicenseDisplay.FormatLookupReply(record);

        Assert.Contains("not the operator's current location", reply);
    }

    [Fact]
    public void LookupReply_OmitsTheCaveatWhenNoLocationIsKnown()
    {
        var record = new LicenseRecord
        {
            Callsign = "W1ABC",
            Class = LicenseClass.General,
            Status = LicenseStatus.Active,
        };

        string reply = LicenseDisplay.FormatLookupReply(record);

        Assert.DoesNotContain("Licence address", reply);
        Assert.DoesNotContain("current location", reply);
    }

    [Fact]
    public void LookupReply_NamesTheTrusteeOfAClubStation()
    {
        var record = new LicenseRecord
        {
            Callsign = "W1AW",
            Class = LicenseClass.Unknown,
            Status = LicenseStatus.Active,
            City = "NEWINGTON",
            State = "CT",
            IsClub = true,
            TrusteeCallsign = "AF5ID",
        };

        string reply = LicenseDisplay.FormatLookupReply(record);

        Assert.Contains("trustee AF5ID", reply);
    }

    /// <summary>
    /// The reply must never contain a street address, because the record never
    /// holds one. This is a structural guarantee, not a formatting one.
    /// </summary>
    [Fact]
    public void LookupReply_ContainsNoStreetAddress()
    {
        var record = new LicenseRecord
        {
            Callsign = "K1ZZ",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            City = "COVENTRY",
            State = "CT",
            FirstName = "David",
        };

        string reply = LicenseDisplay.FormatLookupReply(record);

        Assert.DoesNotContain("CEDAR SWAMP", reply);
        Assert.DoesNotContain(" ST ", reply);
        Assert.DoesNotContain(" RD ", reply);
    }

    /// <summary>
    /// A record has no property that could carry a street address. If someone
    /// adds one, this test fails and they have to justify it.
    /// </summary>
    [Fact]
    public void LicenseRecord_HasNoStreetAddressProperty()
    {
        var properties = typeof(LicenseRecord).GetProperties().Select(p => p.Name).ToList();

        Assert.DoesNotContain("Street", properties);
        Assert.DoesNotContain("Address", properties);
        Assert.DoesNotContain("StreetAddress", properties);
        Assert.DoesNotContain("Zip", properties);
        Assert.DoesNotContain("PostalCode", properties);

        // What it does hold: a coarse location, and nothing finer.
        Assert.Contains("City", properties);
        Assert.Contains("State", properties);
    }
}
