using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The Callsigns tab: how the node resolves a callsign to a licence class.
/// <para>
/// Everything that reaches the network is here and nowhere else, behind a
/// button the sysop presses. The node never downloads the FCC database on its
/// own initiative, and a node with no database still runs: it simply treats
/// every callsign as unverified.
/// </para>
/// </summary>
public sealed partial class LicenseSettingsViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private CancellationTokenSource? _operation;

    public LicenseSettingsViewModel(MainWindowViewModel main)
    {
        _main = main;

        var config = main.Config;
        Mode = config.CallsignDbMode;
        RefreshIntervalDays = config.CallsignDbRefreshIntervalDays;
        OnDemandLookup = config.CallsignDbOnDemandLookupEnabled;

        RefreshStatus();
    }

    // ------------------------------------------------------------------ mode

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeDescription))]
    [NotifyPropertyChangedFor(nameof(ShowsLookupOption))]
    [NotifyPropertyChangedFor(nameof(ShowsImport))]
    private CallsignDbMode _mode = CallsignDbMode.CacheOnly;

    [ObservableProperty] private int _refreshIntervalDays;
    [ObservableProperty] private bool _onDemandLookup;

    public IReadOnlyList<CallsignDbMode> Modes { get; } = Enum.GetValues<CallsignDbMode>();

    /// <summary>Explains the consequence of the chosen mode in plain terms.</summary>
    public string ModeDescription => Mode switch
    {
        CallsignDbMode.FullLocalDatabase =>
            "The whole FCC amateur database is kept on this machine, so callsigns resolve with no " +
            "network access at all. Needs about 200 MB of disk and a one-off import.",

        CallsignDbMode.CacheWithLookup =>
            "A small cache is kept, and callsigns not in it can be looked up on demand. This is the " +
            "only mode that reaches the network, and only when you enable lookups below.",

        _ =>
            "Only callsigns already seen are known. Anything else is treated as unverified and gets " +
            "no RF access on any band (HF or VHF/UHF). No network access at any point.",
    };

    /// <summary>On-demand lookup only means anything in the lookup mode.</summary>
    public bool ShowsLookupOption => Mode == CallsignDbMode.CacheWithLookup;

    /// <summary>Importing is only meaningful for the full local database.</summary>
    public bool ShowsImport => Mode == CallsignDbMode.FullLocalDatabase;

    // ---------------------------------------------------------------- status

    [ObservableProperty] private string _statusSummary = "";
    [ObservableProperty] private string _statusDetail = "";

    /// <summary>True while an import or download is running.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartOperation))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    private bool _isWorking;

    [ObservableProperty] private string _progressMessage = "";

    /// <summary>Null when the operation's total size is not known.</summary>
    [ObservableProperty] private double? _progressFraction;

    [ObservableProperty] private bool _isIndeterminate = true;

    public bool IsBusy => IsWorking;
    public bool CanStartOperation => !IsWorking;

    /// <summary>Re-reads the database's state into the display strings.</summary>
    public void RefreshStatus()
    {
        var database = _main.Licenses;

        if (database is null)
        {
            StatusSummary = "No licence database is loaded.";
            StatusDetail = "Choose a mode and, for a full database, import one below.";
            return;
        }

        StatusSummary = database.RecordCount > 0
            ? $"{database.RecordCount:N0} licences"
            : "Database is empty";

        var parts = new List<string>();

        if (database.DatabaseAsOf is { } asOf)
            parts.Add($"built {asOf.LocalDateTime:yyyy-MM-dd HH:mm}");
        else if (database.RecordCount > 0)
            parts.Add("build time unknown");

        if (database.CacheCount > 0)
            parts.Add($"{database.CacheCount:N0} cached lookups");

        if (database.SupersededRecordCount > 0)
            parts.Add($"{database.SupersededRecordCount:N0} duplicate callsigns resolved");

        if (database.RecordCount == 0 && Mode == CallsignDbMode.FullLocalDatabase)
            parts.Add("every callsign will be unverified until a database is imported");

        StatusDetail = string.Join("  ·  ", parts);
    }

    // ------------------------------------------------------------ operations

    /// <summary>Asks the view for a path, returning null when cancelled.</summary>
    public Func<PickerRequest, Task<string?>>? RequestPathAsync { get; set; }

    [RelayCommand]
    private async Task DownloadAndImportAsync()
    {
        if (IsWorking) return;

        // The one place in the node that reaches the network on the sysop's
        // behalf. Say so before doing it.
        var proceed = await AskForConfirmationAsync(
            "Download the FCC licence database?",
            "This downloads about 193 MB from the FCC and then imports it. " +
            "It is the only step in this window that uses the network.",
            "Download");

        if (!proceed) return;

        await RunOperationAsync(async (progress, token) =>
        {
            var downloader = new FccDownloader();
            string dataDir = Path.GetDirectoryName(_main.ConfigPath) ?? ".";
            string archivePath = Path.Combine(dataDir, "l_amat.zip");

            var download = await downloader.DownloadAsync(archivePath, progress: progress, cancellationToken: token);

            if (download.WasCancelled) return OperationOutcome.Cancelled();
            if (!download.Succeeded) return OperationOutcome.Failed(download.FailureReason!);

            _main.AppendLine(ConsoleLineKind.Info,
                $"Downloaded {download.Bytes / 1024 / 1024:N0} MB. Importing…");

            var importer = new LicenseImporter();
            string workDir = Path.Combine(dataDir, "uls-work");

            var database = _main.Licenses!;
            var result = await importer.ImportAndSaveAsync(
                (p, t) => importer.ImportFromZipAsync(archivePath, workDir, p, t),
                database, progress, token);

            if (result.WasCancelled) return OperationOutcome.Cancelled();
            if (!result.Succeeded) return OperationOutcome.Failed(result.FailureReason!);

            return OperationOutcome.Done(
                $"Imported {database.RecordCount:N0} licences from the FCC archive.");
        });
    }

    [RelayCommand]
    private async Task ImportFromZipAsync()
    {
        if (IsWorking) return;

        string? path = await PickAsync("Choose the FCC licence archive", "l_amat.zip", isFolder: false);
        if (path is null) return;

        await RunOperationAsync(async (progress, token) =>
        {
            var importer = new LicenseImporter();
            string dataDir = Path.GetDirectoryName(_main.ConfigPath) ?? ".";
            string workDir = Path.Combine(dataDir, "uls-work");

            var database = _main.Licenses!;
            var result = await importer.ImportAndSaveAsync(
                (p, t) => importer.ImportFromZipAsync(path, workDir, p, t),
                database, progress, token);

            if (result.WasCancelled) return OperationOutcome.Cancelled();
            if (!result.Succeeded) return OperationOutcome.Failed(result.FailureReason!);

            return OperationOutcome.Done($"Imported {database.RecordCount:N0} licences.");
        });
    }

    [RelayCommand]
    private async Task ImportFromFolderAsync()
    {
        if (IsWorking) return;

        string? path = await PickAsync(
            "Choose the folder containing HD.dat, AM.dat and EN.dat",
            "Select this folder", isFolder: true);
        if (path is null) return;

        await RunOperationAsync(async (progress, token) =>
        {
            var importer = new LicenseImporter();
            var database = _main.Licenses!;

            var result = await importer.ImportAndSaveAsync(
                (p, t) => importer.ImportFromDirectoryAsync(path, p, t),
                database, progress, token);

            if (result.WasCancelled) return OperationOutcome.Cancelled();
            if (!result.Succeeded) return OperationOutcome.Failed(result.FailureReason!);

            return OperationOutcome.Done($"Imported {database.RecordCount:N0} licences.");
        });
    }

    [RelayCommand]
    private void CancelOperation() => _operation?.Cancel();

    /// <summary>
    /// Runs an import or download with progress, cancellation and honest
    /// reporting of what happened.
    /// </summary>
    private async Task RunOperationAsync(
        Func<IProgress<ImportProgress>, CancellationToken, Task<OperationOutcome>> operation)
    {
        IsWorking = true;
        ProgressMessage = "Starting…";
        ProgressFraction = null;
        IsIndeterminate = true;

        _operation = new CancellationTokenSource();
        var token = _operation.Token;

        var progress = new Progress<ImportProgress>(p =>
        {
            ProgressMessage = p.Message;
            ProgressFraction = p.Fraction;
            IsIndeterminate = p.Fraction is null;
        });

        try
        {
            var outcome = await operation(progress, token);

            if (outcome.WasCancelled)
            {
                _main.AppendLine(ConsoleLineKind.Warning, "Licence import cancelled. Nothing was changed.");
                ProgressMessage = "Cancelled";
            }
            else if (!outcome.Succeeded)
            {
                _main.AppendLine(ConsoleLineKind.Error, $"Licence import failed: {outcome.Message}");
                ProgressMessage = "Failed";
            }
            else
            {
                _main.AppendLine(ConsoleLineKind.Info, outcome.Message ?? "Licence import complete.");
                ProgressMessage = "Complete";

                var database = _main.Licenses;
                if (database is not null)
                {
                    _main.AppendLine(ConsoleLineKind.Info,
                        $"  {database.RecordCount:N0} licences, " +
                        $"{database.SupersededRecordCount:N0} duplicate callsigns resolved.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _main.AppendLine(ConsoleLineKind.Warning, "Licence import cancelled.");
            ProgressMessage = "Cancelled";
        }
        catch (Exception ex)
        {
            _main.AppendLine(ConsoleLineKind.Error, $"Licence import failed: {ex.Message}");
            ProgressMessage = "Failed";
        }
        finally
        {
            _operation?.Dispose();
            _operation = null;
            IsWorking = false;
            RefreshStatus();
        }
    }

    private Task<string?> PickAsync(string title, string placeholder, bool isFolder)
    {
        if (RequestPathAsync is null) return Task.FromResult<string?>(null);

        return RequestPathAsync(new PickerRequest
        {
            Title = title,
            Placeholder = placeholder,
            IsFolder = isFolder,
        });
    }

    /// <summary>Asks the view to confirm, returning false when declined.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    private Task<bool> AskForConfirmationAsync(string title, string message, string confirmLabel)
    {
        if (ConfirmAsync is null) return Task.FromResult(false);

        return ConfirmAsync(new ConfirmRequest
        {
            Title = title,
            Message = message,
            ConfirmLabel = confirmLabel,
        });
    }

    /// <summary>
    /// Applies the chosen settings to a configuration. The live one is the
    /// default; Setup passes its working copy, so Cancel has nothing to undo.
    /// </summary>
    public void ApplyToConfig(QspacketConfig? target = null)
    {
        target ??= _main.Config;

        target.CallsignDbMode = Mode;
        target.CallsignDbRefreshIntervalDays = RefreshIntervalDays;
        target.CallsignDbOnDemandLookupEnabled = OnDemandLookup;
    }

    /// <summary>
    /// Persists the settings and rebuilds the database, so a mode change takes
    /// effect immediately.
    /// </summary>
    public async Task SaveAsync()
    {
        ApplyToConfig();
        await _main.SaveConfigAsync();
        await _main.ReloadLicenseDatabaseAsync();
        RefreshStatus();
    }
}

/// <summary>A request for the view to show a file or folder picker.</summary>
public sealed class PickerRequest
{
    public required string Title { get; init; }

    public required string Placeholder { get; init; }

    public bool IsFolder { get; init; }

    /// <summary>
    /// File patterns to show, when the caller knows them. Null means the
    /// picker's own default, which is the licence archive.
    /// </summary>
    public string[]? Patterns { get; init; }

    /// <summary>Name for the pattern list. Ignored when Patterns is null.</summary>
    public string? TypeName { get; init; }
}

/// <summary>A request for the view to confirm a consequential action.</summary>
public sealed class ConfirmRequest
{
    public required string Title { get; init; }
    public required string Message { get; init; }
    public required string ConfirmLabel { get; init; }
}

/// <summary>What an import or download did.</summary>
public readonly record struct OperationOutcome(
    bool Succeeded, bool WasCancelled, string? Message)
{
    public static OperationOutcome Done(string message) => new(true, false, message);
    public static OperationOutcome Failed(string message) => new(false, false, message);
    public static OperationOutcome Cancelled() => new(false, true, null);
}
