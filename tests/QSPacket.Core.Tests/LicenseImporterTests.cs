using System.IO.Compression;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The importer reads the FCC's published files. These tests build archives in
/// the real pipe-delimited format, using the field positions verified against
/// live data, so the importer is exercised against the shape it will meet.
/// </summary>
public class LicenseImporterTests : IDisposable
{
    private readonly string _root;

    public LicenseImporterTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"qspacket-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* best effort */ }
    }

    // ------------------------------------------------------------ file builders

    private static string HeaderLine(string systemId, string call, char status, string service) =>
        BuildRow(59, f =>
        {
            f[0] = "HD";
            f[1] = systemId;
            f[4] = call;
            f[5] = status.ToString();
            f[6] = service;
            f[7] = "01/15/2020";
            f[8] = "01/15/2030";
        });

    private static string AmateurLine(string systemId, string call, string opClass, string trustee = "") =>
        BuildRow(18, f =>
        {
            f[0] = "AM";
            f[1] = systemId;
            f[4] = call;
            f[5] = opClass;
            f[8] = trustee;
        });

    private static string EntityLine(
        string systemId, string call, string first, string last, string city, string state) =>
        BuildRow(30, f =>
        {
            f[0] = "EN";
            f[1] = systemId;
            f[4] = call;
            f[5] = "L";
            f[7] = $"{last}, {first}".Trim(',', ' ');
            f[8] = first;
            f[10] = last;
            f[16] = city;
            f[17] = state;
        });

    private static string BuildRow(int fields, Action<string[]> fill)
    {
        var f = new string[fields];
        Array.Fill(f, "");
        fill(f);
        return string.Join("|", f);
    }

    /// <summary>Writes a valid three-file ULS set into a directory.</summary>
    private string WriteUlsFiles(params (string SystemId, string Call, string Class, string City, string State)[] entries)
    {
        string dir = Path.Combine(_root, $"uls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);

        File.WriteAllLines(Path.Combine(dir, "HD.dat"),
            entries.Select(e => HeaderLine(e.SystemId, e.Call, 'A', "HA")));
        File.WriteAllLines(Path.Combine(dir, "AM.dat"),
            entries.Select(e => AmateurLine(e.SystemId, e.Call, e.Class)));
        File.WriteAllLines(Path.Combine(dir, "EN.dat"),
            entries.Select(e => EntityLine(e.SystemId, e.Call, "Test", "User", e.City, e.State)));

        return dir;
    }

    // ------------------------------------------------------------ directory import

    [Fact]
    public async Task ImportFromDirectory_ReadsEveryRecord()
    {
        string dir = WriteUlsFiles(
            ("1", "W1ABC", "E", "COVENTRY", "CT"),
            ("2", "K2DEF", "G", "DULUTH", "MN"),
            ("3", "N3GHI", "T", "PHOENIX", "AZ"));

        var importer = new LicenseImporter();
        var result = await importer.ImportFromDirectoryAsync(dir);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Records);
        Assert.Equal(3, result.Records!.Count);

        var extra = result.Records.First(r => r.Callsign == "W1ABC");
        Assert.Equal(LicenseClass.Extra, extra.Class);
        Assert.Equal("COVENTRY", extra.City);
        Assert.Equal("CT", extra.State);
    }

    /// <summary>
    /// A missing file must produce a message naming what is missing, rather
    /// than an exception or a silently empty database.
    /// </summary>
    [Fact]
    public async Task ImportFromDirectory_MissingFile_ExplainsWhich()
    {
        string dir = Path.Combine(_root, "incomplete");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "HD.dat"), "HD|x|y||W1ABC|A|HA||||");

        var importer = new LicenseImporter();
        var result = await importer.ImportFromDirectoryAsync(dir);

        Assert.False(result.Succeeded);
        Assert.Contains("AM.dat", result.FailureReason);
        Assert.Contains("EN.dat", result.FailureReason);
    }

    [Fact]
    public async Task ImportFromDirectory_MissingDirectory_Explains()
    {
        var importer = new LicenseImporter();
        var result = await importer.ImportFromDirectoryAsync(
            Path.Combine(_root, "does-not-exist"));

        Assert.False(result.Succeeded);
        Assert.Contains("not found", result.FailureReason);
    }

    // --------------------------------------------------------------- zip import

    /// <summary>
    /// Builds a zip shaped like the FCC archive, including an unrelated large
    /// file that must not be extracted.
    /// </summary>
    private string WriteUlsZip(params (string SystemId, string Call, string Class, string City, string State)[] entries)
    {
        string sourceDir = WriteUlsFiles(entries);
        string zipPath = Path.Combine(_root, $"l_amat-{Guid.NewGuid():N}.zip");

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        foreach (var name in new[] { "HD.dat", "AM.dat", "EN.dat" })
            zip.CreateEntryFromFile(Path.Combine(sourceDir, name), name);

        // The real archive carries history and comment files too. They must be
        // ignored, not extracted.
        var decoy = zip.CreateEntry("HS.dat");
        using (var writer = new StreamWriter(decoy.Open()))
            writer.Write(new string('x', 4096));

        return zipPath;
    }

    [Fact]
    public async Task ImportFromZip_ExpandsAndReads()
    {
        string zipPath = WriteUlsZip(
            ("1", "W1ABC", "E", "COVENTRY", "CT"),
            ("2", "K2DEF", "T", "DULUTH", "MN"));

        string workDir = Path.Combine(_root, "work");
        var importer = new LicenseImporter();

        var result = await importer.ImportFromZipAsync(zipPath, workDir);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Records!.Count);
        Assert.True(File.Exists(Path.Combine(workDir, "HD.dat")));
    }

    /// <summary>
    /// Only the three needed files are extracted. The FCC archive holds another
    /// 200 MB of history and comments the node has no use for.
    /// </summary>
    [Fact]
    public async Task ImportFromZip_ExtractsOnlyWhatItNeeds()
    {
        string zipPath = WriteUlsZip(("1", "W1ABC", "G", "BEACON", "NY"));
        string workDir = Path.Combine(_root, "work-selective");

        var importer = new LicenseImporter();
        await importer.ImportFromZipAsync(zipPath, workDir);

        Assert.True(File.Exists(Path.Combine(workDir, "HD.dat")));
        Assert.True(File.Exists(Path.Combine(workDir, "AM.dat")));
        Assert.True(File.Exists(Path.Combine(workDir, "EN.dat")));
        Assert.False(File.Exists(Path.Combine(workDir, "HS.dat")));
    }

    [Fact]
    public async Task ImportFromZip_MissingArchive_Explains()
    {
        var importer = new LicenseImporter();
        var result = await importer.ImportFromZipAsync(
            Path.Combine(_root, "nope.zip"), Path.Combine(_root, "work"));

        Assert.False(result.Succeeded);
        Assert.Contains("not found", result.FailureReason);
    }

    [Fact]
    public async Task ImportFromZip_NotAZip_Explains()
    {
        string bogus = Path.Combine(_root, "bogus.zip");
        await File.WriteAllTextAsync(bogus, "this is not a zip file");

        var importer = new LicenseImporter();
        var result = await importer.ImportFromZipAsync(bogus, Path.Combine(_root, "work"));

        Assert.False(result.Succeeded);
        Assert.NotNull(result.FailureReason);
    }

    /// <summary>
    /// A zip that lacks the amateur files must say so, because the FCC ships
    /// other services in the same format and a sysop could easily grab the
    /// wrong one.
    /// </summary>
    [Fact]
    public async Task ImportFromZip_WrongServiceFile_Explains()
    {
        string zipPath = Path.Combine(_root, "wrong-service.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("something-else.dat");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("not a ULS file");
        }

        var importer = new LicenseImporter();
        var result = await importer.ImportFromZipAsync(zipPath, Path.Combine(_root, "work"));

        Assert.False(result.Succeeded);
        Assert.Contains("HD.dat", result.FailureReason);
        Assert.Contains("l_amat.zip", result.FailureReason);
    }

    // ------------------------------------------------------------- import + save

    [Fact]
    public async Task ImportAndSave_LoadsAndPersists()
    {
        string dir = WriteUlsFiles(
            ("1", "W1ABC", "E", "COVENTRY", "CT"),
            ("2", "K2DEF", "G", "DULUTH", "MN"));

        string dbPath = Path.Combine(_root, "licenses.json");
        var database = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.FullLocalDatabase,
            DatabasePath = dbPath,
        });

        var importer = new LicenseImporter();
        var result = await importer.ImportAndSaveAsync(
            (p, t) => importer.ImportFromDirectoryAsync(dir, p, t),
            database);

        Assert.True(result.Succeeded);
        Assert.Equal(2, database.RecordCount);
        Assert.True(File.Exists(dbPath));

        // And it must reload from disk.
        var reloaded = new LicenseDatabase();
        Assert.True(await reloaded.LoadAsync(dbPath));
        Assert.Equal(2, reloaded.RecordCount);

        var lookup = await reloaded.LookupAsync("W1ABC");
        Assert.True(lookup.Found);
        Assert.Equal(LicenseClass.Extra, lookup.EffectiveClass);
    }

    /// <summary>
    /// A failed import must leave the existing database alone, so a sysop who
    /// picks the wrong file does not lose a working database.
    /// </summary>
    [Fact]
    public async Task ImportAndSave_OnFailure_LeavesTheExistingDatabaseIntact()
    {
        var database = new LicenseDatabase();
        database.Load([new LicenseRecord
        {
            Callsign = "W1ABC",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
        }]);

        var importer = new LicenseImporter();
        var result = await importer.ImportAndSaveAsync(
            (p, t) => importer.ImportFromDirectoryAsync(Path.Combine(_root, "nope"), p, t),
            database);

        Assert.False(result.Succeeded);
        Assert.Equal(1, database.RecordCount);
        Assert.True((await database.LookupAsync("W1ABC")).Found);
    }

    [Fact]
    public async Task ImportAndSave_ReportsProgress()
    {
        string dir = WriteUlsFiles(("1", "W1ABC", "G", "BEACON", "NY"));

        // Progress<T> posts its callback asynchronously, so a plain list can
        // still be empty when the assertion runs. This collector is invoked
        // synchronously instead, which is what the test actually means.
        var reports = new SynchronousProgress<ImportProgress>();
        var importer = new LicenseImporter();
        var database = new LicenseDatabase();

        await importer.ImportAndSaveAsync(
            (p, t) => importer.ImportFromDirectoryAsync(dir, p, t),
            database,
            reports);

        Assert.NotEmpty(reports.Items);
        Assert.Contains(reports.Items, r => r.Stage == ImportStage.Done);
    }

    [Fact]
    public async Task ImportFromDirectory_CanBeCancelled()
    {
        string dir = WriteUlsFiles(("1", "W1ABC", "G", "BEACON", "NY"));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var importer = new LicenseImporter();
        var result = await importer.ImportFromDirectoryAsync(dir, null, cts.Token);

        Assert.True(result.WasCancelled);
        Assert.False(result.Succeeded);
    }

    // ------------------------------------------------------------------ progress

    [Fact]
    public void ImportProgress_ComputesAFractionWhenTheTotalIsKnown()
    {
        Assert.Equal(0.5, new ImportProgress(ImportStage.Parsing, "x", 50, 100).Fraction);
        Assert.Null(new ImportProgress(ImportStage.Parsing, "x", 50, 0).Fraction);
    }

    [Fact]
    public void ImportProgress_ClampsAFractionPastTheTotal()
    {
        Assert.Equal(1.0, new ImportProgress(ImportStage.Parsing, "x", 150, 100).Fraction);
    }
}

/// <summary>
/// The downloader is the only network path in the licence subsystem. These
/// tests use a stubbed HTTP handler, so they exercise the logic without
/// actually fetching 193 MB.
/// </summary>
public class FccDownloaderTests : IDisposable
{
    private readonly string _root;

    public FccDownloaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"qspacket-download-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* best effort */ }
    }

    /// <summary>Returns a fixed response, optionally failing or truncating.</summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly byte[] _content;
        private readonly System.Net.HttpStatusCode _status;

        public StubHandler(byte[] content, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK)
        {
            _content = content;
            _status = status;
        }

        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;

            var response = new HttpResponseMessage(_status)
            {
                Content = new ByteArrayContent(_content),
            };
            response.Content.Headers.ContentLength = _content.Length;

            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Download_WritesTheFile()
    {
        // The downloader sanity-checks for a plausible size, so the stub has to
        // exceed the floor it uses.
        var content = new byte[60 * 1024 * 1024];
        var handler = new StubHandler(content);
        var downloader = new FccDownloader(new HttpClient(handler));

        string destination = Path.Combine(_root, "l_amat.zip");
        var result = await downloader.DownloadAsync(destination);

        Assert.True(result.Succeeded);
        Assert.True(File.Exists(destination));
        Assert.Equal(content.Length, result.Bytes);
    }

    /// <summary>
    /// A truncated download must be rejected rather than left on disk to fail
    /// confusingly during the import.
    /// </summary>
    [Fact]
    public async Task Download_RejectsATruncatedFile()
    {
        var handler = new StubHandler(new byte[1024]);
        var downloader = new FccDownloader(new HttpClient(handler));

        string destination = Path.Combine(_root, "truncated.zip");
        var result = await downloader.DownloadAsync(destination);

        Assert.False(result.Succeeded);
        Assert.Contains("too small", result.FailureReason);
        Assert.False(File.Exists(destination));

        // And the partial file must be cleaned up, not left behind.
        Assert.False(File.Exists(destination + ".part"));
    }

    [Fact]
    public async Task Download_ReportsAServerError()
    {
        var handler = new StubHandler([], System.Net.HttpStatusCode.ServiceUnavailable);
        var downloader = new FccDownloader(new HttpClient(handler));

        var result = await downloader.DownloadAsync(Path.Combine(_root, "x.zip"));

        Assert.False(result.Succeeded);
        Assert.Contains("503", result.FailureReason);
        Assert.Contains("Import from file", result.FailureReason);
    }

    [Fact]
    public async Task Download_ReportsProgress()
    {
        var handler = new StubHandler(new byte[60 * 1024 * 1024]);
        var downloader = new FccDownloader(new HttpClient(handler));

        var reports = new SynchronousProgress<ImportProgress>();
        var result = await downloader.DownloadAsync(
            Path.Combine(_root, "progress.zip"),
            progress: reports);

        Assert.True(result.Succeeded);
        Assert.NotEmpty(reports.Items);
    }

    [Fact]
    public async Task Download_CanBeCancelled()
    {
        var handler = new StubHandler(new byte[60 * 1024 * 1024]);
        var downloader = new FccDownloader(new HttpClient(handler));

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        string destination = Path.Combine(_root, "cancelled.zip");
        var result = await downloader.DownloadAsync(destination, cancellationToken: cts.Token);

        Assert.True(result.WasCancelled);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task Download_WithNoDestination_Fails()
    {
        var downloader = new FccDownloader();
        var result = await downloader.DownloadAsync("");

        Assert.False(result.Succeeded);
        Assert.Contains("destination", result.FailureReason);
    }

    /// <summary>
    /// The remote timestamp is only ever advisory, so a server that does not
    /// answer must yield null rather than an exception.
    /// </summary>
    [Fact]
    public async Task RemoteTimestamp_ReturnsNullWhenUnavailable()
    {
        var handler = new StubHandler([], System.Net.HttpStatusCode.NotFound);
        var downloader = new FccDownloader(new HttpClient(handler));

        Assert.Null(await downloader.GetRemoteTimestampAsync());
    }
}
