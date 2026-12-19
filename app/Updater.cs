using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace SoundMixer;

public sealed record UpdateInfo(Version Version, string Tag, string SetupUrl, string PageUrl);

public static class Updater
{
    public const string Repo = "valkdzx/SoundMixer";
    public static string RepoUrl => $"https://github.com/{Repo}";

    public static Version Current { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"SoundMixer/{Current}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
        ver = new Version(ver.Major, ver.Minor, Math.Max(ver.Build, 0));
        if (ver <= Current) return null;

        string? setup = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (name.EndsWith("Setup.exe", StringComparison.OrdinalIgnoreCase))
            {
                setup = a.GetProperty("browser_download_url").GetString();
                break;
            }
        }
        var page = root.GetProperty("html_url").GetString() ?? RepoUrl + "/releases";
        return setup == null ? null : new UpdateInfo(ver, tag, setup, page);
    }

    public static async Task<string> DownloadAsync(UpdateInfo u, IProgress<double>? progress = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"SoundMixer-Setup-{u.Version}.exe");
        using var resp = await Http.GetAsync(u.SetupUrl, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using (var src = await resp.Content.ReadAsStreamAsync())
        await using (var dst = File.Create(path))
        {
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        using (var f = File.OpenRead(path))
        {
            if (f.Length < 1024 * 1024 || f.ReadByte() != 'M' || f.ReadByte() != 'Z')
                throw new InvalidDataException(Loc.T("Скачанный файл повреждён."));
        }
        return path;
    }

    public static void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
