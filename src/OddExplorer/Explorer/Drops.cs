using System.Windows;
using DragDropEffects = System.Windows.DragDropEffects;

namespace OddExplorer.Explorer;

/// <summary>
/// What is answered to the program that files are dragged from. Some only let them be copied. And who hears "moved" deletes
/// its originals: OddExplorer moves files itself, a little later and with undo, so nobody else is ever told to.
/// </summary>
internal static class Drops
{
    /// <param name="allowed">What the program they come from lets happen.</param>
    /// <param name="ours">They are dragged from a window of OddExplorer.</param>
    /// <returns>What really happens then, or null when that program does not let it happen.</returns>
    public static DropWish? Possible(DropWish wish, DragDropEffects allowed, bool ours)
    {
        if (ours)
            return wish;
        bool copies = (allowed & DragDropEffects.Copy) != 0;
        return wish switch
        {
            DropWish.Move or DropWish.Ask when (allowed & DragDropEffects.Move) == 0 => copies ? DropWish.Copy : null,
            DropWish.Copy when !copies => null,
            DropWish.Link when (allowed & DragDropEffects.Link) == 0 => copies ? DropWish.Copy : null,
            _ => wish
        };
    }

    /// <summary>The sign beside the mouse while something is held over a place.</summary>
    public static DragDropEffects Shown(DropWish? wish, DragDropEffects allowed)
    {
        if (wish is null)
            return DragDropEffects.None;
        var effect = wish switch { DropWish.Move => DragDropEffects.Move, DropWish.Link => DragDropEffects.Link, _ => DragDropEffects.Copy };
        return (effect & allowed) != 0 ? effect : allowed & DragDropEffects.Copy;
    }

    /// <summary>The answer after they were let go. Never "moved".</summary>
    public static DragDropEffects Answered(DropWish? wish, DragDropEffects allowed)
    {
        ItemsView.WasTaken |= wish is not null;
        return Shown(wish is DropWish.Move or DropWish.Ask ? DropWish.Copy : wish, allowed) & ~DragDropEffects.Move;
    }
}
