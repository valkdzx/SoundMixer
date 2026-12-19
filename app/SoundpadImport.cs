using System.Globalization;
using System.Xml.Linq;

namespace SoundMixer;

public sealed record ImportedSound(string Path, string Title, string Category, int PlayCount, DateTime? Added, DateTime? LastPlayed, double Seconds);

public static class SoundpadImport
{
    public static string? DefaultDir
    {
        get
        {
            var d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Leppsoft");
            return Directory.Exists(d) ? d : null;
        }
    }

    public static List<ImportedSound> Read(string file)
    {
        var doc = XDocument.Load(file);
        var root = doc.Root ?? throw new InvalidDataException("empty file");
        var baseDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(file)) ?? "";

        var result = new List<ImportedSound>();
        var byIndex = new Dictionary<string, int>();
        foreach (var e in root.Descendants())
        {
            var url = Attr(e, "url") ?? Attr(e, "path") ?? Attr(e, "file");
            if (string.IsNullOrWhiteSpace(url)) continue;
            var path = ResolvePath(url, baseDir);
            var title = Attr(e, "title");
            if (string.IsNullOrWhiteSpace(title)) title = System.IO.Path.GetFileNameWithoutExtension(path);
            var artist = Attr(e, "artist");
            if (!string.IsNullOrWhiteSpace(artist)) title = $"{artist} - {title}";
            result.Add(new ImportedSound(path, title!, CategoryOf(e, root),
                int.TryParse(Attr(e, "playCount"), out var pc) ? pc : 0,
                Date(Attr(e, "addedOn")), Date(Attr(e, "lastPlayedOn")), Duration(Attr(e, "duration"))));
            if (Attr(e, "index") is { } idx) byIndex.TryAdd(idx, result.Count - 1);
        }

        foreach (var e in root.Descendants())
        {
            if (Attr(e, "url") != null) continue;
            var id = Attr(e, "id") ?? Attr(e, "index");
            if (id == null || !byIndex.TryGetValue(id, out var i)) continue;
            var cat = CategoryOf(e, root);
            if (cat.Length > 0 && result[i].Category.Length == 0) result[i] = result[i] with { Category = cat };
        }
        return result;
    }

    private static string? Attr(XElement e, string name) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static string CategoryOf(XElement e, XElement root)
    {
        for (var p = e.Parent; p != null && p != root; p = p.Parent)
        {
            var name = Attr(p, "name") ?? Attr(p, "title");
            if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        }
        return "";
    }

    private static string ResolvePath(string url, string baseDir)
    {
        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(url, UriKind.Absolute, out var u))
            url = u.LocalPath;
        try
        {
            return System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(url) ? url : System.IO.Path.Combine(baseDir, url));
        }
        catch
        {
            return url;
        }
    }

    private static DateTime? Date(string? s) =>
        DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static double Duration(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        double total = 0;
        foreach (var part in s.Split(':'))
        {
            if (!double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return 0;
            total = total * 60 + v;
        }
        return total;
    }
}
