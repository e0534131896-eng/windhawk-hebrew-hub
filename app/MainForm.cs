using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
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
    private const string AppVersion = "1.0.0";
    private const string RepoBaseRaw = "https://raw.githubusercontent.com/e0534131896-eng/windhawk-hebrew-hub/main";
    private const string LatestReleaseApi = "https://api.github.com/repos/e0534131896-eng/windhawk-hebrew-hub/releases/latest";
    private const string WindhawkCatalogUrl = "https://mods.windhawk.net/catalog.json";
    private const string WindhawkSetupUrl = "https://ramensoftware.com/downloads/windhawk_setup.exe";
    private const string RegModsRoot = @"SOFTWARE\Windhawk\Engine\Mods";

    private readonly WebView2 _webView = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly string _modsSourceDir;
    private readonly string _engineMods64Dir;
    private readonly string _whInstallDir;
    private readonly string _whDataDir;
    private readonly string _appConfigPath;
    private string _updateMode = "silent";
    private JsonNode? _catalog;
    private JsonNode? _settingsHe;

    public MainForm()
    {
        Text = $"Windhawk בעברית — מנהל המודים v{AppVersion}";
        Size = new Size(1200, 780);
        MinimumSize = new Size(920, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WindhawkHebrewHub/1.0");
        _whInstallDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk");
        _whDataDir = Directory.Exists(@"C:\ProgramData\Windhawk")
            ? @"C:\ProgramData\Windhawk"
            : Path.Combine(_whInstallDir, "Data");
        _modsSourceDir = Path.Combine(_whDataDir, "ModsSource");
        _engineMods64Dir = Path.Combine(_whDataDir, "Engine", "Mods", "64");
        Directory.CreateDirectory(_modsSourceDir);
        Directory.CreateDirectory(_engineMods64Dir);

        var cfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindhawkHebrewHub");
        Directory.CreateDirectory(cfgDir);
        _appConfigPath = Path.Combine(cfgDir, "config.json");
        LoadAppConfig();

        _webView.Dock = DockStyle.Fill;
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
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

        _catalog = JsonNode.Parse(ReadEmbedded("all-mods-he.json"));
        _settingsHe = JsonNode.Parse(ReadEmbedded("settings-he.json"));
        _webView.NavigateToString(ReadEmbedded("index.html"));

        _ = RefreshRemoteDataAsync();
    }

    private void LoadAppConfig()
    {
        try
        {
            if (File.Exists(_appConfigPath))
            {
                var cfg = JsonNode.Parse(File.ReadAllText(_appConfigPath, Encoding.UTF8));
                _updateMode = cfg?["updateMode"]?.GetValue<string>() ?? "silent";
            }
        }
        catch { }
    }

    private void SaveAppConfig()
    {
        var cfg = new JsonObject { ["updateMode"] = _updateMode };
        File.WriteAllText(_appConfigPath, cfg.ToJsonString(), Encoding.UTF8);
    }

    private async Task RefreshRemoteDataAsync()
    {
        try
        {
            var catRaw = await _http.GetStringAsync($"{RepoBaseRaw}/all-mods-he.json");
            var parsed = JsonNode.Parse(catRaw);
            if (parsed != null) _catalog = parsed;
        }
        catch { }

        try
        {
            var setRaw = await _http.GetStringAsync($"{RepoBaseRaw}/settings-he.json");
            var parsedSet = JsonNode.Parse(setRaw);
            if (parsedSet != null) _settingsHe = parsedSet;
        }
        catch { }

        SendState();

        var updatesCount = CountAvailableUpdates();
        if (updatesCount > 0)
        {
            if (_updateMode == "auto") await UpdateAllAsync();
            else if (_updateMode == "notify") SendToast($"נמצאו {updatesCount} עדכונים למודים מותקנים!");
        }
    }

    private int CountAvailableUpdates()
    {
        var installed = GetInstalledMods();
        var mods = _catalog?["mods"]?.AsArray();
        if (mods == null) return 0;
        int count = 0;
        foreach (var m in mods)
        {
            var id = m?["id"]?.GetValue<string>();
            var ver = m?["version"]?.GetValue<string>();
            if (id != null && ver != null && installed.TryGetValue(id, out var info) && info["version"]?.ToString() != ver)
                count++;
        }
        return count;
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

        var whInstalled = File.Exists(Path.Combine(_whInstallDir, "windhawk.exe"));
        var netfreeConfigured = File.Exists(Path.Combine(_whDataDir, "netfree-ca-bundle.pem"));

        SendJson(new JsonObject
        {
            ["type"] = "state",
            ["appVersion"] = AppVersion,
            ["updateMode"] = _updateMode,
            ["mods"] = mods.DeepClone(),
            ["installed"] = instObj,
            ["modsDir"] = _modsSourceDir,
            ["whInstalled"] = whInstalled,
            ["netfreeConfigured"] = netfreeConfigured
        });
    }

    private void SendToast(string msg) =>
        SendJson(new JsonObject { ["type"] = "toast", ["message"] = msg });

    private void SendProgress(bool open, string title, string step, int pct, string log = "") =>
        SendJson(new JsonObject
        {
            ["type"] = "progress",
            ["open"] = open,
            ["title"] = title,
            ["step"] = step,
            ["pct"] = pct,
            ["log"] = log
        });

    private async Task HandleMessageAsync(string raw)
    {
        var msg = JsonNode.Parse(raw);
        var action = msg?["action"]?.GetValue<string>();
        var id = msg?["id"]?.GetValue<string>() ?? "";

        switch (action)
        {
            case "getState": SendState(); break;
            case "syncCatalog": await SyncLiveVersionsAsync(); break;
            case "installMod": if (!string.IsNullOrEmpty(id)) await InstallAndCompileModAsync(id); break;
            case "toggleMod": if (!string.IsNullOrEmpty(id)) ToggleMod(id, msg?["enabled"]?.GetValue<bool>() ?? true); break;
            case "removeMod": if (!string.IsNullOrEmpty(id)) RemoveMod(id); break;
            case "getModDetails": if (!string.IsNullOrEmpty(id)) await SendModDetailsAsync(id); break;
            case "saveModSettings": if (!string.IsNullOrEmpty(id)) SaveModSettings(id, msg?["settings"]?.AsObject()); break;
            case "updateAll": await UpdateAllAsync(); break;
            case "setUpdateMode":
                _updateMode = msg?["mode"]?.GetValue<string>() ?? "silent";
                SaveAppConfig();
                SendState();
                SendToast("הגדרת העדכונים נשמרה.");
                break;
            case "exportModZip":
                if (!string.IsNullOrEmpty(id)) await ExportModZipAsync(id);
                break;
            case "installHebrewUi": InstallHebrewUi(); break;
            case "restoreHebrewUi": RestoreHebrewUi(); break;
            case "installWindhawk": await InstallWindhawkAsync(); break;
            case "setupNetfreeCert": SetupNetfreeCert(); break;
            case "disableAllMods": DisableAllMods(); break;
            case "restartExplorer": RestartExplorer(); break;
            case "exportBackup": ExportBackup(); break;
            case "importBackup": ImportBackup(); break;
            case "exportOfflinePack": ExportOfflinePack(); break;
            case "installLocalMod": await InstallLocalModAsync(); break;
            case "checkAppUpdate": await CheckAppUpdateAsync(); break;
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

    private async Task InstallAndCompileModAsync(string id, string? localCode = null)
    {
        try
        {
            SendProgress(true, $"התקנת {id}", "מוריד קוד מקור מהשרת...", 20);
            var code = localCode ?? await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");
            var srcPath = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
            await File.WriteAllTextAsync(srcPath, code, new UTF8Encoding(false));

            await CompileAndRegisterModAsync(id, code);
        }
        catch (Exception ex)
        {
            SendProgress(true, $"שגיאה בהתקנת {id}", "ההתקנה נכשלה", 0, ex.Message);
        }
    }

    private async Task CompileAndRegisterModAsync(string id, string code)
    {
        var ver = Regex.Match(code, @"//\s*@version\s+([^\r\n]+)").Groups[1].Value.Trim();
        if (string.IsNullOrEmpty(ver)) ver = "1.0";

        var includes = Regex.Matches(code, @"//\s*@include\s+([^\r\n]+)").Select(m => m.Groups[1].Value.Trim()).ToArray();
        var excludes = Regex.Matches(code, @"//\s*@exclude\s+([^\r\n]+)").Select(m => m.Groups[1].Value.Trim()).ToArray();
        var compOpts = Regex.Match(code, @"//\s*@compilerOptions\s+([^\r\n]+)").Groups[1].Value.Trim();

        var clang = Path.Combine(_whInstallDir, "Compiler", "bin", "clang++.exe");
        var whLib = FindWindhawkLib();
        var srcPath = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");

        if (!File.Exists(clang) || whLib == null)
        {
            SendProgress(false, "", "", 100);
            SendState();
            SendToast("קוד המוד נשמר, אך Windhawk לא נמצאה לקימפול.");
            return;
        }

        SendProgress(true, $"התקנת {id}", "מקמפל לקובץ DLL...", 60);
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

        var (ok, errLog) = await Task.Run(() =>
        {
            var psi = new ProcessStartInfo(clang, args.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi)!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit(60000);
            return (p.ExitCode == 0 && File.Exists(dllPath), err);
        });

        if (!ok)
        {
            SendProgress(true, $"שגיאת קימפול ב-{id}", "הקימפול נכשל", 0, errLog);
            SendState();
            return;
        }

        SendProgress(true, $"התקנת {id}", "רושם הגדרות ומפעיל ברקע...", 90);
        using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
        var oldLib = modKey.GetValue("LibraryFileName")?.ToString();
        if (!string.IsNullOrEmpty(oldLib) && oldLib != dllName)
        {
            try { File.Delete(Path.Combine(_engineMods64Dir, oldLib)); } catch { }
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
        SendProgress(false, "", "", 100);
        SendState();
        SendToast($"המוד {id} הותקן והופעל בהצלחה!");
    }

    private void RestartWindhawkTray()
    {
        var exe = Path.Combine(_whInstallDir, "windhawk.exe");
        if (!File.Exists(exe)) return;
        try { Process.Start(new ProcessStartInfo(exe, "-restart -tray-only") { UseShellExecute = false, CreateNoWindow = true }); }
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

            var heMod = _settingsHe?[id];
            var heFields = heMod?["fields"];
            var presets = heMod?["presets"]?.DeepClone() ?? new JsonArray();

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

                var hf = heFields?[f.Key];
                var labelName = hf?["name"]?.GetValue<string>() ?? f.Name;
                var labelDesc = hf?["desc"]?.GetValue<string>() ?? f.Desc;
                var heOpts = hf?["options"];

                var opts = new JsonArray();
                foreach (var o in f.Options)
                {
                    var olbl = heOpts?[o.Val]?.GetValue<string>() ?? o.Label;
                    opts.Add(new JsonObject { ["val"] = o.Val, ["label"] = olbl });
                }

                settingsArr.Add(new JsonObject
                {
                    ["key"] = f.Key,
                    ["name"] = labelName,
                    ["desc"] = labelDesc,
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
                ["settings"] = settingsArr,
                ["presets"] = presets
            });
        }
        catch { SendToast("לא ניתן לטעון פרטים למוד זה."); }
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

    private async Task ExportModZipAsync(string id)
    {
        using var sfd = new SaveFileDialog { Filter = "Offline Mod ZIP (*.zip)|*.zip", FileName = $"{id}-offline.zip" };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        try
        {
            SendToast($"מכין חבילת ZIP עבור {id}...");
            var localSrc = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
            var code = File.Exists(localSrc)
                ? await File.ReadAllTextAsync(localSrc, Encoding.UTF8)
                : await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");

            if (File.Exists(sfd.FileName)) File.Delete(sfd.FileName);
            using var zip = ZipFile.Open(sfd.FileName, ZipArchiveMode.Create);
            var entry = zip.CreateEntry($"ModsSource/{id}.wh.cpp");
            using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                await w.WriteAsync(code);

            using var mk = Registry.LocalMachine.OpenSubKey($@"{RegModsRoot}\{id}");
            var lib = mk?.GetValue("LibraryFileName")?.ToString();
            if (!string.IsNullOrEmpty(lib))
            {
                var dllPath = Path.Combine(_engineMods64Dir, lib);
                if (File.Exists(dllPath)) zip.CreateEntryFromFile(dllPath, $"Engine64/{lib}");
            }
            SendToast($"המוד {id} יוצא ל-ZIP בהצלחה!");
        }
        catch
        {
            SendToast($"שגיאה בייצוא {id} ל-ZIP.");
        }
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
        if (File.Exists(bakFile)) { File.Copy(bakFile, enFile, true); SendToast("השפה המקורית שוחזרה!"); }
        else SendToast("לא נמצא גיבוי לשחזור.");
    }

    private async Task InstallWindhawkAsync()
    {
        try
        {
            SendProgress(true, "התקנת Windhawk", "מוריד את קובץ ההתקנה הרשמי...", 40);
            var tmp = Path.Combine(Path.GetTempPath(), "windhawk_setup.exe");
            var bytes = await _http.GetByteArrayAsync(WindhawkSetupUrl);
            await File.WriteAllBytesAsync(tmp, bytes);
            SendProgress(true, "התקנת Windhawk", "מפעיל את אשף ההתקנה...", 90);
            Process.Start(new ProcessStartInfo(tmp) { UseShellExecute = true });
            SendProgress(false, "", "", 100);
            SendToast("אשף ההתקנה נפתח. בסיום לחץ 'רענן קטלוג'.");
        }
        catch (Exception ex) { SendProgress(true, "שגיאה", "הורדת Windhawk נכשלה", 0, ex.Message); }
    }

    private void SetupNetfreeCert()
    {
        try
        {
            var sb = new StringBuilder();
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly);
            foreach (var cert in store.Certificates)
            {
                if (cert.Subject.Contains("NetFree", StringComparison.OrdinalIgnoreCase) ||
                    cert.Issuer.Contains("NetFree", StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("-----BEGIN CERTIFICATE-----");
                    sb.AppendLine(Convert.ToBase64String(cert.RawData, Base64FormattingOptions.InsertLineBreaks));
                    sb.AppendLine("-----END CERTIFICATE-----");
                }
            }
            if (sb.Length == 0) { SendToast("לא נמצאה תעודת NetFree מותקנת במחשב."); return; }
            File.WriteAllText(Path.Combine(_whDataDir, "netfree-ca-bundle.pem"), sb.ToString(), Encoding.ASCII);
            SendState();
            SendToast("תעודת נטפרי הוגדרה בהצלחה עבור Windhawk!");
        }
        catch { SendToast("שגיאה בייצוא תעודת נטפרי."); }
    }

    private void DisableAllMods()
    {
        using var root = Registry.LocalMachine.OpenSubKey(RegModsRoot, writable: true);
        if (root != null)
        {
            foreach (var name in root.GetSubKeyNames())
            {
                using var mk = root.OpenSubKey(name, writable: true);
                mk?.SetValue("Disabled", 1, RegistryValueKind.DWord);
                mk?.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
            }
        }
        RestartWindhawkTray();
        SendState();
        SendToast("כל המודים הושבתו זמנית.");
    }

    private void RestartExplorer()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { p.Kill(); } catch { }
        }
        Process.Start("explorer.exe");
        SendToast("סייר הקבצים הופעל מחדש.");
    }

    private void ExportBackup()
    {
        using var sfd = new SaveFileDialog { Filter = "JSON Backup (*.json)|*.json", FileName = $"windhawk-backup-{DateTime.Now:yyyyMMdd}.json" };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        var backup = new JsonObject();
        using var root = Registry.LocalMachine.OpenSubKey(RegModsRoot);
        if (root != null)
        {
            foreach (var id in root.GetSubKeyNames())
            {
                using var mk = root.OpenSubKey(id);
                using var sk = mk?.OpenSubKey("Settings");
                var sets = new JsonObject();
                if (sk != null)
                {
                    foreach (var vn in sk.GetValueNames()) sets[vn] = sk.GetValue(vn)?.ToString();
                }
                backup[id] = new JsonObject
                {
                    ["disabled"] = Convert.ToInt32(mk?.GetValue("Disabled") ?? 0),
                    ["settings"] = sets
                };
            }
        }
        File.WriteAllText(sfd.FileName, backup.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        SendToast("הגיבוי נשמר בהצלחה!");
    }

    private void ImportBackup()
    {
        using var ofd = new OpenFileDialog { Filter = "JSON Backup (*.json)|*.json" };
        if (ofd.ShowDialog() != DialogResult.OK) return;
        var backup = JsonNode.Parse(File.ReadAllText(ofd.FileName, Encoding.UTF8))?.AsObject();
        if (backup == null) return;

        foreach (var kv in backup)
        {
            var id = kv.Key;
            var sets = kv.Value?["settings"]?.AsObject();
            if (sets != null) SaveModSettings(id, sets);
            var dis = kv.Value?["disabled"]?.GetValue<int>() ?? 0;
            ToggleMod(id, dis == 0);
        }
        SendToast("הגיבוי שוחזר בהצלחה!");
    }

    private void ExportOfflinePack()
    {
        using var sfd = new SaveFileDialog { Filter = "Offline Mod Pack (*.zip)|*.zip", FileName = "windhawk-offline-pack.zip" };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        if (File.Exists(sfd.FileName)) File.Delete(sfd.FileName);
        using var zip = ZipFile.Open(sfd.FileName, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(_modsSourceDir, "*.wh.cpp"))
            zip.CreateEntryFromFile(file, $"ModsSource/{Path.GetFileName(file)}");
        foreach (var dll in Directory.GetFiles(_engineMods64Dir, "*.dll"))
            zip.CreateEntryFromFile(dll, $"Engine64/{Path.GetFileName(dll)}");

        SendToast("חבילת האופליין יוצאה בהצלחה!");
    }

    private async Task InstallLocalModAsync()
    {
        using var ofd = new OpenFileDialog { Filter = "Windhawk Mod or Pack (*.wh.cpp;*.zip)|*.wh.cpp;*.zip" };
        if (ofd.ShowDialog() != DialogResult.OK) return;

        if (ofd.FileName.EndsWith(".wh.cpp", StringComparison.OrdinalIgnoreCase))
        {
            var code = await File.ReadAllTextAsync(ofd.FileName, Encoding.UTF8);
            var id = Regex.Match(code, @"//\s*@id\s+([^\r\n]+)").Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(id)) id = Path.GetFileNameWithoutExtension(ofd.FileName).Replace(".wh", "");
            await InstallAndCompileModAsync(id, code);
        }
        else if (ofd.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(ofd.FileName);
            int count = 0;
            foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".wh.cpp", StringComparison.OrdinalIgnoreCase)))
            {
                using var r = new StreamReader(entry.Open(), Encoding.UTF8);
                var code = await r.ReadToEndAsync();
                var id = Path.GetFileName(entry.FullName).Replace(".wh.cpp", "");
                await InstallAndCompileModAsync(id, code);
                count++;
            }
            SendToast($"הותקנו {count} מודים מחבילת האופליין!");
        }
    }

    private async Task CheckAppUpdateAsync()
    {
        try
        {
            var raw = await _http.GetStringAsync(LatestReleaseApi);
            var rel = JsonNode.Parse(raw);
            var tag = rel?["tag_name"]?.GetValue<string>()?.TrimStart('v') ?? AppVersion;
            if (tag == AppVersion) SendToast($"התוכנה מעודכנת (v{AppVersion}).");
            else SendToast($"זמינה גרסה חדשה: v{tag} ב-GitHub Releases!");
        }
        catch { SendToast("לא ניתן לבדוק עדכונים כרגע."); }
    }
}
