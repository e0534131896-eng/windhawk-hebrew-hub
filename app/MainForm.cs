using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace WindhawkHebrewHub;

public class MainForm : Form
{
    private const string RemoteModsJsonUrl = "https://raw.githubusercontent.com/e0534131896-eng/windhawk-hebrew-hub/main/mods-he.json";
    private const string WindhawkCatalogUrl = "https://mods.windhawk.net/catalog.json";
    private const string RegModsRoot = @"SOFTWARE\Windhawk\Engine\Mods";

    private readonly WebView2 _webView = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly string _modsSourceDir;
    private readonly string _engineMods64Dir;
    private readonly string _whInstallDir;
    private JsonNode? _catalog;

    public MainForm()
    {
        Text = "Windhawk בעברית — מנהל המודים v1.1";
        Size = new Size(1160, 760);
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);

        _whInstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk");
        _modsSourceDir = ResolveDataSubdir("ModsSource");
        _engineMods64Dir = ResolveDataSubdir(Path.Combine("Engine", "Mods", "64"));

        _webView.Dock = DockStyle.Fill;
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
    }

    private string ResolveDataSubdir(string sub)
    {
        var std = Path.Combine(@"C:\ProgramData\Windhawk", sub);
        if (Directory.Exists(std)) return std;
        var port = Path.Combine(_whInstallDir, "Data", sub);
        if (Directory.Exists(port)) return port;
        Directory.CreateDirectory(std);
        return std;
    }

    private static string ReadEmbedded(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        using var stream = asm.GetManifestResourceStream(name)
            ?? throw new FileNotFoundException($"Missing embedded resource: {name}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private async Task InitAsync()
    {
        var userData = Path.Combine(Path.GetTempPath(), "WindhawkHebrewHubWV2");
        var env = await CoreWebView2Environment.CreateAsync(null, userData);
        await _webView.EnsureCoreWebView2Async(env);

        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _webView.CoreWebView2.WebMessageReceived += async (_, e) => await HandleMessageAsync(e.TryGetWebMessageAsString());

        _catalog = JsonNode.Parse(ReadEmbedded("mods-he.json"));
        _webView.NavigateToString(ReadEmbedded("index.html"));

        _ = RefreshRemoteCatalogAsync();
    }

    private async Task RefreshRemoteCatalogAsync()
    {
        try
        {
            var json = await _http.GetStringAsync(RemoteModsJsonUrl);
            var parsed = JsonNode.Parse(json);
            if (parsed != null)
            {
                _catalog = parsed;
                SendState();
            }
        }
        catch { }
    }

    private Dictionary<string, JsonObject> GetInstalledMods()
    {
        var map = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(_modsSourceDir)) return map;

        using var rootKey = Registry.LocalMachine.OpenSubKey(RegModsRoot);
        foreach (var file in Directory.GetFiles(_modsSourceDir, "*.wh.cpp"))
        {
            var id = Path.GetFileName(file).Replace(".wh.cpp", "", StringComparison.OrdinalIgnoreCase);
            var ver = "?";
            foreach (var line in File.ReadLines(file).Take(25))
            {
                var m = Regex.Match(line, @"//\s*@version\s+([^\r\n]+)");
                if (m.Success) { ver = m.Groups[1].Value.Trim(); break; }
            }

            bool compiled = false;
            bool enabled = false;
            if (rootKey != null)
            {
                using var mk = rootKey.OpenSubKey(id);
                if (mk != null)
                {
                    var lib = mk.GetValue("LibraryFileName")?.ToString();
                    compiled = !string.IsNullOrEmpty(lib) && File.Exists(Path.Combine(_engineMods64Dir, lib));
                    enabled = Convert.ToInt32(mk.GetValue("Disabled") ?? 1) == 0;
                }
            }

            map[id] = new JsonObject
            {
                ["version"] = ver,
                ["compiled"] = compiled,
                ["enabled"] = enabled
            };
        }
        return map;
    }

    private void SendJson(JsonObject payload) =>
        _webView.CoreWebView2?.PostWebMessageAsJson(payload.ToJsonString());

    private void SendState()
    {
        var mods = _catalog?["mods"] ?? new JsonArray();
        var instObj = new JsonObject();
        foreach (var kv in GetInstalledMods()) instObj[kv.Key] = kv.Value;

        SendJson(new JsonObject
        {
            ["type"] = "state",
            ["mods"] = mods.DeepClone(),
            ["installed"] = instObj,
            ["modsDir"] = _modsSourceDir
        });
    }

    private void SendToast(string msg) =>
        SendJson(new JsonObject { ["type"] = "toast", ["message"] = msg });

    private async Task HandleMessageAsync(string raw)
    {
        var msg = JsonNode.Parse(raw);
        var action = msg?["action"]?.GetValue<string>();
        var id = msg?["id"]?.GetValue<string>() ?? "";

        switch (action)
        {
            case "getState":
                SendState();
                break;
            case "syncCatalog":
                await SyncLiveVersionsAsync();
                break;
            case "installMod":
                if (!string.IsNullOrEmpty(id)) await InstallAndCompileModAsync(id);
                break;
            case "toggleMod":
                if (!string.IsNullOrEmpty(id)) ToggleMod(id, msg?["enabled"]?.GetValue<bool>() ?? true);
                break;
            case "removeMod":
                if (!string.IsNullOrEmpty(id)) RemoveMod(id);
                break;
            case "getModDetails":
                if (!string.IsNullOrEmpty(id)) await SendModDetailsAsync(id);
                break;
            case "saveModSettings":
                if (!string.IsNullOrEmpty(id)) SaveModSettings(id, msg?["settings"]?.AsObject());
                break;
            case "updateAll":
                await UpdateAllAsync();
                break;
            case "installHebrewUi":
                InstallHebrewUi();
                break;
            case "restoreHebrewUi":
                RestoreHebrewUi();
                break;
            case "openWindhawk":
                var exe = Path.Combine(_whInstallDir, "windhawk.exe");
                if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                else SendToast("windhawk.exe לא נמצא ב-Program Files.");
                break;
        }
    }

    private async Task SyncLiveVersionsAsync()
    {
        SendToast("בודק עדכונים מול השרת...");
        try
        {
            var raw = await _http.GetStringAsync(WindhawkCatalogUrl);
            var live = JsonNode.Parse(raw)?["mods"];
            var mods = _catalog?["mods"]?.AsArray();
            if (live != null && mods != null)
            {
                foreach (var m in mods)
                {
                    var mid = m?["id"]?.GetValue<string>();
                    if (mid == null) continue;
                    var ver = live[mid]?["metadata"]?["version"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(ver)) m!["version"] = ver;
                }
            }
            SendState();
            SendToast("הקטלוג עודכן בהצלחה!");
        }
        catch { SendToast("שגיאה בחיבור לשרת העדכונים."); }
    }

    private string? FindWindhawkLib()
    {
        var engineRoot = Path.Combine(_whInstallDir, "Engine");
        if (!Directory.Exists(engineRoot)) return null;
        foreach (var dir in Directory.GetDirectories(engineRoot).OrderByDescending(d => d))
        {
            var lib = Path.Combine(dir, "64", "windhawk.lib");
            if (File.Exists(lib)) return lib;
        }
        return null;
    }

    private async Task InstallAndCompileModAsync(string id)
    {
        SendToast($"מוריד ומקמפל את {id}...");
        try
        {
            var code = await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");
            var srcPath = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
            await File.WriteAllTextAsync(srcPath, code, new UTF8Encoding(false));

            var ver = Regex.Match(code, @"//\s*@version\s+([^\r\n]+)").Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(ver)) ver = "1.0";

            var includes = Regex.Matches(code, @"//\s*@include\s+([^\r\n]+)")
                .Select(m => m.Groups[1].Value.Trim()).ToArray();
            var excludes = Regex.Matches(code, @"//\s*@exclude\s+([^\r\n]+)")
                .Select(m => m.Groups[1].Value.Trim()).ToArray();
            var compOpts = Regex.Match(code, @"//\s*@compilerOptions\s+([^\r\n]+)").Groups[1].Value.Trim();

            var clang = Path.Combine(_whInstallDir, "Compiler", "bin", "clang++.exe");
            var whLib = FindWindhawkLib();

            if (!File.Exists(clang) || whLib == null)
            {
                SendState();
                SendToast($"הקוד הועתק. פתח את Windhawk לקימפול.");
                return;
            }

            var rand = Random.Shared.Next(100000, 999999);
            var dllName = $"{id}_{ver}_{rand}.dll";
            var dllPath = Path.Combine(_engineMods64Dir, dllName);

            var args = new StringBuilder();
            args.Append("-std=c++23 -target x86_64-w64-mingw32 ");
            args.Append("-DUNICODE -D_UNICODE -DWINVER=0x0A00 -D_WIN32_WINNT=0x0A00 ");
            args.Append("-D_WIN32_IE=0x0A00 -DNTDDI_VERSION=0x0A000008 -D__USE_MINGW_ANSI_STDIO=0 ");
            args.Append($"-DWH_MOD -DWH_MOD_ID=L\\\"{id}\\\" -DWH_MOD_VERSION=L\\\"{ver}\\\" ");
            args.Append("-include windhawk_api.h -Wno-pragma-pack -Wno-pragma-system-header-outside-header ");
            args.Append($"-shared -O2 {compOpts} -o \"{dllPath}\" -x c++ \"{srcPath}\" -x none \"{whLib}\"");

            var ok = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo(clang, args.ToString())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(60000);
                return p?.ExitCode == 0 && File.Exists(dllPath);
            });

            if (!ok)
            {
                SendState();
                SendToast($"הקוד הורד, אך הקימפול האוטומטי נכשל — קמפל מתוך Windhawk.");
                return;
            }

            // Register in HKLM\SOFTWARE\Windhawk\Engine\Mods\<id>
            using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
            var oldLib = modKey.GetValue("LibraryFileName")?.ToString();
            if (!string.IsNullOrEmpty(oldLib) && oldLib != dllName)
            {
                var oldPath = Path.Combine(_engineMods64Dir, oldLib);
                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
            }

            modKey.SetValue("LibraryFileName", dllName, RegistryValueKind.String);
            modKey.SetValue("Disabled", 0, RegistryValueKind.DWord);
            modKey.SetValue("Include", string.Join("|", includes), RegistryValueKind.String);
            modKey.SetValue("Exclude", string.Join("|", excludes), RegistryValueKind.String);
            modKey.SetValue("Architecture", "x86-64", RegistryValueKind.String);
            modKey.SetValue("Version", ver, RegistryValueKind.String);
            modKey.SetValue("LoggingEnabled", 0, RegistryValueKind.DWord);
            modKey.SetValue("DebugLoggingEnabled", 0, RegistryValueKind.DWord);
            modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);

            // Seed default settings if empty
            using var setKey = modKey.CreateSubKey("Settings");
            if (setKey.ValueCount == 0)
            {
                foreach (var field in ParseSettingsSchema(code))
                {
                    if (field.Type == "bool")
                        setKey.SetValue(field.Key, field.Default == "true" ? 1 : 0, RegistryValueKind.DWord);
                    else if (field.Type == "int" && int.TryParse(field.Default, out var iv))
                        setKey.SetValue(field.Key, iv, RegistryValueKind.DWord);
                    else
                        setKey.SetValue(field.Key, field.Default, RegistryValueKind.String);
                }
            }

            RestartWindhawkTray();
            SendState();
            SendToast($"המוד {id} הותקן והופעל ברקע!");
        }
        catch
        {
            SendToast($"שגיאה בהתקנת {id}.");
        }
    }

    private void RestartWindhawkTray()
    {
        var exe = Path.Combine(_whInstallDir, "windhawk.exe");
        if (!File.Exists(exe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(exe, "-restart -tray-only") { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { }
    }

    private void ToggleMod(string id, bool enabled)
    {
        using var modKey = Registry.LocalMachine.OpenSubKey($@"{RegModsRoot}\{id}", writable: true);
        if (modKey == null) { SendToast("המוד עדיין לא מקומפל."); return; }
        modKey.SetValue("Disabled", enabled ? 0 : 1, RegistryValueKind.DWord);
        modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
        SendState();
        SendToast(enabled ? $"המוד {id} הופעל." : $"המוד {id} כובה.");
    }

    private void RemoveMod(string id)
    {
        var src = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
        if (File.Exists(src)) File.Delete(src);
        try { Registry.LocalMachine.DeleteSubKeyTree($@"{RegModsRoot}\{id}", throwOnMissingSubKey: false); } catch { }
        RestartWindhawkTray();
        SendState();
        SendToast($"המוד {id} הוסר.");
    }

    private record SettingField(string Key, string Name, string Desc, string Type, string Default, List<(string Val, string Label)> Options);

    private static List<SettingField> ParseSettingsSchema(string code)
    {
        var list = new List<SettingField>();
        var m = Regex.Match(code, @"==WindhawkModSettings==\s*/\*(.*?)\*/\s*//\s*==/WindhawkModSettings==", RegexOptions.Singleline);
        if (!m.Success) return list;

        var lines = m.Groups[1].Value.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        SettingField? cur = null;
        bool inOptions = false;

        foreach (var rawLine in lines)
        {
            var top = Regex.Match(rawLine, @"^-\s+([A-Za-z0-9_]+):\s*(.*)$");
            if (top.Success)
            {
                if (cur != null) list.Add(cur);
                inOptions = false;
                var def = top.Groups[2].Value.Trim().Trim('"', '\'');
                var type = (def == "true" || def == "false") ? "bool"
                         : int.TryParse(def, out _) ? "int" : "string";
                if (def.StartsWith("[")) type = "skip";
                cur = new SettingField(top.Groups[1].Value, top.Groups[1].Value, "", type, def, new());
                continue;
            }
            if (cur == null || cur.Type == "skip") continue;

            if (Regex.IsMatch(rawLine, @"^\s+\$name:\s*(.+)$"))
            {
                cur = cur with { Name = rawLine.Split("$name:", 2)[1].Trim() };
                inOptions = false;
            }
            else if (Regex.IsMatch(rawLine, @"^\s+\$description:\s*(.+)$"))
            {
                var d = rawLine.Split("$description:", 2)[1].Trim();
                if (d != ">-" && d != "|") cur = cur with { Desc = d };
                inOptions = false;
            }
            else if (Regex.IsMatch(rawLine, @"^\s+\$options:\s*$"))
            {
                inOptions = true;
                cur = cur with { Type = "select" };
            }
            else if (inOptions)
            {
                var opt = Regex.Match(rawLine, @"^\s+-\s+([^:]+):\s*(.+)$");
                if (opt.Success)
                    cur.Options.Add((opt.Groups[1].Value.Trim().Trim('"', '\''), opt.Groups[2].Value.Trim()));
            }
        }
        if (cur != null && cur.Type != "skip") list.Add(cur);
        return list;
    }

    private async Task SendModDetailsAsync(string id)
    {
        try
        {
            var local = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
            var code = File.Exists(local)
                ? await File.ReadAllTextAsync(local, Encoding.UTF8)
                : await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");

            // Extract preview images
            var imgs = new JsonArray();
            var readmeMatch = Regex.Match(code, @"==WindhawkModReadme==\s*/\*(.*?)\*/\s*//\s*==/WindhawkModReadme==", RegexOptions.Singleline);
            if (readmeMatch.Success)
            {
                var seen = new HashSet<string>();
                foreach (Match im in Regex.Matches(readmeMatch.Groups[1].Value, @"!\[([^\]]*)\]\((https?://[^\)\s]+)\)"))
                {
                    var url = im.Groups[2].Value;
                    if (url.Contains("shields.io") || !seen.Add(url)) continue;
                    imgs.Add(new JsonObject { ["label"] = im.Groups[1].Value, ["url"] = url });
                    if (imgs.Count >= 40) break;
                }
            }

            // Read current settings values from registry
            var schema = ParseSettingsSchema(code);
            var settingsArr = new JsonArray();
            using var setKey = Registry.LocalMachine.OpenSubKey($@"{RegModsRoot}\{id}\Settings");

            foreach (var f in schema)
            {
                var curVal = f.Default;
                if (setKey != null)
                {
                    var rv = setKey.GetValue(f.Key);
                    if (rv != null)
                        curVal = f.Type == "bool" ? (Convert.ToInt32(rv) != 0 ? "true" : "false") : rv.ToString() ?? f.Default;
                }

                var opts = new JsonArray();
                foreach (var o in f.Options) opts.Add(new JsonObject { ["val"] = o.Val, ["label"] = o.Label });

                settingsArr.Add(new JsonObject
                {
                    ["key"] = f.Key,
                    ["name"] = f.Name,
                    ["desc"] = f.Desc,
                    ["type"] = f.Type,
                    ["value"] = curVal,
                    ["options"] = opts
                });
            }

            SendJson(new JsonObject
            {
                ["type"] = "modDetails",
                ["id"] = id,
                ["images"] = imgs,
                ["settings"] = settingsArr
            });
        }
        catch
        {
            SendToast("לא ניתן לטעון פרטים למוד זה.");
        }
    }

    private void SaveModSettings(string id, JsonObject? settings)
    {
        if (settings == null) return;
        using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
        using var setKey = modKey.CreateSubKey("Settings");

        foreach (var kv in settings)
        {
            var val = kv.Value?.ToString() ?? "";
            if (val == "true" || val == "false")
                setKey.SetValue(kv.Key, val == "true" ? 1 : 0, RegistryValueKind.DWord);
            else if (int.TryParse(val, out var iv) && kv.Key != "theme")
                setKey.SetValue(kv.Key, iv, RegistryValueKind.DWord);
            else
                setKey.SetValue(kv.Key, val, RegistryValueKind.String);
        }

        modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
        SendToast("ההגדרות נשמרו והוחלו מיד ב-Windhawk!");
    }

    private async Task UpdateAllAsync()
    {
        var installed = GetInstalledMods();
        var mods = _catalog?["mods"]?.AsArray();
        if (mods == null) return;
        int count = 0;
        foreach (var m in mods)
        {
            var id = m?["id"]?.GetValue<string>();
            var ver = m?["version"]?.GetValue<string>();
            if (id != null && ver != null && installed.TryGetValue(id, out var info) && info["version"]?.ToString() != ver)
            {
                await InstallAndCompileModAsync(id);
                count++;
            }
        }
        SendToast(count > 0 ? $"עודכנו וקומפלו {count} מודים!" : "כל המודים המותקנים מעודכנים.");
    }

    private void InstallHebrewUi()
    {
        var locales = Path.Combine(_whInstallDir, "UI", "resources", "app", "extensions", "windhawk", "webview", "locales");
        var enFile = Path.Combine(locales, "en", "translation.json");
        var bakFile = Path.Combine(locales, "en", "translation.json.bak");
        if (!File.Exists(enFile)) { SendToast("לא נמצאה תיקיית השפות של Windhawk."); return; }
        if (!File.Exists(bakFile)) File.Copy(enFile, bakFile, true);
        File.WriteAllText(enFile, ReadEmbedded("translation.json"), new UTF8Encoding(false));
        SendToast("התרגום לעברית הותקן! סגור ופתח את Windhawk.");
    }

    private void RestoreHebrewUi()
    {
        var locales = Path.Combine(_whInstallDir, "UI", "resources", "app", "extensions", "windhawk", "webview", "locales");
        var enFile = Path.Combine(locales, "en", "translation.json");
        var bakFile = Path.Combine(locales, "en", "translation.json.bak");
        if (File.Exists(bakFile))
        {
            File.Copy(bakFile, enFile, true);
            SendToast("השפה המקורית שוחזרה!");
        }
        else SendToast("לא נמצא גיבוי לשחזור.");
    }
}
