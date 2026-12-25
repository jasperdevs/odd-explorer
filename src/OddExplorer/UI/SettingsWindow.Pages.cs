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
        PageTitleText.Text = Pages.First(page => page.Tab.IsChecked == true).Tab.Content as string ?? "";
        ShowEngineStatus(_finder.Engine.Status);
        ShowContentStatus();
    }

    private void BuildGeneral(StackPanel page)
    {
        Section(page, "Startup");
        Card(page, "\uE7E8", "Start with the computer", Words.OnWindows ? "Starts OddExplorer quietly when you sign in to Windows." : "Starts OddExplorer quietly when you sign in.",
            Switch(Settings.StartWithSystem, on => Settings.StartWithSystem = on));

        Section(page, "Appearance");
        if (LocalizationService.Languages.Count(language => LocalizationService.HasInterfaceTranslations(language.Code)) > 1)
            Card(page, "\uF2B7", "Language", "", Choice(
                LocalizationService.Languages.Where(language => LocalizationService.HasInterfaceTranslations(language.Code)).Select(language => (language.Code, language.NativeName)).Prepend((LocalizationService.AutoLanguageCode, "As the system")),
                Settings.InterfaceLanguage, code => { Settings.InterfaceLanguage = code; LocalizationService.ApplyCurrentCulture(code); }));
        Card(page, "\uE7B3", "Light or dark", "Always the same as the rest of your computer.");
        Card(page, "\uE740", "Size", "Makes the windows of OddExplorer bigger or smaller.",
            Choice(new[] { 0.8, 0.9, 1, 1.1, 1.2, 1.3, 1.4 }.Select(scale => (scale, $"{scale * 100:0}%")), Settings.UiScale, scale => { Settings.UiScale = scale; UiScale.Set(scale); }));
        Card(page, "\uE7AD", "Animations", "Windows and lists move and fade.", Switch(!Settings.DisableAnimations, on => { Settings.DisableAnimations = !on; Motion.Disabled = !on; }));

        Section(page, "The search window");
        var keys = Keys = new HotkeyBox(Settings);
        keys.Chosen += (modifiers, key) =>
        {
            (Settings.HotkeyModifiers, Settings.HotkeyKey) = (modifiers, key);
            Save();
            HotkeyChanged?.Invoke();
        };
        _keysCard = Card(page, "\uE765", "Shortcut", KeysAbout, keys);
        Card(page, "\uE8A7", "Enter", "What Enter does with the selected file. Ctrl+Enter does the other of the two.".Replace("Ctrl+Enter", HotkeyFormatter.Shown("Ctrl+Enter")),
            Choice([(ResultAction.Open, "Opens it"), (ResultAction.ShowInFolder, "Shows it in its folder")], Settings.EnterAction, value => Settings.EnterAction = value));
        Card(page, "\uE8A1", "Preview", "Shows what is in the selected file.", Switch(Settings.ShowPreview, on => Settings.ShowPreview = on));
        Card(page, "\uE81C", "Keep the last search", "It is there again next time, and typing replaces it.", Switch(Settings.KeepQuery, on => Settings.KeepQuery = on));
        Card(page, "\uE718", "Stay open", "Keeps the search on the screen when you click somewhere else.", Switch(Settings.StayOpen, on => Settings.StayOpen = on));
        Card(page, "\uE734", "Learn what you open", $"Files you open from here often or lately come first. Only {Words.Here} knows.", Switch(Settings.LearnFromOpened, on => Settings.LearnFromOpened = on));
        Card(page, "\uE777", "What it has learned", "Starts over with the order of the results.", Press("Forget", ForgetOpened));

        Section(page, "Back up and reset");
        _backupCard = Card(page, "\uE8C8", "Back up settings", BackupAbout, Press("Export", ExportSettings));
        _restoreCard = Card(page, "\uE896", "Restore settings", RestoreAbout, Press("Import", ImportSettings));
        Card(page, "\uE777", "Reset settings", "Every setting is as it was at the start. Your files, tabs, and favorites stay.", Dangerous(Press("Reset", ResetSettings)));
    }

    private Border _backupCard = null!, _restoreCard = null!;
    private const string BackupAbout = "Saves your settings in a file, for another computer.", RestoreAbout = "Uses the settings from such a file.";

    private void ExportSettings()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "oddexplorer-settings.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            _service.Export(dialog.FileName);
            Tell(_backupCard, Words.T("Saved as {0}", System.IO.Path.GetFileName(dialog.FileName)), isProblem: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppDiagnostics.LogError("settings.export", ex);
            Tell(_backupCard, Words.T("The file could not be written: {0}", ex.Message), isProblem: true);
        }
    }

    private void ImportSettings()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            if (_service.Import(dialog.FileName))
                Replaced?.Invoke();
            else
                Tell(_restoreCard, Words.T("This file has no settings of OddExplorer. Nothing was changed."), isProblem: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppDiagnostics.LogError("settings.import", ex);
            Tell(_restoreCard, Words.T("The file could not be read: {0}", ex.Message), isProblem: true);
        }
    }

    private void ResetSettings()
    {
        if (!ThemedConfirmDialog.Confirm(this, "Reset all settings?", "Every setting is as it was at the start. Your files, tabs, and favorites stay.", "Reset", "Cancel"))
            return;
        _service.Reset();
        Replaced?.Invoke();
    }

    private static void Tell(Border card, string sentence, bool isProblem)
    {
        About(card).Text = sentence;
        About(card).SetResourceReference(TextBlock.ForegroundProperty, isProblem ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
    }

    // Folders

    private void BuildExplorer(StackPanel page)
    {
        var explorer = Settings.Explorer;
        Section(page, "What is shown");
        Card(page, "\uE890", "Hidden files", OperatingSystem.IsWindows() ? "Files that Windows and apps keep out of sight." : "Files whose names start with a dot, and others that apps keep out of sight.", Seen(explorer.ShowHidden, on => explorer.ShowHidden = on));
        Card(page, "\uE8AC", "File extensions", "Shows .jpg, .pdf, and so on.", Seen(explorer.ShowExtensions, on => explorer.ShowExtensions = on));
        Card(page, "\uE8B7", "Folders first", "Folders stand above the files, however they are sorted.", Seen(explorer.FoldersFirst, on => explorer.FoldersFirst = on));
        Card(page, "\uE9D2", "Sizes of folders", "Shows how much is in each folder. They come from the list of your files, so nothing has to be counted.", Seen(explorer.ShowFolderSizes, on => explorer.ShowFolderSizes = on));
        Card(page, "\uE71D", "Small rows", "More files fit on the screen.", Seen(explorer.SmallRows, on => explorer.SmallRows = on));
        Card(page, "\uE73E", "Check boxes", "A small box on each file, to choose several without a key.", Seen(explorer.ShowCheckBoxes, on => explorer.ShowCheckBoxes = on));
        Card(page, "\uF168", "The tree follows the open folder", "Shows the folder you are in among the folders on the left, and opens those on the way to it.", Seen(explorer.TreeFollows, on => explorer.TreeFollows = on));
        Card(page, "\uE8FD", "Views of single folders", "OddExplorer remembers how you look at each folder.", Press("Forget", ForgetViews));

        Section(page, "Opening");
        Card(page, "\uE737", "Open the tabs of last time", "Otherwise it starts with your drives and folders.", Switch(explorer.KeepTabs, on => explorer.KeepTabs = on));
        Card(page, "\uE8B0", "Open with one click", "Otherwise one click selects and two open.", Seen(explorer.OpenWithOneClick, on => explorer.OpenWithOneClick = on));
        Card(page, "\uE74A", "Go up with a double click", "Two clicks beside the files go to the folder above.", Seen(explorer.UpWithDoubleClick, on => explorer.UpWithDoubleClick = on));
        if (Shell.DefaultForFolders.IsPossible)
            Card(page, "\uE8A7", "Open folders of other apps", Installation.IsDevelopmentCopy ? "This works once OddExplorer is installed." : OperatingSystem.IsWindows() ? "Folders that you or other apps open come here, and not to File Explorer. Win+E too. Turned off, everything is as it was." : "Folders that you or other apps open come here. Turned off, everything is as it was.", DefaultSwitch());

        Section(page, "Safety");
        Card(page, "\uE73E", "Check copies", "Reads copies on another drive back and compares them. When something moves there, this is always done.", Switch(explorer.CheckCopies, on => explorer.CheckCopies = on));
        Card(page, "\uE74D", "Ask before deleting", Words.OnWindows ? "Without asking, what you delete goes to the Recycle Bin, and Undo brings it back." : "Without asking, what you delete goes to the Trash, and Undo brings it back.", Switch(explorer.AskBeforeDelete, on => explorer.AskBeforeDelete = on));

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
    internal HotkeyBox Keys { get; private set; } = null!;
    private static string KeysAbout => "Opens and closes the search from everywhere.";

    /// <summary>Another program can have the shortcut already.</summary>
    internal void ShowHotkey(HotkeyState state)
    {
        About(_keysCard).Text = Words.T(state switch
        {
            HotkeyState.Taken => "Another app or the system has this shortcut. Choose a different one.",
            HotkeyState.LeftAlone => "This copy is only being tried out and leaves the shortcut to the installed one.",
            _ => KeysAbout
        });
        About(_keysCard).SetResourceReference(TextBlock.ForegroundProperty, state == HotkeyState.Taken ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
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
        Card(page, "\uE710", "Add a folder", "Another folder or drive, also one on the network.", Press("Browse", () => AddFolder(Settings.Folders, EngineDefaults.Roots())));

        Section(page, "Leave out");
        page.Children.Add(_leftOut);
        Card(page, "\uE738", "Leave out a folder", "The search does not show what is in it.", Press("Browse", () => AddFolder(Settings.LeftOut)));
        ShowFolders();
    }

    private void ShowFolders()
    {
        _searched.Children.Clear();
        if (Settings.Folders.Count == 0)
            _allDrives = Card(_searched, "\uE8B7", OperatingSystem.IsWindows() ? $"All drives in {Words.Here}" : "Your own folder and the apps", string.Join(", ", EngineDefaults.Roots()));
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

    /// <param name="usual">What an empty list stands for. It stays, and the new folder comes to it.</param>
    private void AddFolder(List<string> folders, IReadOnlyList<string>? usual = null)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = Words.T("Choose a folder") };
        if (dialog.ShowDialog(this) != true || string.IsNullOrEmpty(dialog.FolderName))
            return;
        Add(folders, dialog.FolderName, usual);
        FoldersChanged();
    }

    internal static void Add(List<string> folders, string folder, IReadOnlyList<string>? usual)
    {
        if (folders.Count == 0 && usual is not null)
            folders.AddRange(usual);
        if (!folders.Any(one => Finder.Same(one, folder)))
            folders.Add(folder);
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
        Card(page, "\uE710", "Add a folder", $"Documents, PDF files, code, and other texts in it are read, on {Words.Here} only.", Press("Browse", () => AddFolder(Settings.ContentFolders)));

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
        Section(page, "Updates");
        _check = Press("Check now", () => CheckForUpdates(byHand: true));
        _install = Press("Update", InstallUpdate);
        _install.Visibility = Visibility.Collapsed;
        _versionCard = Card(page, "\uE9D5", "OddExplorer", " ", _check, _install);
        AutomationProperties.SetLiveSetting(About(_versionCard), AutomationLiveSetting.Polite);
        page.Children.Add(_downloaded);
        Card(page, "\uE895", "Look for updates", "Asks GitHub once a day whether there is a newer version. Nothing about you is sent.", Switch(Settings.AutoCheckForUpdates, on => Settings.AutoCheckForUpdates = on));
        Card(page, "\uE789", "Tell what's new", "Shows once after an update what changed.", Switch(Settings.ShowNewsAfterUpdate, on => Settings.ShowNewsAfterUpdate = on));

        Section(page, "Help");
        Link(page, "\uE789", "What's new", "What changed in this version.", () => NewsRequested?.Invoke());
        Link(page, "\uE946", "Website", $"How to search, and what stays on {Words.Here}.", () => OpenAddress(Website));
        Card(page, "\uE9F9", "Write a log", "Notes problems in a file, for a bug report. Names of files are left out.", Switch(Settings.WriteDiagnosticLogs, on => { Settings.WriteDiagnosticLogs = on; AppDiagnostics.Enabled = on; }));
        Link(page, "\uE8B7", "Folder with the log", $"The files stay on {Words.Here}.", () => Try(() => { Directory.CreateDirectory(AppStoragePaths.LogDirectory); FileActions.Open(AppStoragePaths.LogDirectory); }));
        Link(page, "\uE72E", "The list of your files", $"Stays on {Words.Here}, and only your account can read it.", () => Try(() => FileActions.ShowInFolder(AppStoragePaths.IndexDirectory)));

        if (Installation.CanHaveCommand)
        {
            Section(page, "Terminal");
            Card(page, "\uE943", "Use in the terminal", "Type oddexplorer in any new terminal.", CommandSwitch());
        }

        Section(page, "Links");
        Link(page, Sign([(null, GitHubShape)], 16), "GitHub", "The source code. Report a bug here.", () => OpenAddress(Repository));
        Link(page, Sign([(null, DiscordShape)], 24), "Discord", "Ask a question or talk to others.", () => OpenAddress(Discord));

        Section(page, "Support");
        Link(page, Sign(KofiShape, 16), "Ko-fi", "Buy the maker a coffee.", () => OpenAddress("https://ko-fi.com/T6T71X9ZAM"));
        Link(page, Sign(PayPalShape, 16), "PayPal", "Send a one-time donation.", () => OpenAddress("https://www.paypal.com/paypalme/9KGFX"));

        Section(page, "Uninstall");
        var uninstall = Dangerous(Press("Uninstall", () => UninstallRequested?.Invoke()));
        uninstall.IsEnabled = !Installation.IsDevelopmentCopy;
        if (AppStoragePaths.IsPortable)
        {
            _leaveCard = Card(page, "\uE74D", "Leave this PC", "Stops starting with the computer and opening folders of other apps. After that, delete the folder of this copy, and nothing is left.", Press("Leave", LeaveComputer));
        }
        else
        {
            Card(page, "\uE74D", "Uninstall OddExplorer", "Removes the app, its settings, and the list of your files. Your files stay.", uninstall);
        }

        _logo = new System.Windows.Controls.Image { Width = 28, Height = 24, Source = AppLogo.Picture };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(_logo, System.Windows.Media.BitmapScalingMode.HighQuality);
        var last = Card(page, _logo, "OddExplorer " + UpdateService.GetCurrentVersionLabel(), "Free and open source file explorer");
        last.Margin = new Thickness(0, 20, 0, 4);
        ShowVersion();
    }

    private Border _leaveCard = null!;

    /// <summary>A portable copy has no uninstaller. What it wrote into the system goes, so that its folder can be deleted.</summary>
    private void LeaveComputer()
    {
        try
        {
            // Only what leads to this copy: an installed one beside it keeps its own.
            Installation.SetStartsWithSystem(false);
            Installation.SetCommand(false);
            if (Shell.DefaultForFolders.LeadsTo(Installation.Program))
                Shell.DefaultForFolders.TurnOff();
            Settings.StartWithSystem = false;
            _service.Save();
            Replaced?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppDiagnostics.LogError("settings.leave", ex);
            Tell(_leaveCard, ex.Message, isProblem: true);
        }
    }

    internal const string Discord = "https://discord.gg/SbqR2C2wBC";
    private System.Windows.Controls.Image _logo = null!;

    private const string GitHubShape = "M5,0h6v1h-6zM3,1h10v1h-10zM2,2h12v1h-12zM1,3h2v1h-2zM5,3h6v1h-6zM13,3h2v1h-2zM1,4h2v1h-2zM6,4h4v1h-4zM13,4h2v1h-2zM0,5h3v1h-3zM13,5h3v1h-3zM0,6h2v1h-2zM14,6h2v1h-2zM0,7h2v1h-2zM14,7h2v1h-2zM0,8h2v1h-2zM14,8h2v1h-2zM0,9h2v1h-2zM14,9h2v1h-2zM0,10h3v1h-3zM13,10h3v1h-3zM1,11h4v1h-4zM11,11h4v1h-4zM1,12h1v1h-1zM3,12h3v1h-3zM10,12h5v1h-5zM2,13h1v1h-1zM10,13h4v1h-4zM3,14h3v1h-3zM10,14h3v1h-3zM5,15h1v1h-1zM10,15h1v1h-1z";
    private const string DiscordShape = "M20.317,4.37A19.79,19.79 0 0 0 15.432,2.855A0.074,0.074 0 0 0 15.353,2.892C15.142,3.267 14.909,3.757 14.745,4.141C12.9,3.865 11.065,3.865 9.258,4.141C9.095,3.748 8.852,3.267 8.641,2.892A0.077,0.077 0 0 0 8.562,2.855A19.74,19.74 0 0 0 3.677,4.37A0.07,0.07 0 0 0 3.645,4.398C0.533,9.046 -0.319,13.58 0.099,18.058A0.082,0.082 0 0 0 0.13,18.114C2.183,19.622 4.172,20.537 6.123,21.143A0.078,0.078 0 0 0 6.208,21.116C6.669,20.485 7.081,19.821 7.434,19.122A0.076,0.076 0 0 0 7.392,19.016C6.739,18.768 6.118,18.466 5.52,18.123A0.077,0.077 0 0 1 5.512,17.996C5.638,17.901 5.764,17.803 5.884,17.704A0.074,0.074 0 0 1 5.962,17.694C9.89,19.487 14.142,19.487 18.023,17.694A0.074,0.074 0 0 1 18.102,17.703C18.222,17.802 18.348,17.901 18.474,17.996A0.077,0.077 0 0 1 18.468,18.123A12.3,12.3 0 0 1 16.595,19.015A0.077,0.077 0 0 0 16.554,19.121C16.914,19.819 17.326,20.484 17.779,21.115A0.076,0.076 0 0 0 17.863,21.143C19.824,20.537 21.813,19.622 23.865,18.114A0.077,0.077 0 0 0 23.897,18.059C24.397,12.882 23.059,8.385 20.348,4.398A0.061,0.061 0 0 0 20.317,4.37ZM8.02,15.331C6.838,15.331 5.863,14.245 5.863,12.912C5.863,11.579 6.819,10.493 8.02,10.493C9.231,10.493 10.196,11.588 10.177,12.912C10.177,14.245 9.221,15.331 8.02,15.331ZM15.995,15.331C14.812,15.331 13.838,14.245 13.838,12.912C13.838,11.579 14.793,10.493 15.995,10.493C17.206,10.493 18.171,11.588 18.152,12.912C18.152,14.245 17.206,15.331 15.995,15.331Z";

    private static readonly (int?, string)[] KofiShape = [(null, "M0,3h12v1h-12zM0,4h1v1h-1zM11,4h4v1h-4zM0,5h1v1h-1zM11,5h1v1h-1zM14,5h2v1h-2zM0,6h1v1h-1zM11,6h1v1h-1zM15,6h1v1h-1zM0,7h1v1h-1zM11,7h1v1h-1zM15,7h1v1h-1zM0,8h1v1h-1zM11,8h1v1h-1zM14,8h2v1h-2zM0,9h1v1h-1zM11,9h4v1h-4zM0,10h1v1h-1zM11,10h1v1h-1zM0,11h1v1h-1zM11,11h1v1h-1zM0,12h2v1h-2zM10,12h2v1h-2zM1,13h10v1h-10z"), (0xFFFFFF, "M1,4h10v1h-10zM1,5h2v1h-2zM5,5h2v1h-2zM9,5h2v1h-2zM1,6h1v1h-1zM10,6h1v1h-1zM1,7h1v1h-1zM10,7h1v1h-1zM1,8h1v1h-1zM10,8h1v1h-1zM1,9h2v1h-2zM9,9h2v1h-2zM1,10h3v1h-3zM8,10h3v1h-3zM1,11h4v1h-4zM7,11h4v1h-4zM2,12h8v1h-8z"), (0xFF5A3C, "M3,5h2v1h-2zM7,5h2v1h-2zM2,6h8v1h-8zM2,7h8v1h-8zM2,8h8v1h-8zM3,9h6v1h-6zM4,10h4v1h-4zM5,11h2v1h-2z")];
    private static readonly (int?, string)[] PayPalShape = [(0x1F5FD0, "M3,1h8v1h-8zM3,2h10v1h-10zM3,3h11v1h-11zM2,4h12v1h-12zM2,5h12v1h-12zM2,6h12v1h-12zM2,7h11v1h-11zM1,8h11v1h-11zM1,9h9v1h-9zM1,10h4v1h-4zM1,11h4v1h-4zM1,12h3v1h-3zM1,13h3v1h-3z"), (0x45B8F5, "M14,4h1v1h-1zM14,5h2v1h-2zM14,6h2v1h-2zM13,7h3v1h-3zM12,8h4v1h-4zM10,9h5v1h-5zM5,10h10v1h-10zM5,11h8v1h-8zM4,12h5v1h-5zM4,13h4v1h-4zM4,14h4v1h-4zM4,15h3v1h-3z")];

    /// <summary>A sign that no icon font has. A part without a color has that of text.</summary>
    private static Viewbox Sign((int? Color, string Shape)[] parts, double size)
    {
        var canvas = new Canvas { Width = size, Height = size };
        foreach (var (color, shape) in parts)
        {
            var path = new System.Windows.Shapes.Path { Data = System.Windows.Media.Geometry.Parse(shape) };
            if (color is null)
                path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextFillColorPrimaryBrush");
            else
                path.Fill = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(color.Value >> 16), (byte)(color.Value >> 8), (byte)color.Value));
            canvas.Children.Add(path);
        }

        return new Viewbox { Width = 20, Height = 20, Child = canvas };
    }

    private static System.Windows.Controls.Button Dangerous(System.Windows.Controls.Button button)
    {
        button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "SystemFillColorCriticalBrush");
        return button;
    }

    private Wpf.Ui.Controls.ToggleSwitch CommandSwitch()
    {
        var toggle = Toggles.New(Installation.HasCommand);
        RoutedEventHandler happened = (_, _) =>
        {
            Try(() => Installation.SetCommand(toggle.IsChecked == true));
            if (toggle.IsChecked != Installation.HasCommand)
                toggle.IsChecked = Installation.HasCommand;
            else if (toggle.IsChecked == true)
                App.OfferTerminal(this);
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
