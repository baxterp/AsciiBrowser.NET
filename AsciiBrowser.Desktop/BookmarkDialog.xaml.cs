using System.Windows;

namespace AsciiBrowser.Desktop;

/// <summary>Adds or edits a bookmark or a folder: its name, its address (bookmarks only) and the folder it is kept in.</summary>
public partial class BookmarkDialog : Window
{
    private readonly bool _folder;

    public string ResultName { get; private set; } = "";
    public string? ResultUrl { get; private set; }
    public BookmarkNode? ResultFolder { get; private set; }

    /// <param name="editing">The node being edited, or null to create one.</param>
    /// <param name="folder">Whether a folder (not a bookmark) is being created; ignored when editing.</param>
    public BookmarkDialog(BookmarkStore store, BookmarkNode? editing, bool folder, string name, string? url, BookmarkNode? inFolder)
    {
        InitializeComponent();
        _folder = editing?.IsFolder ?? folder;

        Title = (editing == null ? "New " : "Edit ") + (_folder ? "folder" : "bookmark");
        NameBox.Text = name;
        UrlBox.Text = url ?? "";
        UrlPanel.Visibility = _folder ? Visibility.Collapsed : Visibility.Visible;

        // A folder cannot be placed inside itself, so it and everything in it are left out of the list.
        foreach (var (f, depth) in store.Folders(_folder ? editing : null))
        {
            var label = f == null ? "Bookmark bar" : new string(' ', (depth - 1) * 3) + f.Name;
            FolderBox.Items.Add(new FolderChoice(f, label));
        }
        FolderBox.SelectedItem = FolderBox.Items.Cast<FolderChoice>().FirstOrDefault(c => c.Folder == inFolder) ?? FolderBox.Items[0];

        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
    }

    private sealed record FolderChoice(BookmarkNode? Folder, string Label)
    {
        public override string ToString() => Label;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var url = UrlBox.Text.Trim();
        if (name.Length == 0 && !_folder) name = url;
        if (name.Length == 0 || (!_folder && url.Length == 0))
        {
            System.Media.SystemSounds.Beep.Play();
            (name.Length == 0 ? NameBox : UrlBox).Focus();
            return;
        }
        ResultName = name;
        ResultUrl = _folder ? null : url;
        ResultFolder = ((FolderChoice)FolderBox.SelectedItem).Folder;
        DialogResult = true;
    }
}
