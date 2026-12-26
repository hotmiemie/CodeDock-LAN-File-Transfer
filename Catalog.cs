global using System.IO;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace CodeDock;

internal sealed record Entry(string Id, string Name, string LocalPath, long Length,
    DateTime Modified, Entry[]? Children, int Files, int Count)
{
    public bool Folder => Children != null;
    public string Kind => Folder ? "目录" : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant() switch
    {
        "" => "文件", var ext when ext.Length <= 4 => ext,
        "JPEG" or "HEIC" or "WEBP" => "图片", _ => "文件"
    };
    public string Details => (Folder ? Files + " 个文件  ·  " : "") + Size(Length);
    public string Subtitle => Details + "     " + (Path.GetDirectoryName(LocalPath) ?? "");
    public string Color => Folder ? "#AE660A" : Kind switch
    {
        "PDF" => "#C44343", "ZIP" or "7Z" or "RAR" => "#7754C9",
        "XLS" or "XLSX" or "CSV" => "#14815C", "MP4" or "MOV" or "MP3" => "#A23FA3",
        "JPG" or "PNG" or "WEBP" or "JPEG" or "HEIC" => "#067F8B", _ => "#275DD2"
    };
    public string Tint => Folder ? "#FFF1D7" : Kind switch
    {
        "PDF" => "#FFEEEE", "ZIP" or "7Z" or "RAR" => "#F2EDFF",
        "XLS" or "XLSX" or "CSV" => "#E3F8F0", "MP4" or "MOV" or "MP3" => "#FCEDFF",
        "JPG" or "PNG" or "WEBP" or "JPEG" or "HEIC" => "#E3F7F9", _ => "#EAF1FF"
    };
    public static string Size(long n)
    {
        string[] units = ["B","KB","MB","GB","TB","PB","EB"];
        double size = n;
        int u = 0;
        while (size >= 1024 && u < units.Length - 1) { size /= 1024; u++; }
        return $"{size:0.#} {units[u]}";
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder name, uint capacity, uint flags);

    // Serve only the exact local file captured when it was added, even if a parent
    // directory has since been replaced with a junction.
    public FileStream Open()
    {
        var f = new FileStream(LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            var dest = new StringBuilder(32768);
            var n = GetFinalPathNameByHandle(f.SafeFileHandle, dest, (uint)dest.Capacity, 0);
            if (n == 0 || n >= dest.Capacity ||
                !dest.ToString().Equals(@"\\?\" + LocalPath, StringComparison.OrdinalIgnoreCase) ||
                f.Length != Length || File.GetLastWriteTimeUtc(f.SafeFileHandle) != Modified)
                throw new IOException("文件已变更，请在电脑上移除并重新添加。");
            return f;
        }
        catch { f.Dispose(); throw; }
    }
}

internal sealed class Catalog
{
    public readonly Entry Root;
    private readonly Dictionary<string,(Entry Item, Entry? Parent)> items = new();
    public Catalog(Entry[] roots)
    {
        Root = Folder("home", "全部文件", "", roots);
        void Add(Entry item, Entry? parent)
        {
            items.Add(item.Id, (item, parent));
            if (item.Children != null)
                foreach(var child in item.Children) Add(child, item);
        }
        Add(Root, null);
    }
    public (Entry? Item,Entry? Parent) Find(string id) => items.TryGetValue(id, out var pair) ? pair : default;
    private static Entry Folder(string id, string name, string path, Entry[] children) =>
        new(id, name, path, children.Sum(i=>i.Length), default, children, children.Sum(i=>i.Files), 1+children.Sum(i=>i.Count));

    public static (Entry[] Entries,int Skipped) Scan(string[] paths, Entry[] previous, CancellationToken ct)
    {
        var existing = new HashSet<string>(previous.Select(e=>e.LocalPath), StringComparer.OrdinalIgnoreCase);
        var newItems = new List<Entry>();
        int skipped=0, count=previous.Sum(e=>e.Count);
        const FileAttributes ignored = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System;
        Entry? Read(string path, int depth)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                string name = Path.GetFileName(path);
                var attr = File.GetAttributes(path);
                if ((attr & ignored) != 0 || depth>80 || name.StartsWith('.') || name.StartsWith("~$") ||
                    string.IsNullOrWhiteSpace(name) || name.EndsWith(' ') || name.EndsWith('.'))
                { skipped++; return null; }
                if (++count>50000) throw new InvalidOperationException("文件和目录合计超过 50,000 项，请分批添加。");
                string id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
                if ((attr & FileAttributes.Directory)==0)
                {
                    var f = new FileInfo(path);
                    return new Entry(id, name, path, f.Length, f.LastWriteTimeUtc, null, 1, 1);
                }
                var children = new List<Entry>();
                foreach (var p in Directory.EnumerateFileSystemEntries(path))
                    if (Read(p,depth+1) is { } kid) children.Add(kid);
                return Folder(id,name,path,children.OrderByDescending(e=>e.Folder)
                    .ThenBy(e=>e.Name,StringComparer.CurrentCultureIgnoreCase).ToArray());
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
            { skipped++; return null; }
        }
        foreach(var path in paths)
        {
            try
            {
                string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (!existing.Add(p)) continue;
                if (p.Length < 4 || p[1]!=':' || p.AsSpan(2).Contains(':') ||
                    new DriveInfo(p[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom))
                { skipped++; continue; }
                bool linked=false;
                for (var d=Directory.GetParent(p); d!=null; d=d.Parent)
                    if ((d.Attributes & FileAttributes.ReparsePoint)!=0) { linked=true; break; }
                if (linked) { skipped++; continue; }
                if (Read(p,0) is { } item) newItems.Add(item);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { skipped++; }
        }
        return (newItems.ToArray(), skipped);
    }
}
