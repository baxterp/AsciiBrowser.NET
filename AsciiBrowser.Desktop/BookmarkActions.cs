using System.Windows;

namespace AsciiBrowser.Desktop;

/// <summary>The bookmark operations that ask the user something, shared by the bookmark bar and the manager window.</summary>
public static class BookmarkActions
{
    public static void AddBookmark(Window owner, BookmarkStore store, string name, string url, BookmarkNode? folder = null)
    {
        var dialog = new BookmarkDialog(store, null, false, name, url, folder) { Owner = owner };
        if (dialog.ShowDialog() == true)
            store.Add(BookmarkNode.Bookmark(dialog.ResultName, dialog.ResultUrl!), dialog.ResultFolder);
    }

    public static void AddFolder(Window owner, BookmarkStore store, BookmarkNode? folder = null)
    {
        var dialog = new BookmarkDialog(store, null, true, "New folder", null, folder) { Owner = owner };
        if (dialog.ShowDialog() == true)
            store.Add(BookmarkNode.Folder(dialog.ResultName), dialog.ResultFolder);
    }

    public static void Edit(Window owner, BookmarkStore store, BookmarkNode node)
    {
        var current = store.Folders().Select(f => f.Folder).FirstOrDefault(f => store.ListOf(f) == store.ParentList(node));
        var dialog = new BookmarkDialog(store, node, node.IsFolder, node.Name, node.Url, current) { Owner = owner };
        if (dialog.ShowDialog() != true) return;
        node.Name = dialog.ResultName;
        if (!node.IsFolder) node.Url = dialog.ResultUrl;
        if (store.ParentList(node) != store.ListOf(dialog.ResultFolder)) store.Move(node, dialog.ResultFolder);   // saves
        else store.Save();
    }

    public static void Delete(Window owner, BookmarkStore store, BookmarkNode node)
    {
        int inside = node.Descendants().Count();
        var what = node.IsFolder
            ? $"the folder \"{node.Name}\"" + (inside > 0 ? $" and the {inside} item{(inside == 1 ? "" : "s")} in it" : "")
            : $"the bookmark \"{node.Name}\"";
        if (MessageBox.Show(owner, $"Delete {what}?", "Delete bookmark", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            store.Delete(node);
    }
}
