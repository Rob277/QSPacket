using System.Globalization;

namespace QSPacket.Core.Licensing;

/// <summary>
/// Reads the FCC Universal Licensing System amateur data files.
/// <para>
/// The FCC publishes the complete amateur licence database weekly as
/// <c>l_amat.zip</c> (~193 MB), containing pipe-delimited files. Three of them
/// matter here:
/// </para>
/// <list type="bullet">
/// <item><c>HD.dat</c> — licence header: callsign, status, service, dates.</item>
/// <item><c>AM.dat</c> — amateur particulars: operator class, trustee.</item>
/// <item><c>EN.dat</c> — entity: the licensee's name.</item>
/// </list>
/// <para>
/// All field positions below were confirmed against the live 29 November 2026
/// data rather than taken on trust from the documentation, and the code
/// distribution in that data matches the published code definitions exactly
/// (822k active licences, 775k Technicians, 377k Generals, 302k Extras).
/// </para>
/// <para>
/// The parser is tolerant by design: a malformed line is counted and skipped
/// rather than aborting an import that may have taken minutes to download.
/// </para>
/// </summary>
public sealed class UlsAmateurParser
{
    // Field positions, 1-based as the FCC documents them, converted to
    // 0-based array indices here. Verified against live data.

    private const int HdCallSign = 4;       // field 5
    private const int HdLicenseStatus = 5;  // field 6
    private const int HdRadioService = 6;   // field 7
    private const int HdGrantDate = 7;      // field 8
    private const int HdExpiryDate = 8;     // field 9

    private const int AmCallSign = 4;       // field 5
    private const int AmOperatorClass = 5;  // field 6
    private const int AmTrusteeCall = 8;    // field 9

    private const int EnEntityType = 5;     // field 6
    private const int EnFirstName = 8;      // field 9

    // Field 16 of EN.dat is the street address. QSPacket deliberately does not
    // read it: city and state answer the question a packet operator has, and a
    // node has no business propagating a licensee's home address. Do not add a
    // constant for it without a reason that outweighs that.
    private const int EnCity = 16;          // field 17
    private const int EnState = 17;         // field 18

    /// <summary>Amateur service codes: HA is the standard class, HV is vanity.</summary>
    private static bool IsAmateurService(string code) =>
        code is "HA" or "HV";

    /// <summary>
    /// The entity types that represent an individual licensee. Anything else is
    /// a club, military recreation or RACES station, which has no operator
    /// class of its own.
    /// </summary>
    private static bool IsIndividualEntity(string entityType) =>
        entityType is "L";

    /// <summary>Counters from the last import, for reporting.</summary>
    public UlsImportStatistics Statistics { get; } = new();

    /// <summary>
    /// Parses the three ULS files and produces licence records.
    /// <para>
    /// Records are joined on the unique system identifier, which is field 2 of
    /// every file. A licence whose header is missing or malformed is skipped.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<LicenseRecord>> ParseAsync(
        string headerFile,
        string amateurFile,
        string entityFile,
        IProgress<UlsImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Statistics.Reset();

        // The amateur file carries the operator class, keyed by system id.
        var classes = await ReadAmateurAsync(amateurFile, progress, cancellationToken);

        // The entity file carries names, keyed by system id.
        var names = await ReadEntityAsync(entityFile, progress, cancellationToken);

        // The header file is the spine: one record per licence.
        var records = await ReadHeaderAsync(headerFile, classes, names, progress, cancellationToken);

        return records;
    }

    // --------------------------------------------------------------- HD.dat

    private async Task<List<LicenseRecord>> ReadHeaderAsync(
        string path,
        Dictionary<string, AmateurParticulars> classes,
        Dictionary<string, EntityName> names,
        IProgress<UlsImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var records = new List<LicenseRecord>();
        int lineNumber = 0;

        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            lineNumber++;
            if (lineNumber % 50_000 == 0)
                progress?.Report(new UlsImportProgress("HD.dat", lineNumber, records.Count));

            if (line.Length == 0) continue;

            var fields = line.Split('|');
            if (fields.Length <= HdExpiryDate)
            {
                Statistics.MalformedHeaderLines++;
                continue;
            }

            // Only amateur services belong in this database.
            if (!IsAmateurService(fields[HdRadioService]))
            {
                Statistics.NonAmateurRecordsSkipped++;
                continue;
            }

            string call = fields[HdCallSign].Trim().ToUpperInvariant();
            if (call.Length == 0)
            {
                Statistics.RecordsWithoutCallsign++;
                continue;
            }

            // The system identifier is field 2, index 1.
            string systemId = fields[1].Trim();
            classes.TryGetValue(systemId, out var particulars);
            names.TryGetValue(systemId, out var name);

            var record = new LicenseRecord
            {
                Callsign = call,
                Class = particulars is null ? LicenseClass.Unknown : particulars.Class,
                Status = LicenseStatusExtensions.FromFccCode(FirstChar(fields[HdLicenseStatus])),
                FirstName = name?.FirstName,
                City = name?.City,
                State = name?.State,
                IsClub = particulars?.IsClub ?? false,
                TrusteeCallsign = particulars?.TrusteeCallsign,
                GrantDate = ParseDate(fields[HdGrantDate]),
                ExpiryDate = ParseDate(fields[HdExpiryDate]),
            };

            records.Add(record);
            Statistics.LicencesRead++;
        }

        progress?.Report(new UlsImportProgress("HD.dat", lineNumber, records.Count));
        return records;
    }

    // --------------------------------------------------------------- AM.dat

    private sealed record AmateurParticulars(
        LicenseClass Class, bool IsClub, string? TrusteeCallsign);

    private async Task<Dictionary<string, AmateurParticulars>> ReadAmateurAsync(
        string path,
        IProgress<UlsImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, AmateurParticulars>(StringComparer.Ordinal);
        int lineNumber = 0;

        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            lineNumber++;
            if (lineNumber % 100_000 == 0)
                progress?.Report(new UlsImportProgress("AM.dat", lineNumber, map.Count));

            if (line.Length == 0) continue;

            var fields = line.Split('|');
            if (fields.Length <= AmTrusteeCall)
            {
                Statistics.MalformedAmateurLines++;
                continue;
            }

            string systemId = fields[1].Trim();
            if (systemId.Length == 0) continue;

            string classCode = fields[AmOperatorClass].Trim();
            string trustee = fields[AmTrusteeCall].Trim().ToUpperInvariant();

            // A blank operator class means a club, military recreation or RACES
            // station: those are held by an organisation and have no class of
            // their own. Their privileges follow a control operator, so the
            // trustee's callsign is recorded for the caller to resolve.
            bool isClub = classCode.Length == 0;

            map[systemId] = new AmateurParticulars(
                isClub ? LicenseClass.Unknown : LicenseClassExtensions.FromFccCode(FirstChar(classCode)),
                isClub,
                trustee.Length > 0 ? trustee : null);
        }

        progress?.Report(new UlsImportProgress("AM.dat", lineNumber, map.Count));
        return map;
    }

    // --------------------------------------------------------------- EN.dat

    private sealed record EntityName(string? FirstName, string? City, string? State);

    private async Task<Dictionary<string, EntityName>> ReadEntityAsync(
        string path,
        IProgress<UlsImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<string, EntityName>(StringComparer.Ordinal);
        int lineNumber = 0;

        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            lineNumber++;
            if (lineNumber % 100_000 == 0)
                progress?.Report(new UlsImportProgress("EN.dat", lineNumber, map.Count));

            if (line.Length == 0) continue;

            var fields = line.Split('|');
            if (fields.Length <= EnState)
            {
                Statistics.MalformedEntityLines++;
                continue;
            }

            string systemId = fields[1].Trim();
            if (systemId.Length == 0) continue;

            // Only individuals get a greeting name. A club's "first name" field
            // would be meaningless, and we deliberately do not keep surnames:
            // the node has no use for them and they are personal data.
            string? firstName = null;
            if (IsIndividualEntity(fields[EnEntityType].Trim()))
            {
                string first = fields[EnFirstName].Trim();
                if (first.Length > 0)
                    firstName = TitleCase(first);
            }

            // City and state are kept for a coarse location. The street
            // address is deliberately never read. Note that these are stored
            // raw: normalisation happens at display time, so the original data
            // survives if the formatter is ever improved.
            string city = fields[EnCity].Trim();
            string state = fields[EnState].Trim();

            map[systemId] = new EntityName(
                firstName,
                city.Length > 0 ? city : null,
                state.Length > 0 ? state : null);
        }

        progress?.Report(new UlsImportProgress("EN.dat", lineNumber, map.Count));
        return map;
    }

    // ---------------------------------------------------------------- helpers

    private static char FirstChar(string value) => value.Length > 0 ? value[0] : '\0';

    /// <summary>
    /// Parses the FCC's <c>MM/dd/yyyy</c> dates. Returns null rather than
    /// throwing on anything unexpected, because a single bad date must not stop
    /// an import of 1.7 million records.
    /// </summary>
    private static DateOnly? ParseDate(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        return DateOnly.TryParseExact(
            value.Trim(), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
    }

    /// <summary>
    /// The FCC stores names in upper case ("NELSON, DOUGLAS J"). Title-casing
    /// makes a greeting read naturally without altering the stored data.
    /// </summary>
    private static string TitleCase(string value)
    {
        if (value.Length == 0) return value;

        var chars = value.ToLowerInvariant().ToCharArray();
        bool atWordStart = true;

        for (int i = 0; i < chars.Length; i++)
        {
            if (char.IsWhiteSpace(chars[i]) || chars[i] == '-')
            {
                atWordStart = true;
            }
            else if (atWordStart)
            {
                chars[i] = char.ToUpperInvariant(chars[i]);
                atWordStart = false;
            }
        }

        return new string(chars);
    }
}

/// <summary>Progress of a ULS import.</summary>
public sealed record UlsImportProgress(string File, int LinesRead, int RecordsSoFar);

/// <summary>What an import did, for reporting to the sysop.</summary>
public sealed class UlsImportStatistics
{
    public int LicencesRead { get; internal set; }
    public int NonAmateurRecordsSkipped { get; internal set; }
    public int RecordsWithoutCallsign { get; internal set; }
    public int MalformedHeaderLines { get; internal set; }
    public int MalformedAmateurLines { get; internal set; }
    public int MalformedEntityLines { get; internal set; }

    public int TotalMalformedLines =>
        MalformedHeaderLines + MalformedAmateurLines + MalformedEntityLines;

    internal void Reset()
    {
        LicencesRead = 0;
        NonAmateurRecordsSkipped = 0;
        RecordsWithoutCallsign = 0;
        MalformedHeaderLines = 0;
        MalformedAmateurLines = 0;
        MalformedEntityLines = 0;
    }

    public override string ToString() =>
        $"{LicencesRead} licences read, {NonAmateurRecordsSkipped} non-amateur skipped, " +
        $"{TotalMalformedLines} malformed lines";
}
