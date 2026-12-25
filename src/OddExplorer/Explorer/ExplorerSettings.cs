namespace OddExplorer.Explorer;

/// <summary>What someone chose for the explorer, apart from how single folders look.</summary>
public sealed class ExplorerSettings
{
    public bool ShowHidden { get; set; }
    public bool ShowExtensions { get; set; } = true;
    public bool FoldersFirst { get; set; } = !OperatingSystem.IsMacOS();
    public bool ShowSidebar { get; set; } = true;
    public int SidebarWidth { get; set; } = 220;

    /// <summary>The folder that is open is always shown among the folders of the sidebar.</summary>
    public bool TreeFollows { get; set; }
    public bool ShowPreview { get; set; }
    public int PreviewWidth { get; set; } = 280;

    /// <summary>Opens with the tabs of last time, not only with the own folder.</summary>
    public bool KeepTabs { get; set; } = true;
    public bool AskBeforeDelete { get; set; }
    public bool CheckCopies { get; set; } = true;
    public bool ShowFolderSizes { get; set; } = true;
    public bool SmallRows { get; set; }
    public bool ShowCheckBoxes { get; set; }
    public bool OpenWithOneClick { get; set; }

    /// <summary>A double click beside the files goes to the folder above.</summary>
    public bool UpWithDoubleClick { get; set; }

    /// <summary>How a folder looks that nobody changed.</summary>
    public ViewSettings Standard { get; set; } = new();

    /// <summary>Folders someone put into the sidebar, in their order. null: nobody changed it yet.</summary>
    public List<string>? Favorites { get; set; }
    public List<SavedTab> Tabs { get; set; } = [];
    public int CurrentTab { get; set; }
    public double Width { get; set; } = 1160;
    public double Height { get; set; } = 720;
    /// <summary>Where its corner was, in pixels of all screens together. null: it was not opened yet.</summary>
    public int? Left { get; set; }
    public int? Top { get; set; }
    public bool IsMaximized { get; set; }
}

/// <summary>A tab to open again: one folder, or two beside each other.</summary>
public sealed record SavedTab(string Left, string? Right = null);
