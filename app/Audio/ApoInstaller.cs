using System.Diagnostics;
using System.Text.Json;

namespace SoundMixer.Audio;

public static class ApoInstaller
{
    private const string ResourceName = "SoundMixerAPO-Setup.exe";

    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SoundMixer");

    private static string StateFile => Path.Combine(DataDir, "installed.json");
    private static string LogFile => Path.Combine(DataDir, "setup.log");

    public static string EndpointKey(string mmDeviceId)
    {
        int dot = mmDeviceId.LastIndexOf('.');
        return dot >= 0 ? mmDeviceId[(dot + 1)..] : mmDeviceId;
    }

    public static HashSet<string> InstalledEndpoints()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(StateFile)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(StateFile));
            if (doc.RootElement.TryGetProperty("endpoints", out var eps))
            {
                var items = eps.ValueKind == JsonValueKind.Array ? eps.EnumerateArray().ToList() : new List<JsonElement> { eps };
                foreach (var ep in items)
                    if (ep.TryGetProperty("id", out var id) && id.GetString() is { } s) set.Add(s);
            }
        }
        catch
        {
        }
        return set;
    }

    public static bool IsInstalledOn(string? mmDeviceId) =>
        mmDeviceId != null && InstalledKeys().Contains(ApoLink.KeyOf(mmDeviceId));

    public static HashSet<string> InstalledKeys() => InstalledEndpoints().Select(ApoLink.KeyOf).ToHashSet();

    public static bool IsInstalledAnywhere => InstalledEndpoints().Count > 0;

    public static async Task<(bool Ok, string Message)> RunAsync(string? mmDeviceId, bool uninstall)
    {
        string exe;
        try
        {
            exe = Extract();
        }
        catch (Exception e)
        {
            return (false, Loc.T("Не удалось распаковать установщик: ") + e.Message);
        }

        var args = uninstall
            ? (mmDeviceId == null ? "/uninstall" : $"/uninstall /device \"{EndpointKey(mmDeviceId)}\"")
            : $"/device \"{EndpointKey(mmDeviceId ?? "")}\"";
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (false, Loc.T("Установка отменена: нужны права администратора."));
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
        if (p == null) return (false, Loc.T("Установщик не запустился."));
        await p.WaitForExitAsync();
        int code = p.ExitCode;
        try { File.Delete(exe); } catch { }

        if (code == 0) return (true, uninstall ? Loc.T("APO удалён.") : Loc.T("APO установлен."));
        return (false, LastError() ?? Loc.F("Установщик завершился с кодом {0}.", code));
    }

    public static async Task<(bool Ok, string Message)> RestartAudioServiceAsync()
    {
        var psi = new ProcessStartInfo("cmd.exe", "/c net stop audiosrv /y & net start AudioEndpointBuilder & net start audiosrv & sc query audiosrv | find \"RUNNING\"")
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        Process? p;
        try
        {
            p = Process.Start(psi);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return (false, Loc.T("Отменено: нужны права администратора."));
        }
        catch (Exception e)
        {
            return (false, e.Message);
        }
        if (p == null) return (false, Loc.T("Не удалось перезапустить Windows Audio."));
        await p.WaitForExitAsync();
        return p.ExitCode == 0
            ? (true, Loc.T("Windows Audio перезапущена."))
            : (false, Loc.T("Не удалось перезапустить Windows Audio."));
    }

    private static string Extract()
    {
        using var src = typeof(ApoInstaller).Assembly.GetManifestResourceStream(ResourceName)
                        ?? throw new FileNotFoundException("в программе нет установщика APO");
        var path = Path.Combine(Path.GetTempPath(), $"SoundMixerAPO-Setup-{Environment.ProcessId}.exe");
        using (var dst = File.Create(path)) src.CopyTo(dst);
        return path;
    }

    private static string? LastError()
    {
        try
        {
            var line = File.ReadAllLines(LogFile).LastOrDefault(l => l.Contains("ОШИБКА"));
            return line?.Trim();
        }
        catch
        {
            return null;
        }
    }
}
