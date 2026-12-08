using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using Xunit;

namespace QSPacket.Core.Tests;

public class LicenseClassTests
{
    [Theory]
    [InlineData('E', LicenseClass.Extra)]
    [InlineData('A', LicenseClass.Advanced)]
    [InlineData('G', LicenseClass.General)]
    [InlineData('P', LicenseClass.TechnicianPlus)]
    [InlineData('T', LicenseClass.Technician)]
    [InlineData('N', LicenseClass.Novice)]
    [InlineData('e', LicenseClass.Extra)]
    public void FccOperatorClassCodes_MapCorrectly(char code, LicenseClass expected)
    {
        Assert.Equal(expected, LicenseClassExtensions.FromFccCode(code));
    }

    [Theory]
    [InlineData('?')]
    [InlineData(' ')]
    [InlineData('Z')]
    public void UnknownOperatorClassCodes_MapToUnknown(char code)
    {
        Assert.Equal(LicenseClass.Unknown, LicenseClassExtensions.FromFccCode(code));
    }

    [Theory]
    [InlineData('A', LicenseStatus.Active)]
    [InlineData('E', LicenseStatus.Expired)]
    [InlineData('C', LicenseStatus.Cancelled)]
    [InlineData('T', LicenseStatus.Terminated)]
    public void FccLicenseStatusCodes_MapCorrectly(char code, LicenseStatus expected)
    {
        Assert.Equal(expected, LicenseStatusExtensions.FromFccCode(code));
    }

    /// <summary>
    /// The class ordering is the contract privilege checks rely on. If the
    /// sequence ever changes, Technician could end up above General and gain HF
    /// access. This test pins the order down.
    /// </summary>
    [Fact]
    public void ClassOrdering_IsMonotonic()
    {
        Assert.True(LicenseClass.Unknown < LicenseClass.Novice);
        Assert.True(LicenseClass.Novice < LicenseClass.Technician);
        Assert.True(LicenseClass.Technician < LicenseClass.TechnicianPlus);
        Assert.True(LicenseClass.TechnicianPlus < LicenseClass.General);
        Assert.True(LicenseClass.General < LicenseClass.Advanced);
        Assert.True(LicenseClass.Advanced < LicenseClass.Extra);
    }

    [Theory]
    [InlineData(LicenseClass.Novice, false)]
    [InlineData(LicenseClass.Technician, false)]
    [InlineData(LicenseClass.TechnicianPlus, false)]
    [InlineData(LicenseClass.General, true)]
    [InlineData(LicenseClass.Advanced, true)]
    [InlineData(LicenseClass.Extra, true)]
    public void HfPrivilege_FollowsTheRegulatoryThreshold(LicenseClass licenseClass, bool expected)
    {
        Assert.Equal(expected, licenseClass.CanOperateHf());
    }

    [Theory]
    [InlineData(LicenseClass.Novice, false)]
    [InlineData(LicenseClass.Technician, true)]
    [InlineData(LicenseClass.TechnicianPlus, true)]
    [InlineData(LicenseClass.General, true)]
    [InlineData(LicenseClass.Extra, true)]
    public void VhfPrivilege_FollowsTheRegulatoryThreshold(LicenseClass licenseClass, bool expected)
    {
        Assert.Equal(expected, licenseClass.CanOperateVhfUhf());
    }

    /// <summary>
    /// An unknown class must fail both privilege checks. Absence of data is
    /// never permission.
    /// </summary>
    [Fact]
    public void UnknownClass_HasNoPrivileges()
    {
        Assert.False(LicenseClass.Unknown.CanOperateHf());
        Assert.False(LicenseClass.Unknown.CanOperateVhfUhf());
    }
}

public class LicenseRecordTests
{
    private static LicenseRecord MakeRecord(
        LicenseStatus status = LicenseStatus.Active,
        DateOnly? expiry = null,
        LicenseClass licenseClass = LicenseClass.General) => new()
        {
            Callsign = "W1ABC",
            Class = licenseClass,
            Status = status,
            ExpiryDate = expiry,
        };

    [Fact]
    public void ActiveUnexpiredLicence_IsOperable()
    {
        var record = MakeRecord(expiry: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)));
        Assert.True(record.IsOperable);
    }

    [Fact]
    public void ActiveButExpiredLicence_IsNotOperable()
    {
        var record = MakeRecord(expiry: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)));
        Assert.False(record.IsOperable);
    }

    /// <summary>
    /// The expiry day itself is part of the licence: a licenced station may
    /// transmit on the day it expires and not the day after. Pinned to a named
    /// date so the boundary does not depend on when the test happens to run.
    /// </summary>
    [Fact]
    public void TheExpiryDay_IsStillOperableAndTheDayAfterIsNot()
    {
        var expiry = new DateOnly(2030, 6, 30);
        var record = MakeRecord(expiry: expiry);

        Assert.True(record.IsOperableOn(expiry.AddDays(-1)));
        Assert.True(record.IsOperableOn(expiry));
        Assert.False(record.IsOperableOn(expiry.AddDays(1)));
    }

    [Fact]
    public void ARecurringLicence_IsOperableOnAnyDate()
    {
        var record = MakeRecord(expiry: null);

        Assert.True(record.IsOperableOn(new DateOnly(2000, 1, 1)));
        Assert.True(record.IsOperableOn(new DateOnly(2100, 1, 1)));
    }

    [Theory]
    [InlineData(LicenseStatus.Cancelled)]
    [InlineData(LicenseStatus.Expired)]
    [InlineData(LicenseStatus.Terminated)]
    [InlineData(LicenseStatus.Unknown)]
    public void NonActiveStatuses_AreNotOperable(LicenseStatus status)
    {
        var record = MakeRecord(status: status, expiry: DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)));
        Assert.False(record.IsOperable);
    }
}

public class LicenseDatabaseTests
{
    private static LicenseRecord Record(
        string call,
        LicenseClass licenseClass = LicenseClass.General,
        LicenseStatus status = LicenseStatus.Active,
        DateOnly? grant = null,
        DateOnly? expiry = null,
        string? firstName = null,
        bool isClub = false,
        string? trustee = null) => new()
        {
            Callsign = call,
            Class = licenseClass,
            Status = status,
            GrantDate = grant,
            ExpiryDate = expiry,
            FirstName = firstName,
            IsClub = isClub,
            TrusteeCallsign = trustee,
        };

    [Fact]
    public async Task Lookup_FindsALoadedRecord()
    {
        var db = new LicenseDatabase();
        db.Load([Record("W1ABC", LicenseClass.Extra, firstName: "Alice")]);

        var result = await db.LookupAsync("W1ABC");

        Assert.True(result.Found);
        Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
        Assert.Equal("Alice", result.Record!.FirstName);
        Assert.Equal(LicenseLookupSource.LocalDatabase, result.Source);
    }

    [Fact]
    public async Task Lookup_IsCaseInsensitive()
    {
        var db = new LicenseDatabase();
        db.Load([Record("W1ABC")]);

        Assert.True((await db.LookupAsync("w1abc")).Found);
        Assert.True((await db.LookupAsync("W1abc")).Found);
    }

    /// <summary>
    /// SSIDs identify a station, not a person. Treating W1ABC-7 as someone else
    /// would let a banned operator reconnect with a different SSID.
    /// </summary>
    [Fact]
    public async Task Lookup_StripsTheSsid()
    {
        var db = new LicenseDatabase();
        db.Load([Record("W1ABC", LicenseClass.Extra)]);

        var result = await db.LookupAsync("W1ABC-7");

        Assert.True(result.Found);
        Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
    }

    [Fact]
    public async Task Lookup_OfAnEmptyCallsign_Fails()
    {
        var db = new LicenseDatabase();

        var result = await db.LookupAsync("");

        Assert.False(result.Found);
        Assert.NotNull(result.FailureReason);
    }

    [Fact]
    public async Task Lookup_OfAnUnknownCallsign_ReportsWhy()
    {
        var db = new LicenseDatabase();

        var result = await db.LookupAsync("ZZ9ZZZ");

        Assert.False(result.Found);
        Assert.Contains("ZZ9ZZZ", result.FailureReason!);
        Assert.Equal(LicenseClass.Unknown, result.EffectiveClass);
    }

    // ------------------------------------------------------ duplicate handling

    /// <summary>
    /// The FCC data contains the same callsign more than once: 85,203 callsigns
    /// appear in both an expired and a current record. The active record must
    /// win, or the node would refuse a valid licence.
    /// </summary>
    [Fact]
    public void Load_AnActiveRecordBeatsAnExpiredOne_RegardlessOfOrder()
    {
        var expired = Record("AA0AC", LicenseClass.Extra, LicenseStatus.Expired,
            grant: new DateOnly(1990, 3, 20), expiry: new DateOnly(2000, 3, 20));
        var active = Record("AA0AC", LicenseClass.Extra, LicenseStatus.Active,
            grant: new DateOnly(2025, 11, 29), expiry: new DateOnly(2036, 1, 1));

        // Expired first, then active.
        var dbA = new LicenseDatabase();
        dbA.Load([expired, active]);
        Assert.Equal(LicenseStatus.Active, dbA.LookupAsync("AA0AC").Result.Record!.Status);

        // Active first, then expired: the result must be the same.
        var dbB = new LicenseDatabase();
        dbB.Load([active, expired]);
        Assert.Equal(LicenseStatus.Active, dbB.LookupAsync("AA0AC").Result.Record!.Status);
    }

    [Fact]
    public void Load_CountsSupersededDuplicates()
    {
        var db = new LicenseDatabase();
        db.Load([
            Record("W1ABC", status: LicenseStatus.Expired, expiry: new DateOnly(2000, 1, 1)),
            Record("W1ABC", status: LicenseStatus.Active, expiry: new DateOnly(2030, 1, 1)),
            Record("W2XYZ"),
        ]);

        Assert.Equal(1, db.SupersededRecordCount);
        Assert.Equal(2, db.RecordCount);
    }

    [Fact]
    public void Load_ABetterKnownClassBeatsAnUnknownOne()
    {
        var club = Record("W1AW", LicenseClass.Unknown, isClub: true, trustee: "AF5ID");
        var individual = Record("W1AW", LicenseClass.Extra);

        var db = new LicenseDatabase();
        db.Load([club, individual]);

        Assert.Equal(LicenseClass.Extra, db.LookupAsync("W1AW").Result.EffectiveClass);
    }

    // ------------------------------------------------------- club stations

    /// <summary>
    /// A club station has no operator class of its own: it is operated under a
    /// control operator's licence, so the trustee's class decides.
    /// </summary>
    [Fact]
    public async Task Lookup_FollowsAClubTrusteeToFindTheClass()
    {
        var db = new LicenseDatabase();
        db.Load([
            Record("W1AW", LicenseClass.Unknown, isClub: true, trustee: "AF5ID"),
            Record("AF5ID", LicenseClass.Extra),
        ]);

        var result = await db.LookupWithTrusteeAsync("W1AW");

        Assert.True(result.Found);
        Assert.True(result.Record!.IsClub);
        Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
        Assert.Equal("W1AW", result.Record.Callsign);
    }

    [Fact]
    public async Task Lookup_OfAClubWithAnUnknownTrustee_StaysUnknown()
    {
        var db = new LicenseDatabase();
        db.Load([Record("W1AW", LicenseClass.Unknown, isClub: true, trustee: "NOTFOUND")]);

        var result = await db.LookupWithTrusteeAsync("W1AW");

        Assert.Equal(LicenseClass.Unknown, result.EffectiveClass);
    }

    // ------------------------------------------------------------- overrides

    [Fact]
    public async Task SysopOverride_WinsOverTheDatabase()
    {
        var db = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Overrides = { ["W1ABC"] = Record("W1ABC", LicenseClass.Extra) },
        });
        db.Load([Record("W1ABC", LicenseClass.Novice)]);

        var result = await db.LookupAsync("W1ABC");

        Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
        Assert.Equal(LicenseLookupSource.SysopOverride, result.Source);
    }

    // --------------------------------------------------- network lookup gating

    /// <summary>
    /// The network must never be consulted in cache-only mode, which is the
    /// default. This is the pure-RF rule applied to licence lookups.
    /// </summary>
    [Fact]
    public async Task CacheOnlyMode_NeverCallsTheNetwork()
    {
        var provider = new CountingProvider();
        var db = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.CacheOnly,
            OnDemandLookupEnabled = true,
        }) { NetworkProvider = provider };

        await db.LookupAsync("W1ABC");

        Assert.Equal(0, provider.CallCount);
    }

    /// <summary>
    /// Even in the lookup mode, the sysop's separate opt-in must be on.
    /// </summary>
    [Fact]
    public async Task LookupModeWithTheOptInOff_NeverCallsTheNetwork()
    {
        var provider = new CountingProvider();
        var db = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.CacheWithLookup,
            OnDemandLookupEnabled = false,
        }) { NetworkProvider = provider };

        await db.LookupAsync("W1ABC");

        Assert.Equal(0, provider.CallCount);
    }

    [Fact]
    public async Task LookupModeWithTheOptInOn_DoesCallTheNetwork()
    {
        var provider = new CountingProvider
        {
            Result = Record("W1ABC", LicenseClass.Technician),
        };
        var db = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.CacheWithLookup,
            OnDemandLookupEnabled = true,
        }) { NetworkProvider = provider };

        var result = await db.LookupAsync("W1ABC");

        Assert.Equal(1, provider.CallCount);
        Assert.True(result.Found);
        Assert.Equal(LicenseClass.Technician, result.EffectiveClass);
        Assert.Equal(LicenseLookupSource.NetworkLookup, result.Source);
    }

    [Fact]
    public async Task FullLocalDatabaseMode_NeverCallsTheNetwork()
    {
        var provider = new CountingProvider();
        var db = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.FullLocalDatabase,
            OnDemandLookupEnabled = true,
        }) { NetworkProvider = provider };

        await db.LookupAsync("W1ABC");

        Assert.Equal(0, provider.CallCount);
    }

    // ----------------------------------------------------------- persistence

    [Fact]
    public async Task SaveAndLoad_RoundTripsTheDatabase()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-test-{Guid.NewGuid():N}.json");
        try
        {
            var original = new LicenseDatabase();
            original.Load([
                Record("W1ABC", LicenseClass.Extra, firstName: "Alice"),
                Record("K2DEF", LicenseClass.Technician, firstName: "Bob"),
            ]);
            await original.SaveAsync(path);

            var reloaded = new LicenseDatabase();
            Assert.True(await reloaded.LoadAsync(path));

            Assert.Equal(2, reloaded.RecordCount);
            var result = await reloaded.LookupAsync("W1ABC");
            Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
            Assert.Equal("Alice", result.Record!.FirstName);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// The file is gzipped, because the uncompressed form is about 344 MB for
    /// the full FCC database and a sysop on an SD card notices that.
    /// </summary>
    [Fact]
    public async Task Save_WritesACompressedFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-gzip-{Guid.NewGuid():N}.json");
        try
        {
            var db = new LicenseDatabase();
            db.Load(Enumerable.Range(0, 500)
                .Select(i => Record($"W{i}ABC", LicenseClass.General, firstName: "Test"))
                .ToList());

            await db.SaveAsync(path);

            // Gzip magic bytes: 0x1F 0x8B.
            var header = new byte[2];
            await using (var file = File.OpenRead(path))
                _ = await file.ReadAsync(header);

            Assert.Equal(0x1F, header[0]);
            Assert.Equal(0x8B, header[1]);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// An uncompressed database written by an earlier build must still load,
    /// so upgrading does not force a 193 MB re-download.
    /// </summary>
    [Fact]
    public async Task Load_AcceptsAnUncompressedFileFromAnOlderBuild()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-plain-{Guid.NewGuid():N}.json");
        try
        {
            // The shape an earlier build wrote: plain JSON, with the computed
            // properties included.
            const string legacy = """
                {"SavedAt":"2026-01-01T00:00:00+00:00","Records":[
                  {"Callsign":"W1ABC","Class":"Extra","Status":"Active",
                   "FirstName":"Alice","City":"COVENTRY","State":"CT",
                   "IsClub":false,"IsOperable":true,"EffectiveClass":"Extra"}
                ]}
                """;

            await File.WriteAllTextAsync(path, legacy);

            var db = new LicenseDatabase();
            Assert.True(await db.LoadAsync(path));
            Assert.Equal(1, db.RecordCount);

            var result = await db.LookupAsync("W1ABC");
            Assert.True(result.Found);
            Assert.Equal(LicenseClass.Extra, result.EffectiveClass);
            Assert.Equal("Alice", result.Record!.FirstName);
        }
        finally { File.Delete(path); }
    }

    /// <summary>
    /// A stored IsOperable would still read true after the licence expired.
    /// The value must be computed from the dates, never read from the file.
    /// </summary>
    [Fact]
    public async Task Load_IgnoresAStoredOperabilityFlag()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-stale-{Guid.NewGuid():N}.json");
        try
        {
            // A record whose stored flag claims it is operable, but whose
            // expiry date is long past.
            const string stale = """
                {"SavedAt":"2020-01-01T00:00:00+00:00","Records":[
                  {"Callsign":"W1ABC","Class":"Extra","Status":"Active",
                   "ExpiryDate":"2020-01-01","IsOperable":true}
                ]}
                """;

            await File.WriteAllTextAsync(path, stale);

            var db = new LicenseDatabase();
            Assert.True(await db.LoadAsync(path));

            var record = (await db.LookupAsync("W1ABC")).Record!;
            Assert.False(record.IsOperable);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task LoadAsync_OfAMissingFile_IsNotAnError()
    {
        var db = new LicenseDatabase();
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-missing-{Guid.NewGuid():N}.json");

        Assert.False(await db.LoadAsync(path));
        Assert.Equal(0, db.RecordCount);
    }

    /// <summary>
    /// A corrupt database file must be reported as a failed load, not silently
    /// treated as empty: the caller needs to know its data is gone.
    /// </summary>
    [Fact]
    public async Task LoadAsync_OfACorruptFile_ReportsFailure()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-corrupt-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(path, "{ this is not valid json");

            var db = new LicenseDatabase();

            Assert.False(await db.LoadAsync(path));
            Assert.Equal(0, db.RecordCount);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task SaveAsync_LeavesNoTemporaryFileBehind()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-atomic-{Guid.NewGuid():N}.json");
        try
        {
            var db = new LicenseDatabase();
            db.Load([Record("W1ABC")]);
            await db.SaveAsync(path);

            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { File.Delete(path); }
    }

    private sealed class CountingProvider : ILicenseLookupProvider
    {
        public int CallCount { get; private set; }
        public LicenseRecord? Result { get; init; }

        public Task<LicenseRecord?> LookupAsync(string callsign, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(Result);
        }
    }
}

public class UlsAmateurParserTests
{
    /// <summary>
    /// Builds ULS files in the real pipe-delimited format, using the field
    /// positions verified against the live FCC data, so the parser is tested
    /// against the shape it will actually meet.
    /// </summary>
    private static string WriteUlsFiles(
        (string SystemId, string Call, char Status, string Service, string Grant, string Expiry)[] headers,
        (string SystemId, string Call, string Class, string Trustee)[] amateurs,
        (string SystemId, string Call, string EntityName, string First, string Last)[] entities,
        string? streetAddress = null,
        string city = "",
        string state = "")
    {
        string dir = Path.Combine(Path.GetTempPath(), $"qspacket-uls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);

        // HD.dat: 59 fields. Field 2 = system id, 5 = call, 6 = status,
        // 7 = service, 8 = grant, 9 = expiry.
        var hdLines = headers.Select(h =>
        {
            var f = new string[59];
            Array.Fill(f, "");
            f[0] = "HD";
            f[1] = h.SystemId;
            f[4] = h.Call;
            f[5] = h.Status.ToString();
            f[6] = h.Service;
            f[7] = h.Grant;
            f[8] = h.Expiry;
            return string.Join("|", f);
        });

        // AM.dat: 18 fields. Field 2 = system id, 5 = call, 6 = class, 9 = trustee.
        var amLines = amateurs.Select(a =>
        {
            var f = new string[18];
            Array.Fill(f, "");
            f[0] = "AM";
            f[1] = a.SystemId;
            f[4] = a.Call;
            f[5] = a.Class;
            f[8] = a.Trustee;
            return string.Join("|", f);
        });

        // EN.dat: 30 fields. Field 2 = system id, 5 = call, 6 = entity type,
        // 8 = entity name, 9 = first, 11 = last, 16 = street, 17 = city,
        // 18 = state.
        var enLines = entities.Select(e =>
        {
            var f = new string[30];
            Array.Fill(f, "");
            f[0] = "EN";
            f[1] = e.SystemId;
            f[4] = e.Call;
            f[5] = "L";
            f[7] = e.EntityName;
            f[8] = e.First;
            f[10] = e.Last;
            if (streetAddress is not null) f[15] = streetAddress;
            f[16] = city;
            f[17] = state;
            return string.Join("|", f);
        });

        File.WriteAllLines(Path.Combine(dir, "HD.dat"), hdLines);
        File.WriteAllLines(Path.Combine(dir, "AM.dat"), amLines);
        File.WriteAllLines(Path.Combine(dir, "EN.dat"), enLines);

        return dir;
    }

    [Fact]
    public async Task Parse_ReadsAnIndividualLicence()
    {
        string dir = WriteUlsFiles(
            [("100", "W1ABC", 'A', "HA", "01/15/2020", "01/15/2030")],
            [("100", "W1ABC", "E", "")],
            [("100", "W1ABC", "SMITH, ALICE M", "ALICE", "SMITH")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"),
                Path.Combine(dir, "AM.dat"),
                Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.Equal("W1ABC", record.Callsign);
            Assert.Equal(LicenseClass.Extra, record.Class);
            Assert.Equal(LicenseStatus.Active, record.Status);
            Assert.Equal("Alice", record.FirstName);
            Assert.False(record.IsClub);
            Assert.Equal(new DateOnly(2020, 1, 15), record.GrantDate);
            Assert.Equal(new DateOnly(2030, 1, 15), record.ExpiryDate);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// A club station has a blank operator class and a trustee. It must be
    /// recognised as a club so the trustee's class can be followed.
    /// </summary>
    [Fact]
    public async Task Parse_RecognisesAClubStation()
    {
        string dir = WriteUlsFiles(
            [("200", "W1AW", 'A', "HA", "12/08/2020", "02/26/2031")],
            [("200", "W1AW", "", "AF5ID")],
            [("200", "W1AW", "ARRL HQ OPERATORS CLUB", "", "")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.True(record.IsClub);
            Assert.Equal("AF5ID", record.TrusteeCallsign);
            Assert.Equal(LicenseClass.Unknown, record.Class);
            Assert.Null(record.FirstName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_ReadsVanityLicences()
    {
        string dir = WriteUlsFiles(
            [("300", "K1ZZ", 'A', "HV", "01/01/2021", "01/01/2031")],
            [("300", "K1ZZ", "E", "")],
            [("300", "K1ZZ", "SUMNER, DAVID G", "DAVID", "SUMNER")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.Equal(LicenseClass.Extra, record.Class);
            Assert.Equal("David", record.FirstName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_SkipsNonAmateurServices()
    {
        string dir = WriteUlsFiles(
            [
                ("400", "W1ABC", 'A', "HA", "01/01/2020", "01/01/2030"),
                ("401", "WQ1XYZ", 'A', "LM", "01/01/2020", "01/01/2030"),
            ],
            [("400", "W1ABC", "G", ""), ("401", "WQ1XYZ", "", "")],
            [("400", "W1ABC", "A, B", "B", "A"), ("401", "WQ1XYZ", "A COMPANY", "", "")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            Assert.Single(records);
            Assert.Equal("W1ABC", records[0].Callsign);
            Assert.Equal(1, parser.Statistics.NonAmateurRecordsSkipped);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// A malformed line must be counted and skipped, not abort an import that
    /// took minutes to download.
    /// </summary>
    [Fact]
    public async Task Parse_SkipsMalformedLinesAndKeepsGoing()
    {
        string dir = WriteUlsFiles(
            [
                ("500", "W1ABC", 'A', "HA", "01/01/2020", "01/01/2030"),
                ("501", "W2XYZ", 'A', "HA", "01/01/2020", "01/01/2030"),
            ],
            [("500", "W1ABC", "G", ""), ("501", "W2XYZ", "T", "")],
            [("500", "W1ABC", "A, B", "B", "A"), ("501", "W2XYZ", "C, D", "D", "C")]);

        try
        {
            // Truncate one line so it cannot be parsed.
            string hdPath = Path.Combine(dir, "HD.dat");
            var lines = await File.ReadAllLinesAsync(hdPath);
            lines[1] = "HD|501|truncated";
            await File.WriteAllLinesAsync(hdPath, lines);

            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                hdPath, Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            Assert.Single(records);
            Assert.Equal("W1ABC", records[0].Callsign);
            Assert.Equal(1, parser.Statistics.MalformedHeaderLines);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_ReportsProgress()
    {
        string dir = WriteUlsFiles(
            [("600", "W1ABC", 'A', "HA", "01/01/2020", "01/01/2030")],
            [("600", "W1ABC", "G", "")],
            [("600", "W1ABC", "A, B", "B", "A")]);

        try
        {
            var reports = new SynchronousProgress<UlsImportProgress>();
            var parser = new UlsAmateurParser();

            await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"),
                reports);

            // Progress is reported at the end of each file regardless of size.
            Assert.NotEmpty(reports.Items);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_ReadsCityAndState()
    {
        string dir = WriteUlsFiles(
            [("800", "K1ZZ", 'A', "HA", "01/01/2021", "01/01/2031")],
            [("800", "K1ZZ", "E", "")],
            [("800", "K1ZZ", "SUMNER, DAVID G", "DAVID", "SUMNER")],
            streetAddress: "684 CEDAR SWAMP RD",
            city: "COVENTRY",
            state: "CT");

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.Equal("COVENTRY", record.City);
            Assert.Equal("CT", record.State);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>
    /// The street address must never be read, even though the file contains it.
    /// City and state answer the question a packet operator has; a home address
    /// has no place in a packet node's data.
    /// </summary>
    [Fact]
    public async Task Parse_DoesNotReadTheStreetAddress()
    {
        string dir = WriteUlsFiles(
            [("900", "W1ABC", 'A', "HA", "01/01/2020", "01/01/2030")],
            [("900", "W1ABC", "G", "")],
            [("900", "W1ABC", "SMITH, ALICE", "ALICE", "SMITH")],
            streetAddress: "12345 SECRET HOLLOW LANE",
            city: "NEWINGTON",
            state: "CT");

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);

            // The city came through, so the row was parsed.
            Assert.Equal("NEWINGTON", record.City);

            // But nothing on the record carries the street text.
            string everything = string.Join('|',
                record.Callsign, record.City, record.State, record.FirstName,
                record.TrusteeCallsign, record.Class.ToString(), record.Status.ToString());

            Assert.DoesNotContain("SECRET", everything);
            Assert.DoesNotContain("HOLLOW", everything);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_HandlesAMissingCityAndState()
    {
        string dir = WriteUlsFiles(
            [("1000", "W1ABC", 'A', "HA", "01/01/2020", "01/01/2030")],
            [("1000", "W1ABC", "G", "")],
            [("1000", "W1ABC", "SMITH, ALICE", "ALICE", "SMITH")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.Null(record.City);
            Assert.Null(record.State);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Parse_HandlesAMissingDateWithoutFailing()
    {
        string dir = WriteUlsFiles(
            [("700", "W1ABC", 'A', "HA", "", "")],
            [("700", "W1ABC", "G", "")],
            [("700", "W1ABC", "A, B", "B", "A")]);

        try
        {
            var parser = new UlsAmateurParser();
            var records = await parser.ParseAsync(
                Path.Combine(dir, "HD.dat"), Path.Combine(dir, "AM.dat"), Path.Combine(dir, "EN.dat"));

            var record = Assert.Single(records);
            Assert.Null(record.GrantDate);
            Assert.Null(record.ExpiryDate);
        }
        finally { Directory.Delete(dir, true); }
    }
}
