using System.Windows;
using System.Windows.Controls;

namespace AsciiBrowser.Desktop;

/// <summary>Lists every bookmark and folder as a tree, with buttons to add, edit, delete and reorder them.</summary>
public partial class ManageBookmarksWindow : Window
{
    private readonly BookmarkStore _store;
    private readonly Action<string> _open;

    public ManageBookmarksWindow(BookmarkStore store, Action<string> open)
    {
        InitializeComponent();
        _store = store;
        _open = open;
        _store.Changed += Rebuild;
        Closed += (_, _) => _store.Changed -= Rebuild;
        Rebuild();
    }

    private BookmarkNode? Selected => (Tree.SelectedItem as TreeViewItem)?.Tag as BookmarkNode;

    private void Rebuild()
    {
        var selected = Selected;
        Tree.Items.Clear();
        TreeViewItem? reselect = null;
        foreach (var n in _store.Bar) Tree.Items.Add(Build(n, selected, ref reselect));
        if (reselect != null) reselect.IsSelected = true;
        UpdateButtons();
    }

    private TreeViewItem Build(BookmarkNode node, BookmarkNode? selected, ref TreeViewItem? reselect)
    {
        var item = new TreeViewItem
        {
            Tag = node,
            Header = node.IsFolder ? "\U0001F4C1 " + node.Name : node.Name + "   " + node.Url,
            Foreground = (System.Windows.Media.Brush)FindResource("Green"),
            IsExpanded = node.IsFolder,
        };
        if (node == selected) reselect = item;
        if (node.IsFolder) foreach (var c in node.Children!) item.Items.Add(Build(c, selected, ref reselect));
        return item;
    }

    private void UpdateButtons()
    {
        var has = Selected != null;
        EditButton.IsEnabled = DeleteButton.IsEnabled = UpButton.IsEnabled = DownButton.IsEnabled = has;
    }

    private void Tree_SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e) => UpdateButtons();

    private void Tree_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Selected is { IsFolder: false } n && n.Url != null) { _open(n.Url); Close(); }
    }

    // New items go into the selected folder, or next to the selected bookmark.
    private BookmarkNode? TargetFolder => Selected is { } n ? (n.IsFolder ? n : _store.Folders().Select(f => f.Folder).FirstOrDefault(f => _store.ListOf(f) == _store.ParentList(n))) : null;

    private void NewFolder_Click(object sender, RoutedEventArgs e) => BookmarkActions.AddFolder(this, _store, TargetFolder);

    private void NewBookmark_Click(object sender, RoutedEventArgs e) => BookmarkActions.AddBookmark(this, _store, "", "https://", TargetFolder);

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } n) BookmarkActions.Edit(this, _store, n);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } n) BookmarkActions.Delete(this, _store, n);
    }

    private void Up_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } n) _store.Shift(n, -1);
    }

    private void Down_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } n) _store.Shift(n, 1);
    }
}
