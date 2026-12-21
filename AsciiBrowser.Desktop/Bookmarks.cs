using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AsciiBrowser.Desktop;

/// <summary>A bookmark (it has a <see cref="Url"/>) or a folder (it has <see cref="Children"/> instead).</summary>
public sealed class BookmarkNode
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public List<BookmarkNode>? Children { get; set; }

    [JsonIgnore] public bool IsFolder => Children != null;

    public static BookmarkNode Folder(string name) => new() { Name = name, Children = new() };
    public static BookmarkNode Bookmark(string name, string url) => new() { Name = name, Url = url };

    public IEnumerable<BookmarkNode> Descendants()
    {
        foreach (var c in Children ?? Enumerable.Empty<BookmarkNode>())
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }
}

/// <summary>The user's bookmarks: a tree whose top level is the bookmark bar. Saved to bookmarks.json in the user's local app
/// data folder after every change.</summary>
public sealed class BookmarkStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly string _path;

    public List<BookmarkNode> Bar { get; private set; } = new();

    /// <summary>Raised after any change, so the bar can redraw.</summary>
    public event Action? Changed;

    public BookmarkStore(string path)
    {
        _path = path;
        Load();
    }

    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AsciiBrowser", "bookmarks.json");

    private void Load()
    {
        if (!File.Exists(_path)) return;
        try
        {
            Bar = JsonSerializer.Deserialize<List<BookmarkNode>>(File.ReadAllText(_path), Options) ?? new();
        }
        catch (Exception)
        {
            // Keep an unreadable file rather than overwrite it with an empty list on the next save.
            try { File.Move(_path, _path + ".bad", true); } catch (Exception) { /* leave it */ }
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(Bar, Options));
            File.Move(temp, _path, true);
        }
        catch (Exception)
        {
            // Bookmarks stay usable for this run even if the disk refuses; nothing here is worth stopping the browser for.
        }
        Changed?.Invoke();
    }

    /// <summary>The list that holds <paramref name="node"/>, or null if it is not in the tree.</summary>
    public List<BookmarkNode>? ParentList(BookmarkNode node)
    {
        if (Bar.Contains(node)) return Bar;
        return Bar.SelectMany(f => new[] { f }.Concat(f.Descendants())).FirstOrDefault(f => f.Children?.Contains(node) == true)?.Children;
    }

    /// <summary>Every folder, depth first, with its nesting level, for pickers. <c>null</c> stands for the bookmark bar itself.</summary>
    public IEnumerable<(BookmarkNode? Folder, int Depth)> Folders(BookmarkNode? exclude = null)
    {
        yield return (null, 0);
        foreach (var f in Walk(Bar, 1, exclude)) yield return f;
    }

    private static IEnumerable<(BookmarkNode?, int)> Walk(List<BookmarkNode> list, int depth, BookmarkNode? exclude)
    {
        foreach (var n in list.Where(n => n.IsFolder && n != exclude))
        {
            yield return (n, depth);
            foreach (var d in Walk(n.Children!, depth + 1, exclude)) yield return d;
        }
    }

    public List<BookmarkNode> ListOf(BookmarkNode? folder) => folder?.Children ?? Bar;

    public void Add(BookmarkNode node, BookmarkNode? folder = null)
    {
        ListOf(folder).Add(node);
        Save();
    }

    /// <summary>Moves a node into another folder (null for the bar). A folder cannot go into itself or something inside it.</summary>
    public void Move(BookmarkNode node, BookmarkNode? folder)
    {
        if (folder != null && (folder == node || node.Descendants().Contains(folder))) return;
        var from = ParentList(node);
        var to = ListOf(folder);
        if (from == to) return;
        from?.Remove(node);
        to.Add(node);
        Save();
    }

    public void Delete(BookmarkNode node)
    {
        if (ParentList(node)?.Remove(node) == true) Save();
    }

    /// <summary>Moves a node one place earlier (-1) or later (+1) within its own list.</summary>
    public void Shift(BookmarkNode node, int by)
    {
        var list = ParentList(node);
        if (list == null) return;
        int i = list.IndexOf(node), j = i + by;
        if (j < 0 || j >= list.Count) return;
        list.RemoveAt(i);
        list.Insert(j, node);
        Save();
    }

    public bool ContainsUrl(string url) =>
        Bar.SelectMany(n => new[] { n }.Concat(n.Descendants())).Any(n => string.Equals(n.Url, url, StringComparison.OrdinalIgnoreCase));
}
