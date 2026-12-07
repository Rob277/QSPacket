using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The Models tab: the catalogue, grouped by hardware tier, with an install
/// button per entry.
/// <para>
/// Nothing on this page runs on its own: a download begins only from a button
/// press, and only for a model the inference runtime this build references can
/// open. An entry for a newer family is still listed so the choice is visible,
/// with Install disabled: downloading 1 GB of weights the node cannot load
/// would be a long wait followed by nothing. A pinned entry asks which host it
/// may contact first; an un-pinned one makes no request at all and the
/// downloader's refusal names the field the catalogue is missing. Everything
/// else is described and left to the sysop to place by hand.
/// </para>
/// </summary>
public sealed class AssistantModelsViewModel
{
    private readonly string _modelsFolder;
    private readonly ModelDownloader _downloader;

    public AssistantModelsViewModel(string configPath, ModelDownloader? downloader = null)
    {
        _downloader = downloader ?? new ModelDownloader();

        // Installed weights live beside the configuration, which is writable
        // for an ordinary user; the application directory is not, on Linux.
        _modelsFolder = Path.Combine(
            Path.GetDirectoryName(configPath) ?? ".", ModelCatalog.FolderName);

        var tiers = new (ModelTier Tier, string Heading)[]
        {
            (ModelTier.Pi4, "Raspberry Pi 4 and comparable boards (2–4 GB)"),
            (ModelTier.Pi5, "Raspberry Pi 5, or a Pi 4 with 8 GB"),
            (ModelTier.Desktop, "Desktop, or a remote endpoint"),
        };

        Groups = new ObservableCollection<ModelTierGroupViewModel>(
            tiers.Select(tier => new ModelTierGroupViewModel(
                tier.Heading,
                ModelCatalog.ForTier(tier.Tier)
                    .Select(entry => new ModelEntryViewModel(entry, _modelsFolder, _downloader, AskAsync))
                    .ToList())));
    }

    public ObservableCollection<ModelTierGroupViewModel> Groups { get; }

    public string NetworkNote =>
        "Nothing here is downloaded until you press Install, and nothing is fetched on its own. "
        + "The node runs without a model; the assistant simply stays off.";

    public string SpaceSummary
    {
        get
        {
            long free = FileSystemSpace.AvailableBytes(_modelsFolder);
            string where = $"Models folder: {_modelsFolder}";

            return free >= 0
                ? $"{where} — {free / (1024.0 * 1024 * 1024):0.0} GB free."
                : $"{where}.";
        }
    }

    /// <summary>
    /// Told only when the folder actually holds more than one model. The note
    /// is advice about a state the page can see for itself, so printing it on
    /// a fresh install would be noise about a problem that does not exist yet.
    /// </summary>
    public string AmbiguityNote =>
        ModelFiles() > 1
            ? "More than one model is in the folder. Set the model override on the Assistant tab so "
              + "the node knows which one to load."
            : "";

    public bool HasAmbiguityNote => AmbiguityNote.Length > 0;

    /// <summary>How many model files the folder holds, for the note above.</summary>
    private int ModelFiles()
    {
        try
        {
            return Directory.Exists(_modelsFolder)
                ? Directory.GetFiles(_modelsFolder, "*.gguf").Length
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder is reported by the download itself; the note
            // here must not turn a listing into an exception.
            return 0;
        }
    }

    /// <summary>Set by the window, so a download can ask before using the network.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    private Task<bool> AskAsync(ConfirmRequest request) =>
        ConfirmAsync?.Invoke(request) ?? Task.FromResult(false);
}

/// <summary>One hardware tier and the models suggested for it.</summary>
public sealed class ModelTierGroupViewModel
{
    public ModelTierGroupViewModel(string heading, IReadOnlyList<ModelEntryViewModel> entries)
    {
        Heading = heading;
        Entries = entries;
    }

    public string Heading { get; }

    public IReadOnlyList<ModelEntryViewModel> Entries { get; }
}

/// <summary>
/// One catalogue entry as the page shows it: what it is, what it will not do
/// well, and whether it is installed, installable by this build, or neither.
/// </summary>
public sealed partial class ModelEntryViewModel : ObservableObject
{
    private readonly ModelCatalogEntry _entry;
    private readonly string _modelsFolder;
    private readonly ModelDownloader _downloader;
    private readonly Func<ConfirmRequest, Task<bool>> _confirm;

    private CancellationTokenSource? _operation;

    public ModelEntryViewModel(
        ModelCatalogEntry entry,
        string modelsFolder,
        ModelDownloader downloader,
        Func<ConfirmRequest, Task<bool>> confirm)
    {
        _entry = entry;
        _modelsFolder = modelsFolder;
        _downloader = downloader;
        _confirm = confirm;

        RefreshFromDisk();
    }

    public string Title => _entry.DisplayName;

    public string Summary => $"{SizeText} · {_entry.Licence}";

    public string SizeText => _entry.ApproxBytes >= 1024L * 1024 * 1024
        ? $"{_entry.ApproxBytes / (1024.0 * 1024 * 1024):0.0} GB"
        : $"{_entry.ApproxBytes / (1024 * 1024)} MB";

    public string Caution => _entry.Caution ?? "";

    public bool HasCaution => Caution.Length > 0;

    /// <summary>
    /// Why Install is turned off for a model this build cannot load. Empty for
    /// everything else, so the page only explains the obstacle where there is one.
    /// </summary>
    public string RuntimeNote => _entry.IsLoadable
        ? ""
        : "Install is disabled because this build's inference runtime is too old to open this "
          + "model. It is listed so the choice is visible; a build with the newer runtime named in "
          + "its notes makes it installable.";

    public bool HasRuntimeNote => RuntimeNote.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall))]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    [ObservableProperty] private string _state = "";

    /// <summary>Whether the card shows an Install button at all: not for one already on disk.</summary>
    public bool ShowInstall => !IsInstalled && !IsBusy;

    /// <summary>
    /// Whether Install can be pressed. False on a model this build's runtime
    /// cannot open: the button stays visible, disabled, beside the reason.
    /// </summary>
    public bool CanInstall => ShowInstall && _entry.IsLoadable;

    public bool HasMessage => Message.Length > 0;

    /// <summary>Re-reads whether the file for this entry is present in the models folder.</summary>
    private void RefreshFromDisk()
    {
        string path = Path.Combine(_modelsFolder, Path.GetFileName(_entry.FileName));
        IsInstalled = File.Exists(path);

        if (IsInstalled)
        {
            State = "Installed";
            Message = path;
        }
        else
        {
            State = _entry.IsLoadable ? "Not installed" : "Install unavailable";
            Message = "";
        }
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (!CanInstall) return;

        // Only a pinned entry reaches the network, so only that case is worth a
        // confirmation. An un-pinned one is refused by the downloader below,
        // which names the missing field; asking permission for a request that
        // will not be made would just train the sysop to dismiss the dialog.
        if (_entry.IsDownloadable)
        {
            bool confirmed = await _confirm(new ConfirmRequest
            {
                Title = $"Install {_entry.DisplayName}",
                Message = $"{_entry.DisplayName} is about {SizeText}. Pressing Download fetches it from "
                        + $"{HostOf(_entry.DownloadUrl)} into the models folder. This is a network request; "
                        + "nothing else in QSPacket is contacted.",
                ConfirmLabel = "Download",
            });

            if (!confirmed) return;
        }

        _operation = new CancellationTokenSource();
        IsBusy = true;
        State = "Starting…";
        Message = "";

        try
        {
            var progress = new Progress<ModelDownloadProgress>(report =>
            {
                State = report.TotalBytes > 0
                    ? $"Downloading… {100.0 * report.BytesReceived / report.TotalBytes:0}%"
                    : report.Message;
            });

            var result = await _downloader
                .DownloadAsync(_entry, _modelsFolder, progress, _operation.Token);

            if (result.Succeeded)
            {
                IsInstalled = true;
                State = "Installed";
                Message = result.Path ?? "";
            }
            else if (result.WasCancelled)
            {
                State = "Cancelled";
            }
            else
            {
                State = "Not installed";
                Message = result.FailureReason ?? "The download failed.";
            }
        }
        catch (Exception ex)
        {
            State = "Not installed";
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
            _operation?.Dispose();
            _operation = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _operation?.Cancel();

    private static string HostOf(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "the model host";
}
