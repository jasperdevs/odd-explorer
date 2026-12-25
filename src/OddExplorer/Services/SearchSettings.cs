using System.IO;

namespace OddSnap.Models;

/// <summary>What Enter does with the chosen file.</summary>
public enum ResultAction
{
    Open,
    ShowInFolder,
}

/// <summary>The part of the settings that is about searching.</summary>
public sealed partial class AppSettings
{
    /// <summary>The windows with folders. How single folders look is in a file of its own.</summary>
    public OddExplorer.Explorer.ExplorerSettings Explorer { get; set; } = new();

    /// <summary>Win+Shift+F, Super+Shift+F, and Control+Shift+F on a Mac: F as in find, and free on all three.</summary>
    public const uint DefaultHotkeyModifiers = 0x0008 | 0x0004, DefaultHotkeyKey = 'F';

    public uint HotkeyModifiers { get; set; } = DefaultHotkeyModifiers;
    public uint HotkeyKey { get; set; } = DefaultHotkeyKey;

    public bool HasSetUp { get; set; }
    public bool StartWithSystem { get; set; } = true;
    public bool AutoCheckForUpdates { get; set; } = true;

    /// <summary>The folders and drives whose names are searched. Empty stands for all drives in this computer.</summary>
    public List<string> Folders { get; set; } = [];

    /// <summary>Folders that are left out, with everything in them.</summary>
    public List<string> LeftOut { get; set; } = [];

    /// <summary>Folders in which the words inside files are searched as well. Nobody's files are read before they choose some.</summary>
    public List<string> ContentFolders { get; set; } = [];

    /// <summary>Also the words in pictures, in the folders above.</summary>
    public bool ReadPictures { get; set; }

    /// <summary>Windows only: reads the file table of the drives, which needs permission from Windows each time.</summary>
    public bool UseFileTable { get; set; }

    public bool ShowPreview { get; set; } = true;
    public bool ShowHidden { get; set; }

    /// <summary>Puts files that were opened from here often or lately first.</summary>
    public bool LearnFromOpened { get; set; } = true;

    /// <summary>The search stays open when another window is clicked.</summary>
    public bool StayOpen { get; set; }

    /// <summary>The search comes back with the last words in it, all selected.</summary>
    public bool KeepQuery { get; set; } = true;

    public ResultAction EnterAction { get; set; } = ResultAction.Open;

    /// <summary>Makes sense of a file that someone, or a crash, has changed.</summary>
    internal void Repair()
    {
        UiScale = NormalizeUiScale(UiScale);
        Folders = Clean(Folders);
        LeftOut = Clean(LeftOut);
        ContentFolders = Clean(ContentFolders);
        if (!Enum.IsDefined(EnterAction))
            EnterAction = ResultAction.Open;

        static List<string> Clean(List<string>? folders) => (folders ?? []).Where(folder => !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder)).Distinct().ToList();
    }
}
