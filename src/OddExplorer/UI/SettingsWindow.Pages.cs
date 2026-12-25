using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OddExplorer.Engine;
using OddExplorer.Services;
using OddSnap.UI;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace OddExplorer.UI;

public partial class SettingsWindow
{
    internal const string Repository = "https://github.com/jasperdevs/odd-explorer", Website = "https://jasperdevs.github.io/odd-explorer/";

    private readonly StackPanel _searched = new(), _leftOut = new(), _inside = new();
    private Border _indexCard = null!, _contentCard = null!, _versionCard = null!, _allDrives = null!;
    private System.Windows.Controls.Button _check = null!, _install = null!;
    private readonly ProgressBar _downloaded = new() { Height = 4, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private UpdateCheckResult? _news;
    private CancellationTokenSource? _download;
    private bool _checks;

    private void BuildPages()
    {
        BuildGeneral(GeneralPage);
        BuildExplorer(ExplorerPage);
        BuildFolders(FoldersPage);
        BuildInside(InsidePage);
        BuildAbout(AboutPage);
        PageTitleText.Text = Words.T("General");
        ShowEngineStatus(_finder.Engine.Status);
        ShowContentStatus();
    }

    private void BuildGeneral(StackPanel page)
    {
        Section(page, "Opening it");
        var keys = new HotkeyBox(Settings);
        keys.Chosen += (modifiers, key) =>
        {
            (Settings.HotkeyModifiers, Settings.HotkeyKey) = (modifiers, key);
            Save();
            HotkeyChanged?.Invoke();
        };
        _keysCard = Card(page, "\uE765", "Shortcut", KeysAbout, keys);
        Card(page, "\uE7E8", "Start with the computer", OperatingSystem.IsWindows() ? "Starts OddExplorer quietly when you sign in to Windows." : "Starts OddExplorer quietly when you sign in.",
            Switch(Settings.StartWithSystem, on => Settings.StartWithSystem = on));

        Section(page, "The search window");
        Card(page, "\uE8A7", "Enter", "What happens with the chosen file. Ctrl+Enter does the other one.".Replace("Ctrl+Enter", HotkeyFormatter.Shown("Ctrl+Enter")),
            Choice([(ResultAction.Open, "Opens it"), (ResultAction.ShowInFolder, "Shows it in its folder")], Settings.EnterAction, value => Settings.EnterAction = value));
        Card(page, "\uE8A1", "Preview", "Shows what is in the chosen file.", Switch(Settings.ShowPreview, on => Settings.ShowPreview = on));
        Card(page, "\uE81C", "Keep the last search", "It is there again next time, and typing replaces it.", Switch(Settings.KeepQuery, on => Settings.KeepQuery = on));
        Card(page, "\uE718", "Stay open", "Keeps the search on the screen when you click somewhere else.", Switch(Settings.StayOpen, on => Settings.StayOpen = on));
        Card(page, "\uE734", "Learn what you open", "Files you open from here often or lately come first. Only this computer knows.",
            Press("Forget", ForgetOpened), Switch(Settings.LearnFromOpened, on => Settings.LearnFromOpened = on));

        Section(page, "Appearance");
        if (LocalizationService.Languages.Count(language => LocalizationService.HasInterfaceTranslations(language.Code)) > 1)
            Card(page, "\uF2B7", "Language", "", Choice(
                LocalizationService.Languages.Where(language => LocalizationService.HasInterfaceTranslations(language.Code)).Select(language => (language.Code, language.NativeName)).Prepend((LocalizationService.AutoLanguageCode, "As the system")),
                Settings.InterfaceLanguage, code => { Settings.InterfaceLanguage = code; LocalizationService.ApplyCurrentCulture(code); }));
        Card(page, "\uE740", "Size", "Makes the windows of OddExplorer bigger or smaller.",
            Choice(new[] { 0.8, 0.9, 1, 1.1, 1.2, 1.3, 1.4 }.Select(scale => (scale, $"{scale * 100:0}%")), Settings.UiScale, scale => { Settings.UiScale = scale; UiScale.Set(scale); }));
        Card(page, "\uE7AD", "Animations", "Windows and lists move and fade.", Switch(!Settings.DisableAnimations, on => { Settings.DisableAnimations = !on; Motion.Disabled = !on; }));
    }

    // Folders

    private void BuildExplorer(StackPanel page)
    {
        var explorer = Settings.Explorer;
        Section(page, "What is shown");
        Card(page, "\uE890", "Hidden files", OperatingSystem.IsWindows() ? "Files that Windows and programs keep out of sight." : "Files whose names start with a dot, and others that programs keep out of sight.", Seen(explorer.ShowHidden, on => explorer.ShowHidden = on));
        Card(page, "\uE8AC", "File extensions", "Shows .jpg, .pdf and so on.", Seen(explorer.ShowExtensions, on => explorer.ShowExtensions = on));
        Card(page, "\uE8B7", "Folders first", "Folders stand above the files, however they are sorted.", Seen(explorer.FoldersFirst, on => explorer.FoldersFirst = on));
        Card(page, "\uE9D2", "Sizes of folders", "Shows how much is in each folder. They come from the list of your files, so nothing has to be counted.", Seen(explorer.ShowFolderSizes, on => explorer.ShowFolderSizes = on));
        Card(page, "\uE8FD", "Views of single folders", "OddExplorer remembers how you look at each folder.", Press("Forget", ForgetViews));

        Section(page, "Opening");
        Card(page, "\uE737", "Open the tabs of last time", "Otherwise it starts with your drives and folders.", Switch(explorer.KeepTabs, on => explorer.KeepTabs = on));
        if (Shell.DefaultForFolders.IsPossible)
            Card(page, "\uE8A7", "Open folders of other programs", OperatingSystem.IsWindows() ? "Folders that you or other programs open come here, and not to Windows Explorer. Turned off, everything is as it was." : "Folders that you or other programs open come here. Turned off, everything is as it was.", DefaultSwitch());

        Section(page, "Safety");
        Card(page, "\uE73E", "Check copies", "Reads every copy back and compares it. It takes longer. When something moves to another drive, this is always done.", Switch(explorer.CheckCopies, on => explorer.CheckCopies = on));
        Card(page, "\uE74D", "Ask before deleting", OperatingSystem.IsWindows() ? "Without asking, what you delete goes to the Recycle Bin, and Undo brings it back." : "Without asking, what you delete goes to the Trash, and Undo brings it back.", Switch(explorer.AskBeforeDelete, on => explorer.AskBeforeDelete = on));

        Wpf.Ui.Controls.ToggleSwitch Seen(bool isOn, Action<bool> set) => Switch(isOn, on => { set(on); _space?.Changed(); });
    }

    private void ForgetViews()
    {
        if (ThemedConfirmDialog.Confirm(this, "Forget the views?", "Every folder is shown in the usual way again. Your files stay as they are.", "Forget", "Cancel"))
            _space?.Memory.Forget();
    }

    private Wpf.Ui.Controls.ToggleSwitch DefaultSwitch()
    {
        var toggle = Toggles.New(!Installation.IsDevelopmentCopy && Shell.DefaultForFolders.IsOn);
        toggle.IsEnabled = !Installation.IsDevelopmentCopy;
        RoutedEventHandler happened = (_, _) =>
        {
            bool wanted = toggle.IsChecked == true;
            if (wanted == Shell.DefaultForFolders.IsOn)
                return;
            if (wanted)
                Shell.DefaultForFolders.TurnOn(Installation.Program);
            else
                Shell.DefaultForFolders.TurnOff();
            if (toggle.IsChecked != Shell.DefaultForFolders.IsOn)
                toggle.IsChecked = Shell.DefaultForFolders.IsOn;
        };
        toggle.Checked += happened;
        toggle.Unchecked += happened;
        return toggle;
    }

    private Border _keysCard = null!;
    private static string KeysAbout => "Opens and closes the search from everywhere.";

    /// <summary>Another program can have the shortcut already.</summary>
    internal void ShowHotkeyProblem(bool isTaken)
    {
        About(_keysCard).Text = Words.T(isTaken ? "Another program has this shortcut. Choose a different one." : KeysAbout);
        About(_keysCard).SetResourceReference(TextBlock.ForegroundProperty, isTaken ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    private void ForgetOpened()
    {
        if (ThemedConfirmDialog.Confirm(this, "Forget what you opened?", "The order of the results starts over. Your files stay as they are.", "Forget", "Cancel"))
            _finder.Engine.ForgetOpened();
    }

    // Folders

    private void BuildFolders(StackPanel page)
    {
        Section(page, "Found files");
        _indexCard = Card(page, "\uE721", "Files and folders", " ", Press("Look again", () => _finder.Engine.Rescan(full: true)));

        Section(page, "Where to search");
        page.Children.Add(_searched);
        Card(page, "\uE710", "Add a folder", "Another folder or drive, also one on the network.", Press("Browse", () => AddFolder(Settings.Folders)));

        Section(page, "Leave out");
        page.Children.Add(_leftOut);
        Card(page, "\uE738", "Leave out a folder", "Nothing in it is found.", Press("Browse", () => AddFolder(Settings.LeftOut)));
        ShowFolders();
    }

    private void ShowFolders()
    {
        _searched.Children.Clear();
        if (Settings.Folders.Count == 0)
            _allDrives = Card(_searched, "\uE8B7", OperatingSystem.IsWindows() ? "All drives in this computer" : "Your own folder and the apps", string.Join(", ", EngineDefaults.Roots()));
        else
            FillFolders(_searched, Settings.Folders);
        _leftOut.Children.Clear();
        FillFolders(_leftOut, Settings.LeftOut);
        _inside.Children.Clear();
        FillFolders(_inside, Settings.ContentFolders);
        // The other systems draw cards that follow each other as one, and an empty list between them is a gap.
        foreach (var list in (StackPanel[])[_leftOut, _inside])
            list.Visibility = list.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FillFolders(StackPanel list, List<string> folders)
    {
        foreach (string folder in folders)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
            var remove = Press("Remove", () =>
            {
                folders.Remove(folder);
                FoldersChanged();
            });
            AutomationProperties.SetName(remove, Words.T("Remove {0}", folder));
            var card = Card(list, "\uE8B7", name.Length > 0 ? name : folder, folder, remove);
            LocalizationService.SetSkipContentLocalization(TitleOf(card), true);
            LocalizationService.SetSkipContentLocalization(About(card), true);
            LocalizationService.SetIsLeftToRight(About(card), true);
        }
    }

    private void AddFolder(List<string> folders)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Words.T("Choose a folder") };
        if (dialog.ShowDialog(this) != true || string.IsNullOrEmpty(dialog.FolderName))
            return;
        if (!folders.Any(folder => Finder.Same(folder, dialog.FolderName)))
            folders.Add(dialog.FolderName);
        FoldersChanged();
    }

    private void FoldersChanged()
    {
        Save();
        _finder.Apply();
        ShowFolders();
        ShowContentStatus();
    }

    private void ShowEngineStatus(EngineStatus status)
    {
        if (_isClosed)
            return;
        string text = status.State switch
        {
            EngineState.Loading => Words.T("Getting ready"),
            EngineState.Scanning => Words.T("Reading your files for the first time: {0} so far", Words.Number(Math.Max(status.ScannedEntries, status.Files + status.Folders))),
            _ => Words.T("{0} files in {1} folders. New ones are added by themselves.", Words.Number(status.Files), Words.Number(status.Folders)),
        };
        if (status.UnreadableFolders > 0 && status.State == EngineState.Ready)
            text += " " + Words.T(status.UnreadableFolders == 1 ? "{0} folder can't be read without more rights." : "{0} folders can't be read without more rights.", Words.Number(status.UnreadableFolders));
        if (status.WatchLimitFix is { Length: > 0 } fix)
            text += "\n" + Words.T("Linux watches only {0} folders at a time, so changes in the others show up later. This line raises the limit: {1}", Words.Number(status.WatchLimit), fix);
        else if (status.Warnings.Count > 0)
            text += "\n" + string.Join("\n", status.Warnings.Take(3));
        About(_indexCard).Text = text;
    }

    // Inside files

    private void BuildInside(StackPanel page)
    {
        Section(page, "Words inside files");
        _contentCard = Card(page, "\uE8D2", "Search inside files", " ");
        page.Children.Add(_inside);
        Card(page, "\uE710", "Add a folder", "Documents, PDF files, code and other texts in it are read, on this computer only.", Press("Browse", () => AddFolder(Settings.ContentFolders)));

        Section(page, "Pictures");
        bool possible = PictureReader.IsPossible;
        var toggle = Switch(Settings.ReadPictures && possible, on => { Settings.ReadPictures = on; _finder.Engine.Rescan(); });
        toggle.IsEnabled = possible;
        Card(page, "\uE91B", "Words in pictures", possible ? "Also reads photos and screenshots in these folders. The first time takes a while."
            : OperatingSystem.IsLinux() ? "Needs Tesseract. Install the package tesseract-ocr with the software manager of your system, then start OddExplorer again."
            : "This computer has no text recognition for your language.", toggle);
        ShowFolders();
    }

    private void ShowContentStatus()
    {
        if (_isClosed || _contentCard is null)
            return;
        var status = _finder.Engine.ContentStatus;
        string size = Words.Size(status.DatabaseBytes);
        About(_contentCard).Text = Settings.ContentFolders.Count == 0 ? Words.T("Off. Add a folder to find files by what is written in them.")
            : status.Pending > 0 ? Words.T("{0} files read, {1} to go. It waits while you work.", Words.Number(status.Indexed), Words.Number(status.Pending))
            : Words.T("{0} files read. What was found takes {1}.", Words.Number(status.Indexed), size);
    }

    // About

    private void BuildAbout(StackPanel page)
    {
        Section(page, "Version");
        _check = Press("Check now", () => CheckForUpdates(byHand: true));
        _install = Press("Update", InstallUpdate);
        _install.Visibility = Visibility.Collapsed;
        _versionCard = Card(page, "\uE9D5", "OddExplorer", " ", _check, _install);
        AutomationProperties.SetLiveSetting(About(_versionCard), AutomationLiveSetting.Polite);
        page.Children.Add(_downloaded);
        Card(page, "\uE895", "Look for updates", "Asks GitHub once a day whether there is a newer version. Nothing about you is sent.", Switch(Settings.AutoCheckForUpdates, on => Settings.AutoCheckForUpdates = on));
        Card(page, "\uE789", "What's new", "Shows what changed after an update.", Press("Show", () => NewsRequested?.Invoke()), Switch(Settings.ShowNewsAfterUpdate, on => Settings.ShowNewsAfterUpdate = on));

        if (Installation.CanHaveCommand)
        {
            Section(page, "Terminal");
            Card(page, "\uE943", "oddex", "Finds files on the command line, like the search does. Try oddex --help in a new terminal.", CommandSwitch());
        }

        Section(page, "Your data");
        Card(page, "\uE72E", "The list of your files", "Stays on this computer, and only your account can read it.", Press("Show", () => Try(() => FileActions.ShowInFolder(AppStoragePaths.IndexDirectory))));
        Card(page, "\uE7BA", "Write a log", "Notes problems in a file, for a bug report. Names of files are left out.",
            Press("Open", () => Try(() => { Directory.CreateDirectory(AppStoragePaths.LogDirectory); FileActions.Open(AppStoragePaths.LogDirectory); })),
            Switch(Settings.WriteDiagnosticLogs, on => { Settings.WriteDiagnosticLogs = on; AppDiagnostics.Enabled = on; }));

        Section(page, "More");
        Card(page, "\uE946", "Website", "How to search, and what is on this computer only.", Press("Open", () => OpenAddress(Website)));
        Card(page, "\uE943", "Source code", "OddExplorer is free, and anyone can read how it works.", Press("Open", () => OpenAddress(Repository)));
        Card(page, "\uE8F4", "Report a problem", "Opens the list of problems on GitHub.", Press("Open", () => OpenAddress(Repository + "/issues")));
        ShowVersion();
    }

    private Wpf.Ui.Controls.ToggleSwitch CommandSwitch()
    {
        var toggle = Toggles.New(Installation.HasCommand);
        RoutedEventHandler happened = (_, _) =>
        {
            Try(() => Installation.SetCommand(toggle.IsChecked == true));
            if (toggle.IsChecked != Installation.HasCommand)
                toggle.IsChecked = Installation.HasCommand;
        };
        toggle.Checked += happened;
        toggle.Unchecked += happened;
        return toggle;
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            AppDiagnostics.LogError("settings.action", ex);
        }
    }

    private void ShowVersion(string? problem = null)
    {
        string version = Words.T("Version {0}", UpdateService.GetCurrentVersionLabel().TrimStart('v'));
        About(_versionCard).Text = problem is not null ? $"{version} · {problem}"
            : _news is null ? version
            : _news.IsUpdateAvailable ? $"{version} · {_news.StatusMessage}" : $"{version} · {Words.T("Up to date")}";
        bool newer = _news?.IsUpdateAvailable == true;
        _install.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
        _check.Visibility = newer ? Visibility.Collapsed : Visibility.Visible;
        _install.Content = Words.T(Updater.CanInstall ? "Update" : "Open download page");
    }

    private async void CheckForUpdates(bool byHand)
    {
        if (_checks || !byHand && (!Settings.AutoCheckForUpdates || Installation.IsDevelopmentCopy))
            return;
        _checks = true;
        _check.IsEnabled = false;
        _check.Content = Words.T("Checking...");
        string? problem = null;
        try
        {
            _news = await UpdateService.CheckForUpdatesAsync(forceRefresh: byHand);
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogWarning("update.check", ex.Message);
            problem = byHand ? Words.T("Could not ask GitHub: {0}", ex.Message) : null;
        }

        _checks = false;
        if (_isClosed)
            return;
        _check.IsEnabled = true;
        _check.Content = Words.T("Check now");
        ShowVersion(problem);
    }

    private async void InstallUpdate()
    {
        if (_download is { } running)
        {
            running.Cancel();
            return;
        }

        if (!Updater.CanInstall)
        {
            OpenAddress(Repository + "/releases/latest");
            return;
        }

        using var download = _download = new CancellationTokenSource();
        _install.Content = Words.T("Cancel");
        _downloaded.Value = 0;
        _downloaded.Visibility = Visibility.Visible;
        string? problem = null;
        try
        {
            About(_versionCard).Text = Words.T("Downloading the update. OddExplorer then closes and opens again.");
            await Updater.InstallAsync(percent => Dispatcher.BeginInvoke(() => _downloaded.Value = percent), () => MayLeave?.Invoke() != false, () => LeaveRequested?.Invoke(), download.Token);
        }
        catch (OperationCanceledException) when (_isClosed || download.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppDiagnostics.LogError("update.install", ex);
            problem = Words.T("The update did not work: {0}", ex is OperationCanceledException or TimeoutException ? Words.T("the download stopped") : ex.Message);
        }

        _download = null;
        if (_isClosed)
            return;
        _downloaded.Visibility = Visibility.Collapsed;
        ShowVersion(problem);
    }
}
