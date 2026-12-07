using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The access policy is the enforcement point for HF privilege gating. These
/// tests hold the two rules that matter: absence of data is never permission,
/// and the sysop's explicit choice wins.
/// </summary>
public class AccessPolicyTests
{
    private static PortConfig HfPort(string id = "HF 40m") =>
        new() { PortNum = 1, Id = id, Band = PortBand.Hf };

    private static PortConfig VhfPort() =>
        new() { PortNum = 2, Id = "2m", Band = PortBand.VhfUhf };

    private static PortConfig InternalPort() =>
        new() { PortNum = 3, Id = "Internal", Band = PortBand.NonRadio };

    private static PortConfig UnknownBandPort() =>
        new() { PortNum = 4, Id = "Unstated" };

    private static AccessPolicy PolicyWith(params LicenseRecord[] records)
    {
        var db = new LicenseDatabase();
        db.Load(records);
        return new AccessPolicy(db);
    }

    private static LicenseRecord Licensed(
        string call, LicenseClass licenseClass, LicenseStatus status = LicenseStatus.Active,
        bool isClub = false, string? trustee = null) => new()
        {
            Callsign = call,
            Class = licenseClass,
            Status = status,
            IsClub = isClub,
            TrusteeCallsign = trustee,
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
        };

    // ------------------------------------------------------------- HF gating

    [Theory]
    [InlineData(LicenseClass.Novice)]
    [InlineData(LicenseClass.Technician)]
    [InlineData(LicenseClass.TechnicianPlus)]
    public async Task ClassesBelowGeneral_AreRefusedOnHf(LicenseClass licenseClass)
    {
        var policy = PolicyWith(Licensed("W1ABC", licenseClass));

        var decision = await policy.CheckAsync("W1ABC", HfPort());

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.InsufficientClass, decision.DenialReason);
    }

    [Theory]
    [InlineData(LicenseClass.General)]
    [InlineData(LicenseClass.Advanced)]
    [InlineData(LicenseClass.Extra)]
    public async Task ClassesAtOrAboveGeneral_AreAllowedOnHf(LicenseClass licenseClass)
    {
        var policy = PolicyWith(Licensed("W1ABC", licenseClass));

        var decision = await policy.CheckAsync("W1ABC", HfPort());

        Assert.True(decision.IsAllowed);
        Assert.Equal(licenseClass, decision.LicenseClass);
    }

    // ---------------------------------------------------------- VHF/UHF gating

    [Theory]
    [InlineData(LicenseClass.Novice, false)]
    [InlineData(LicenseClass.Technician, true)]
    [InlineData(LicenseClass.General, true)]
    [InlineData(LicenseClass.Extra, true)]
    public async Task VhfAccess_FollowsTheTechnicianThreshold(LicenseClass licenseClass, bool expected)
    {
        var policy = PolicyWith(Licensed("W1ABC", licenseClass));

        var decision = await policy.CheckAsync("W1ABC", VhfPort());

        Assert.Equal(expected, decision.IsAllowed);
    }

    // ------------------------------------------------- the unknown-callsign rule

    /// <summary>
    /// The rule this whole layer exists to enforce: a callsign we cannot verify
    /// gets nothing on an RF port.
    /// </summary>
    [Fact]
    public async Task UnknownCallsign_IsRefusedOnHf()
    {
        var policy = PolicyWith();

        var decision = await policy.CheckAsync("ZZ9ZZZ", HfPort());

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.InsufficientClass, decision.DenialReason);
        Assert.Contains("No licence record found", decision.Reason);
    }

    [Fact]
    public async Task UnknownCallsign_IsRefusedOnVhf()
    {
        var policy = PolicyWith();

        var decision = await policy.CheckAsync("ZZ9ZZZ", VhfPort());

        Assert.False(decision.IsAllowed);
        Assert.Contains("No licence record found", decision.Reason);
    }

    [Fact]
    public async Task EmptyCallsign_IsRefused()
    {
        var policy = PolicyWith();

        var decision = await policy.CheckAsync("", HfPort());

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.NoCallsign, decision.DenialReason);
    }

    // ----------------------------------------------------- non-operable licences

    [Theory]
    [InlineData(LicenseStatus.Cancelled)]
    [InlineData(LicenseStatus.Expired)]
    [InlineData(LicenseStatus.Terminated)]
    public async Task NonOperableLicence_IsRefused(LicenseStatus status)
    {
        var record = new LicenseRecord
        {
            Callsign = "W1ABC",
            Class = LicenseClass.Extra,
            Status = status,
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
        };
        var policy = PolicyWith(record);

        var decision = await policy.CheckAsync("W1ABC", HfPort());

        Assert.False(decision.IsAllowed);
    }

    /// <summary>
    /// A cancelled licence and an unknown callsign are different problems, and
    /// the message must say which one it is. Reporting one as the other sends a
    /// sysop looking in the wrong place.
    /// </summary>
    [Fact]
    public async Task CancelledLicence_IsReportedAsCancelled_NotAsMissing()
    {
        var record = new LicenseRecord
        {
            Callsign = "KA1RIO",
            Class = LicenseClass.General,
            Status = LicenseStatus.Cancelled,
            ExpiryDate = new DateOnly(2011, 4, 24),
        };
        var policy = PolicyWith(record);

        var decision = await policy.CheckAsync("KA1RIO", HfPort());

        Assert.False(decision.IsAllowed);
        Assert.Contains("cancelled", decision.Reason);
        Assert.DoesNotContain("No licence record found", decision.Reason);
    }

    [Fact]
    public async Task ExpiredLicence_IsReportedAsExpired()
    {
        var record = new LicenseRecord
        {
            Callsign = "W1ABC",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-30)),
        };
        var policy = PolicyWith(record);

        var decision = await policy.CheckAsync("W1ABC", HfPort());

        Assert.False(decision.IsAllowed);
        Assert.Contains("expired", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------- sysop override: HF

    /// <summary>
    /// The restricted-class override is what makes 10 m workable: a Technician
    /// may operate there, but only the sysop knows the frequency and mode.
    /// </summary>
    [Fact]
    public async Task RestrictedClassOverride_AdmitsATechnicianToAnHfPort()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Technician));
        var tenMetres = new PortConfig
        {
            PortNum = 1, Id = "10m FM", Band = PortBand.Hf, AllowRestrictedClasses = true,
        };

        var decision = await policy.CheckAsync("W1ABC", tenMetres);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.IsPrivileged);
        Assert.Contains("restricted classes", decision.Reason);
    }

    /// <summary>
    /// The override lowers the bar to Technician, not to nothing. A Novice
    /// still cannot use it.
    /// </summary>
    [Fact]
    public async Task RestrictedClassOverride_StillRefusesBelowTechnician()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Novice));
        var tenMetres = new PortConfig
        {
            PortNum = 1, Id = "10m FM", Band = PortBand.Hf, AllowRestrictedClasses = true,
        };

        var decision = await policy.CheckAsync("W1ABC", tenMetres);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public async Task RestrictedClassOverride_StillRefusesAnUnknownCallsign()
    {
        var policy = PolicyWith();
        var tenMetres = new PortConfig
        {
            PortNum = 1, Id = "10m FM", Band = PortBand.Hf, AllowRestrictedClasses = true,
        };

        var decision = await policy.CheckAsync("ZZ9ZZZ", tenMetres);

        Assert.False(decision.IsAllowed);
    }

    // ------------------------------------------------------ sysop allow/deny

    [Fact]
    public async Task DenyList_RefusesEvenALicensedExtra()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Extra));
        var port = new PortConfig
        {
            PortNum = 1, Id = "HF", Band = PortBand.Hf, DenyCallsigns = ["W1ABC"],
        };

        var decision = await policy.CheckAsync("W1ABC", port);

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.OnDenyList, decision.DenialReason);
    }

    [Fact]
    public async Task AllowList_AdmitsBelowTheClassThreshold()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Technician));
        var port = new PortConfig
        {
            PortNum = 1, Id = "HF", Band = PortBand.Hf, AllowCallsigns = ["W1ABC"],
        };

        var decision = await policy.CheckAsync("W1ABC", port);

        Assert.True(decision.IsAllowed);
        Assert.True(decision.IsPrivileged);
    }

    /// <summary>
    /// Deny must beat allow. A sysop who has banned a callsign means it.
    /// </summary>
    [Fact]
    public async Task DenyList_BeatsTheAllowList()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Extra));
        var port = new PortConfig
        {
            PortNum = 1, Id = "HF", Band = PortBand.Hf,
            AllowCallsigns = ["W1ABC"], DenyCallsigns = ["W1ABC"],
        };

        var decision = await policy.CheckAsync("W1ABC", port);

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.OnDenyList, decision.DenialReason);
    }

    /// <summary>
    /// A list entry of W1ABC must also cover W1ABC-7, or an operator could
    /// evade a ban by changing SSID.
    /// </summary>
    [Fact]
    public async Task DenyList_MatchesRegardlessOfSsid()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Extra));
        var port = new PortConfig
        {
            PortNum = 1, Id = "HF", Band = PortBand.Hf, DenyCallsigns = ["W1ABC"],
        };

        var decision = await policy.CheckAsync("W1ABC-7", port);

        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public async Task AllowList_MatchesRegardlessOfSsid()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Technician));
        var port = new PortConfig
        {
            PortNum = 1, Id = "HF", Band = PortBand.Hf, AllowCallsigns = ["W1ABC-3"],
        };

        var decision = await policy.CheckAsync("W1ABC", port);

        Assert.True(decision.IsAllowed);
    }

    // ----------------------------------------------------------- non-RF ports

    [Fact]
    public async Task InternalPort_NeedsNoLicence()
    {
        var policy = PolicyWith();

        var decision = await policy.CheckAsync("ZZ9ZZZ", InternalPort());

        Assert.True(decision.IsAllowed);
        Assert.Contains("not an RF port", decision.Reason);
    }

    [Fact]
    public async Task InternalPort_StillHonoursADenyList()
    {
        var policy = PolicyWith();
        var port = new PortConfig
        {
            PortNum = 3, Id = "Internal", Band = PortBand.NonRadio, DenyCallsigns = ["W1ABC"],
        };

        var decision = await policy.CheckAsync("W1ABC", port);

        Assert.False(decision.IsAllowed);
    }

    // ------------------------------------------------------ unstated band = HF

    /// <summary>
    /// A port with no stated band is treated as HF. This is the safe default:
    /// guessing "probably VHF" would hand an unlicensed operator HF access.
    /// </summary>
    [Fact]
    public async Task UnstatedBand_IsTreatedAsHf()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Technician));

        var decision = await policy.CheckAsync("W1ABC", UnknownBandPort());

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.InsufficientClass, decision.DenialReason);
    }

    [Fact]
    public async Task UnstatedBand_AdmitsAGeneral()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.General));

        var decision = await policy.CheckAsync("W1ABC", UnknownBandPort());

        Assert.True(decision.IsAllowed);
    }

    // ----------------------------------------------------------- club stations

    /// <summary>
    /// A club station is operated under a control operator's licence, so the
    /// trustee's class decides whether the club may use an HF port.
    /// </summary>
    [Fact]
    public async Task ClubStation_IsJudgedByItsTrusteesClass()
    {
        var db = new LicenseDatabase();
        db.Load([
            new LicenseRecord
            {
                Callsign = "W1AW", Class = LicenseClass.Unknown, Status = LicenseStatus.Active,
                IsClub = true, TrusteeCallsign = "AF5ID",
                ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
            },
            Licensed("AF5ID", LicenseClass.Extra),
        ]);
        var policy = new AccessPolicy(db);

        var decision = await policy.CheckAsync("W1AW", HfPort());

        Assert.True(decision.IsAllowed);
        Assert.Equal(LicenseClass.Extra, decision.LicenseClass);
    }

    [Fact]
    public async Task ClubStation_WithATechnicianTrustee_IsRefusedOnHf()
    {
        var db = new LicenseDatabase();
        db.Load([
            new LicenseRecord
            {
                Callsign = "W1AW", Class = LicenseClass.Unknown, Status = LicenseStatus.Active,
                IsClub = true, TrusteeCallsign = "AF5ID",
                ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
            },
            Licensed("AF5ID", LicenseClass.Technician),
        ]);
        var policy = new AccessPolicy(db);

        var decision = await policy.CheckAsync("W1AW", HfPort());

        Assert.False(decision.IsAllowed);
    }

    // ------------------------------------------------- known-class convenience

    [Fact]
    public void CheckWithKnownClass_AppliesTheSameRules()
    {
        var policy = PolicyWith();

        Assert.False(policy.CheckWithKnownClass("W1ABC", HfPort(), LicenseClass.Technician).IsAllowed);
        Assert.True(policy.CheckWithKnownClass("W1ABC", HfPort(), LicenseClass.General).IsAllowed);
        Assert.True(policy.CheckWithKnownClass("W1ABC", VhfPort(), LicenseClass.Technician).IsAllowed);
        Assert.True(policy.CheckWithKnownClass("W1ABC", InternalPort(), LicenseClass.Unknown).IsAllowed);
    }

    [Fact]
    public void CheckWithKnownClass_RefusesAnEmptyCallsign()
    {
        var policy = PolicyWith();

        var decision = policy.CheckWithKnownClass("", HfPort(), LicenseClass.Extra);

        Assert.False(decision.IsAllowed);
        Assert.Equal(AccessDenialReason.NoCallsign, decision.DenialReason);
    }

    // ----------------------------------------------------------------- output

    [Fact]
    public async Task Decision_ExplainsItself()
    {
        var policy = PolicyWith(Licensed("W1ABC", LicenseClass.Technician));

        var denied = await policy.CheckAsync("W1ABC", HfPort());
        Assert.Contains("Technician", denied.Reason);
        Assert.Contains("General class or higher", denied.Reason);

        var allowed = await policy.CheckAsync("W1ABC", VhfPort());
        Assert.Contains("Technician", allowed.Reason);
        Assert.Contains("VHF/UHF", allowed.Reason);
    }
}
