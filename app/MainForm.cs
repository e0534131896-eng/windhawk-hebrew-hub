using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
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
    private const string ElevatedTaskName = "WindhawkHebrewHubElevated";

    private readonly WebView2 _webView = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(25) };
    private readonly SemaphoreSlim _catalogLock = new(1, 1);
    private readonly string _appConfigPath;
    private readonly bool _isWin11 = Environment.OSVersion.Version.Build >= 22000;
    private readonly string _osArch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();

    private string _whInstallDir = "";
    private string _whDataDir = "";
    private string _modsSourceDir = "";
    private string _engineModsDir = "";
    private string _engineMods32Dir = "";
    private bool _isPortable = false;

    private string _updateMode = "silent";
    private string _themeMode = "system";
    private bool _autoUpdateApp = false;
    private string _customWhPath = "";
    private bool _isInstalling = false;

    private JsonNode? _catalog;
    private JsonNode? _settingsHe;

    public MainForm()
    {
        Text = $"Windhawk בעברית — מנהל המודים v{AppVersion}";
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 800);
        Size = new Size(Math.Min(1200, wa.Width - 40), Math.Min(780, wa.Height - 40));
        MinimumSize = new Size(Math.Min(880, wa.Width - 40), Math.Min(560, wa.Height - 40));
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);

        _http.DefaultRequestHeaders.UserAgent.ParseAdd("WindhawkHebrewHub/1.0");
        var cfgDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindhawkHebrewHub");
        Directory.CreateDirectory(cfgDir);
        _appConfigPath = Path.Combine(cfgDir, "config.json");
        LoadAppConfig();
        ResolveWindhawkPaths();

        _webView.Dock = DockStyle.Fill;
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
    }

    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void ResolveWindhawkPaths()
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(_customWhPath)) candidates.Add(_customWhPath);

        try
        {
            using var u1 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Windhawk");
            var loc = u1?.GetValue("InstallLocation")?.ToString();
            if (!string.IsNullOrWhiteSpace(loc)) candidates.Add(loc);
        }
        catch { }

        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windhawk"));

        _whInstallDir = candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "windhawk.exe")))
                        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk");

        var portableData = Path.Combine(_whInstallDir, "Data");
        _isPortable = File.Exists(Path.Combine(_whInstallDir, "windhawk.ini")) && Directory.Exists(portableData);
        _whDataDir = _isPortable ? portableData : @"C:\ProgramData\Windhawk";

        var archSub = _osArch == "arm64" ? "arm64" : "64";
        _modsSourceDir = Path.Combine(_whDataDir, "ModsSource");
        _engineModsDir = Path.Combine(_whDataDir, "Engine", "Mods", archSub);
        _engineMods32Dir = Path.Combine(_whDataDir, "Engine", "Mods", "32");
    }

    private void LoadAppConfig()
    {
        try
        {
            if (File.Exists(_appConfigPath))
            {
                var cfg = JsonNode.Parse(File.ReadAllText(_appConfigPath, Encoding.UTF8));
                _updateMode = cfg?["updateMode"]?.GetValue<string>() ?? "silent";
                _themeMode = cfg?["themeMode"]?.GetValue<string>() ?? "system";
                _autoUpdateApp = cfg?["autoUpdateApp"]?.GetValue<bool>() ?? false;
                _customWhPath = cfg?["customWhPath"]?.GetValue<string>() ?? "";
            }
        }
        catch { }
    }

    private void SaveAppConfig()
    {
        var cfg = new JsonObject
        {
            ["updateMode"] = _updateMode,
            ["themeMode"] = _themeMode,
            ["autoUpdateApp"] = _autoUpdateApp,
            ["customWhPath"] = _customWhPath
        };
        File.WriteAllText(_appConfigPath, cfg.ToJsonString(), Encoding.UTF8);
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
        var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindhawkHebrewHub", "WebView2");
        Directory.CreateDirectory(userData);
        var env = await CoreWebView2Environment.CreateAsync(null, userData);
        await _webView.EnsureCoreWebView2Async(env);

        _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        _webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        _webView.CoreWebView2.WebMessageReceived += async (_, e) => await HandleMessageAsync(e.TryGetWebMessageAsString());

        _catalog = JsonNode.Parse(ReadEmbedded("all-mods-he.json"));
        _settingsHe = JsonNode.Parse(ReadEmbedded("settings-he.json"));
        _webView.NavigateToString(ReadEmbedded("index.html"));

        CleanupUnusedDlls();
        _ = StartupRefreshAsync();
    }

    private void CleanupUnusedDlls()
    {
        if (!Directory.Exists(_engineModsDir)) return;
        try
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var root = Registry.LocalMachine.OpenSubKey(RegModsRoot);
            if (root != null)
            {
                foreach (var id in root.GetSubKeyNames())
                {
                    using var mk = root.OpenSubKey(id);
                    var lib = mk?.GetValue("LibraryFileName")?.ToString();
                    if (!string.IsNullOrEmpty(lib)) active.Add(lib);
                }
            }
            foreach (var f in Directory.GetFiles(_engineModsDir, "*_*_*.dll"))
            {
                if (!active.Contains(Path.GetFileName(f)))
                {
                    try { File.Delete(f); } catch { }
                }
            }
        }
        catch { }
    }

    private async Task StartupRefreshAsync()
    {
        await _catalogLock.WaitAsync();
        try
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

            // Always refresh live mod versions from Windhawk official catalog on startup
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
            }
            catch { }
        }
        finally { _catalogLock.Release(); }

        SendState();

        var updatesCount = CountAvailableUpdates();
        if (updatesCount > 0)
        {
            if (_updateMode == "auto" && IsElevated()) await UpdateAllAsync();
            else if (_updateMode == "notify") SendToast($"נמצאו {updatesCount} עדכונים למודים מותקנים!");
        }

        if (_autoUpdateApp) await CheckAppUpdateAsync(silentIfLatest: true);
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
                    compiled = !string.IsNullOrEmpty(lib) && (File.Exists(Path.Combine(_engineModsDir, lib)) || File.Exists(Path.Combine(_engineMods32Dir, lib)));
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

    private void SendJson(JsonObject payload)
    {
        if (InvokeRequired) { BeginInvoke(() => SendJson(payload)); return; }
        _webView.CoreWebView2?.PostWebMessageAsJson(payload.ToJsonString());
    }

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
            ["themeMode"] = _themeMode,
            ["autoUpdateApp"] = _autoUpdateApp,
            ["isWin11"] = _isWin11,
            ["osArch"] = _osArch,
            ["isElevated"] = IsElevated(),
            ["isPortable"] = _isPortable,
            ["whInstallDir"] = _whInstallDir,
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

    private bool EnsureElevated(string reason)
    {
        if (IsElevated()) return true;
        var res = MessageBox.Show(
            $"פעולה זו ({reason}) דורשת הרשאות מנהל.\nהאם להפעיל מחדש את התוכנה כמנהל כעת?",
            "נדרשות הרשאות מנהל",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button1,
            MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
        if (res == DialogResult.Yes)
        {
            try
            {
                var exe = Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(exe))
                {
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                    Application.Exit();
                }
            }
            catch { SendToast("הרשאות המנהל בוטלו על ידי המשתמש."); }
        }
        return false;
    }

    private async Task HandleMessageAsync(string raw)
    {
        var msg = JsonNode.Parse(raw);
        var action = msg?["action"]?.GetValue<string>();
        var id = msg?["id"]?.GetValue<string>() ?? "";

        switch (action)
        {
            case "getState": SendState(); break;
            case "syncCatalog": await SyncLiveVersionsAsync(); break;
            case "installMod":
                if (!string.IsNullOrEmpty(id) && EnsureElevated("התקנת מוד")) await InstallAndCompileModAsync(id);
                break;
            case "toggleMod":
                if (!string.IsNullOrEmpty(id) && EnsureElevated("שינוי מצב מוד")) ToggleMod(id, msg?["enabled"]?.GetValue<bool>() ?? true);
                break;
            case "removeMod":
                if (!string.IsNullOrEmpty(id) && EnsureElevated("הסרת מוד")) RemoveMod(id);
                break;
            case "getModDetails": if (!string.IsNullOrEmpty(id)) await SendModDetailsAsync(id); break;
            case "saveModSettings":
                if (!string.IsNullOrEmpty(id) && EnsureElevated("שמירת הגדרות מוד")) SaveModSettings(id, msg?["settings"]?.AsObject());
                break;
            case "updateAll":
                if (EnsureElevated("עדכון מודים")) await UpdateAllAsync();
                break;
            case "setUpdateMode":
                _updateMode = msg?["mode"]?.GetValue<string>() ?? "silent";
                SaveAppConfig(); SendState(); SendToast("הגדרת העדכונים נשמרה.");
                break;
            case "setThemeMode":
                _themeMode = msg?["mode"]?.GetValue<string>() ?? "system";
                SaveAppConfig(); SendState();
                break;
            case "setAutoUpdateApp":
                _autoUpdateApp = msg?["enabled"]?.GetValue<bool>() ?? false;
                SaveAppConfig(); SendState();
                break;
            case "selectWhFolder": SelectWhFolder(); break;
            case "exportModZip":
                if (!string.IsNullOrEmpty(id)) await ExportModZipAsync(id, msg?["includeSettings"]?.GetValue<bool>() ?? false);
                break;
            case "installHebrewUi": if (EnsureElevated("התקנת תרגום עברית")) InstallHebrewUi(); break;
            case "restoreHebrewUi": if (EnsureElevated("שחזור שפת מקור")) RestoreHebrewUi(); break;
            case "installWindhawk": await InstallWindhawkAsync(); break;
            case "setupNetfreeCert": if (EnsureElevated("הגדרת תעודת נטפרי")) SetupNetfreeCert(); break;
            case "setupNoUac": SetupNoUacTask(); break;
            case "disableAllMods": if (EnsureElevated("השבתת כל המודים")) DisableAllMods(); break;
            case "restartExplorer": RestartExplorer(); break;
            case "exportBackup": ExportBackup(); break;
            case "importBackup": if (EnsureElevated("שחזור גיבוי")) await ImportBackupAsync(); break;
            case "exportOfflinePack": ExportOfflinePack(); break;
            case "installLocalMod": if (EnsureElevated("התקנה מקובץ")) await InstallLocalModAsync(); break;
            case "checkAppUpdate": await CheckAppUpdateAsync(silentIfLatest: false); break;
            case "installAppUpdate": await InstallAppUpdateAsync(); break;
            case "openWindhawk":
                var exe = Path.Combine(_whInstallDir, "windhawk.exe");
                if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                else SendToast("windhawk.exe לא נמצא בתיקיית Windhawk.");
                break;
        }
    }

    private void SelectWhFolder()
    {
        using var fbd = new FolderBrowserDialog { Description = "בחר את תיקיית Windhawk (שבה נמצא windhawk.exe)" };
        if (fbd.ShowDialog() != DialogResult.OK) return;
        if (!File.Exists(Path.Combine(fbd.SelectedPath, "windhawk.exe")))
        {
            SendToast("windhawk.exe לא נמצא בתיקייה שנבחרה.");
            return;
        }
        _customWhPath = fbd.SelectedPath;
        SaveAppConfig();
        ResolveWindhawkPaths();
        SendState();
        SendToast("תיקיית Windhawk עודכנה!");
    }

    private async Task SyncLiveVersionsAsync()
    {
        SendToast("מרענן קטלוג מול השרת...");
        await _catalogLock.WaitAsync();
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
            SendToast("הקטלוג רוענן בהצלחה!");
        }
        catch { SendToast("שגיאה בחיבור לשרת העדכונים."); }
        finally { _catalogLock.Release(); }
    }

    private string? FindWindhawkLib(string archFolder)
    {
        var engineRoot = Path.Combine(_whInstallDir, "Engine");
        if (!Directory.Exists(engineRoot)) return null;
        foreach (var dir in Directory.GetDirectories(engineRoot).OrderByDescending(d => d))
        {
            var lib = Path.Combine(dir, archFolder, "windhawk.lib");
            if (File.Exists(lib)) return lib;
        }
        return null;
    }

    private async Task InstallAndCompileModAsync(string id, string? localCode = null, bool keepProgress = false)
    {
        if (_isInstalling && !keepProgress) { SendToast("אנא המתן לסיום ההתקנה הנוכחית."); return; }
        _isInstalling = true;
        try
        {
            Directory.CreateDirectory(_modsSourceDir);
            Directory.CreateDirectory(_engineModsDir);

            if (!keepProgress) SendProgress(true, $"התקנת {id}", "מוריד קוד מקור מהשרת...", 20);
            var code = localCode ?? await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");
            var srcPath = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
            await File.WriteAllTextAsync(srcPath, code, new UTF8Encoding(false));

            await CompileAndRegisterModAsync(id, code, keepProgress);
        }
        catch (Exception ex)
        {
            SendProgress(true, $"שגיאה בהתקנת {id}", "ההתקנה נכשלה", 0, ex.Message);
        }
        finally { if (!keepProgress) _isInstalling = false; }
    }

    private async Task CompileAndRegisterModAsync(string id, string code, bool keepProgress = false)
    {
        var ver = Regex.Match(code, @"//\s*@version\s+([^\r\n]+)").Groups[1].Value.Trim();
        if (string.IsNullOrEmpty(ver)) ver = "1.0";

        var archMeta = Regex.Match(code, @"//\s*@architecture\s+([^\r\n]+)").Groups[1].Value.Trim().ToLowerInvariant();
        var includes = Regex.Matches(code, @"//\s*@include\s+([^\r\n]+)").Select(m => m.Groups[1].Value.Trim()).ToArray();
        var excludes = Regex.Matches(code, @"//\s*@exclude\s+([^\r\n]+)").Select(m => m.Groups[1].Value.Trim()).ToArray();
        var compOpts = Regex.Match(code, @"//\s*@compilerOptions\s+([^\r\n]+)").Groups[1].Value.Trim();

        var clang = Path.Combine(_whInstallDir, "Compiler", "bin", "clang++.exe");
        var is32Only = archMeta == "x86";
        var targetArch = is32Only ? "i686-w64-mingw32" : (_osArch == "arm64" ? "aarch64-w64-mingw32" : "x86_64-w64-mingw32");
        var libFolder = is32Only ? "32" : (_osArch == "arm64" ? "arm64" : "64");
        var whLib = FindWindhawkLib(libFolder);
        var outDir = is32Only ? _engineMods32Dir : _engineModsDir;
        Directory.CreateDirectory(outDir);

        var srcPath = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");

        if (!File.Exists(clang) || whLib == null)
        {
            if (!keepProgress) SendProgress(false, "", "", 100);
            SendState();
            SendToast("קוד המוד נשמר, אך Windhawk לא נמצאה לקימפול.");
            return;
        }

        if (!keepProgress) SendProgress(true, $"התקנת {id}", "מקמפל לקובץ DLL...", 60);
        var rand = Random.Shared.Next(100000, 999999);
        var dllName = $"{id}_{ver}_{rand}.dll";
        var dllPath = Path.Combine(outDir, dllName);

        var (ok, errLog) = await RunClangCompileAsync(clang, targetArch, id, ver, compOpts, dllPath, srcPath, whLib);

        // Dual compile 32-bit for universal (@include *) mods if 32-bit lib exists
        if (ok && !is32Only && string.IsNullOrEmpty(archMeta) && includes.Any(i => i == "*"))
        {
            var whLib32 = FindWindhawkLib("32");
            if (whLib32 != null)
            {
                Directory.CreateDirectory(_engineMods32Dir);
                _ = await RunClangCompileAsync(clang, "i686-w64-mingw32", id, ver, compOpts, Path.Combine(_engineMods32Dir, dllName), srcPath, whLib32);
            }
        }

        if (!ok)
        {
            var friendlyErr = errLog.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) || errLog.Contains("Access is denied", StringComparison.OrdinalIgnoreCase)
                ? "הגישה נחסמה (ייתכן שהאנטי-וירוס חוסם יצירת קובץ DLL או שחסרות הרשאות).\n\n" + errLog
                : errLog;
            SendProgress(true, $"שגיאת קימפול ב-{id}", "הקימפול נכשל", 0, friendlyErr);
            SendState();
            return;
        }

        if (!keepProgress) SendProgress(true, $"התקנת {id}", "רושם הגדרות ומפעיל ברקע...", 90);
        using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
        var oldLib = modKey.GetValue("LibraryFileName")?.ToString();
        if (!string.IsNullOrEmpty(oldLib) && oldLib != dllName)
        {
            try { File.Delete(Path.Combine(outDir, oldLib)); } catch { }
        }

        modKey.SetValue("LibraryFileName", dllName, RegistryValueKind.String);
        modKey.SetValue("Disabled", 0, RegistryValueKind.DWord);
        modKey.SetValue("Include", string.Join("|", includes), RegistryValueKind.String);
        modKey.SetValue("Exclude", string.Join("|", excludes), RegistryValueKind.String);
        modKey.SetValue("Architecture", is32Only ? "x86" : (_osArch == "arm64" ? "arm64" : "x86-64"), RegistryValueKind.String);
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
        if (!keepProgress)
        {
            SendProgress(false, "", "", 100);
            SendState();
            SendToast($"המוד {id} הותקן! (בהפעלה ראשונה ייתכנו כמה שניות לטעינת סימנים ממיקרוסופט)");
        }
    }

    private static async Task<(bool ok, string err)> RunClangCompileAsync(
        string clang, string target, string id, string ver, string compOpts, string dllPath, string srcPath, string whLib)
    {
        var args = new StringBuilder();
        args.Append($"-std=c++23 -target {target} ");
        args.Append("-DUNICODE -D_UNICODE -DWINVER=0x0A00 -D_WIN32_WINNT=0x0A00 ");
        args.Append("-D_WIN32_IE=0x0A00 -DNTDDI_VERSION=0x0A000008 -D__USE_MINGW_ANSI_STDIO=0 ");
        args.Append($"-DWH_MOD -DWH_MOD_ID=L\\\"{id}\\\" -DWH_MOD_VERSION=L\\\"{ver}\\\" ");
        args.Append("-include windhawk_api.h -Wno-pragma-pack -Wno-pragma-system-header-outside-header ");
        args.Append($"-shared -O2 {compOpts} -o \"{dllPath}\" -x c++ \"{srcPath}\" -x none \"{whLib}\"");

        return await Task.Run(() =>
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

        for (int i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i];
            var top = Regex.Match(rawLine, @"^-\s+([A-Za-z0-9_]+):\s*(.*)$");
            if (top.Success)
            {
                if (cur != null && cur.Type != "skip") list.Add(cur);
                inOptions = false;
                var rawVal = top.Groups[2].Value.Trim();
                var def = rawVal.Trim('"', '\'');
                var type = (def == "true" || def == "false") ? "bool"
                         : (!rawVal.StartsWith("\"") && !rawVal.StartsWith("'") && int.TryParse(def, out _)) ? "int"
                         : "string";

                // Skip complex nested list/object YAML blocks (e.g. controlStyles:, styleConstants: [""])
                if (rawVal.StartsWith("[") || (string.IsNullOrEmpty(rawVal) && i + 1 < lines.Length && Regex.IsMatch(lines[i + 1], @"^\s+-\s+")))
                    type = "skip";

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
                if (cur.Type != "int") cur = cur with { Type = "select" };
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
                    ["type"] = f.Options.Count > 0 ? "select" : f.Type,
                    ["valueType"] = f.Type,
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
        var local = Path.Combine(_modsSourceDir, $"{id}.wh.cpp");
        var schemaMap = File.Exists(local)
            ? ParseSettingsSchema(File.ReadAllText(local, Encoding.UTF8)).ToDictionary(f => f.Key, f => f.Type)
            : new Dictionary<string, string>();

        using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
        using var setKey = modKey.CreateSubKey("Settings");

        foreach (var kv in settings)
        {
            var val = kv.Value?.ToString() ?? "";
            schemaMap.TryGetValue(kv.Key, out var expectedType);

            if (expectedType == "bool" || (expectedType == null && (val == "true" || val == "false")))
                setKey.SetValue(kv.Key, val == "true" ? 1 : 0, RegistryValueKind.DWord);
            else if (expectedType == "int" && int.TryParse(val, out var iv))
                setKey.SetValue(kv.Key, iv, RegistryValueKind.DWord);
            else
                setKey.SetValue(kv.Key, val, RegistryValueKind.String);
        }

        modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
        SendToast("ההגדרות נשמרו והוחלו מיד ב-Windhawk!");
    }

    private async Task ExportModZipAsync(string id, bool includeSettings)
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
                var dllPath = Path.Combine(_engineModsDir, lib);
                if (File.Exists(dllPath)) zip.CreateEntryFromFile(dllPath, $"Engine64/{lib}");
            }

            if (includeSettings && mk != null)
            {
                using var sk = mk.OpenSubKey("Settings");
                if (sk != null)
                {
                    var dump = ExportRegKeyRecursive(sk);
                    var se = zip.CreateEntry("settings.json");
                    using var sw = new StreamWriter(se.Open(), new UTF8Encoding(false));
                    await sw.WriteAsync(dump.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            SendToast($"המוד {id} יוצא ל-ZIP בהצלחה!");
        }
        catch { SendToast($"שגיאה בייצוא {id} ל-ZIP."); }
    }

    private async Task UpdateAllAsync()
    {
        if (_isInstalling) { SendToast("התקנה כבר רצה כעת."); return; }
        _isInstalling = true;
        try
        {
            var installed = GetInstalledMods();
            var mods = _catalog?["mods"]?.AsArray();
            if (mods == null) return;
            var toUpdate = mods.Where(m =>
            {
                var id = m?["id"]?.GetValue<string>();
                var ver = m?["version"]?.GetValue<string>();
                return id != null && ver != null && installed.TryGetValue(id, out var info) && info["version"]?.ToString() != ver;
            }).ToList();

            if (toUpdate.Count == 0) { SendToast("כל המודים המותקנים מעודכנים."); return; }

            for (int i = 0; i < toUpdate.Count; i++)
            {
                var id = toUpdate[i]!["id"]!.GetValue<string>();
                var pct = (int)((i + 1) * 100.0 / toUpdate.Count);
                SendProgress(true, $"מעדכן מודים ({i + 1} מתוך {toUpdate.Count})", $"מעדכן את {id}...", pct);
                await InstallAndCompileModAsync(id, keepProgress: true);
            }
            SendProgress(false, "", "", 100);
            SendState();
            SendToast($"עודכנו וקומפלו {toUpdate.Count} מודים!");
        }
        finally { _isInstalling = false; }
    }

    private void InstallHebrewUi()
    {
        var locales = Path.Combine(_whInstallDir, "UI", "resources", "app", "extensions", "windhawk", "webview", "locales");
        if (Directory.Exists(Path.Combine(locales, "he")))
        {
            SendToast("בגרסה זו של Windhawk כבר יש עברית מובנית בהגדרות התוכנה!");
            return;
        }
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
            var seen = new HashSet<string>();
            foreach (var loc in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
            {
                using var store = new X509Store(StoreName.Root, loc);
                store.Open(OpenFlags.ReadOnly);
                foreach (var cert in store.Certificates)
                {
                    if ((cert.Subject.Contains("NetFree", StringComparison.OrdinalIgnoreCase) ||
                         cert.Issuer.Contains("NetFree", StringComparison.OrdinalIgnoreCase)) && seen.Add(cert.Thumbprint))
                    {
                        sb.AppendLine("-----BEGIN CERTIFICATE-----");
                        sb.AppendLine(Convert.ToBase64String(cert.RawData, Base64FormattingOptions.InsertLineBreaks));
                        sb.AppendLine("-----END CERTIFICATE-----");
                    }
                }
            }
            if (sb.Length == 0) { SendToast("לא נמצאה תעודת NetFree מותקנת במחשב."); return; }
            Directory.CreateDirectory(_whDataDir);
            File.WriteAllText(Path.Combine(_whDataDir, "netfree-ca-bundle.pem"), sb.ToString(), Encoding.ASCII);
            SendState();
            SendToast("תעודת נטפרי הוגדרה בהצלחה עבור Windhawk!");
        }
        catch { SendToast("שגיאה בייצוא תעודת נטפרי."); }
    }

    private void SetupNoUacTask()
    {
        if (!EnsureElevated("יצירת משימה לפתיחה ללא UAC")) return;
        try
        {
            var exe = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exe)) return;

            var psi = new ProcessStartInfo("schtasks.exe",
                $"/Create /TN \"{ElevatedTaskName}\" /TR \"\\\"{exe}\\\"\" /SC ONCE /ST 00:00 /RL HIGHEST /F")
            { UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            p.WaitForExit();

            if (p.ExitCode == 0)
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var batPath = Path.Combine(desktop, "Windhawk בעברית (ללא UAC).cmd");
                File.WriteAllText(batPath, $"@echo off\r\nschtasks /Run /TN \"{ElevatedTaskName}\" >nul 2>&1\r\n", Encoding.ASCII);
                SendToast("נוצר קיצור דרך בשולחן העבודה לפתיחה מיידית ללא UAC!");
            }
            else SendToast("יצירת המשימה נכשלה.");
        }
        catch { SendToast("שגיאה בהגדרת פתיחה ללא UAC."); }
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

    private static JsonObject ExportRegKeyRecursive(RegistryKey key)
    {
        var obj = new JsonObject();
        var vals = new JsonObject();
        foreach (var vn in key.GetValueNames())
        {
            var kind = key.GetValueKind(vn);
            var v = key.GetValue(vn);
            vals[vn] = new JsonObject
            {
                ["kind"] = kind == RegistryValueKind.DWord ? "dword" : "string",
                ["val"] = v?.ToString() ?? ""
            };
        }
        obj["values"] = vals;

        var subs = new JsonObject();
        foreach (var sn in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(sn);
            if (sub != null) subs[sn] = ExportRegKeyRecursive(sub);
        }
        obj["subkeys"] = subs;
        return obj;
    }

    private static void ImportRegKeyRecursive(RegistryKey key, JsonObject obj)
    {
        if (obj["values"] is JsonObject vals)
        {
            foreach (var kv in vals)
            {
                var kind = kv.Value?["kind"]?.GetValue<string>() ?? "string";
                var val = kv.Value?["val"]?.GetValue<string>() ?? "";
                if (kind == "dword" && int.TryParse(val, out var iv))
                    key.SetValue(kv.Key, iv, RegistryValueKind.DWord);
                else
                    key.SetValue(kv.Key, val, RegistryValueKind.String);
            }
        }
        if (obj["subkeys"] is JsonObject subs)
        {
            foreach (var kv in subs)
            {
                if (kv.Value is JsonObject subObj)
                {
                    using var sk = key.CreateSubKey(kv.Key);
                    ImportRegKeyRecursive(sk, subObj);
                }
            }
        }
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
                backup[id] = new JsonObject
                {
                    ["disabled"] = Convert.ToInt32(mk?.GetValue("Disabled") ?? 0),
                    ["settingsTree"] = sk != null ? ExportRegKeyRecursive(sk) : new JsonObject()
                };
            }
        }
        File.WriteAllText(sfd.FileName, backup.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        SendToast("הגיבוי המלא נשמר בהצלחה!");
    }

    private async Task ImportBackupAsync()
    {
        using var ofd = new OpenFileDialog { Filter = "JSON Backup (*.json)|*.json" };
        if (ofd.ShowDialog() != DialogResult.OK) return;
        var backup = JsonNode.Parse(File.ReadAllText(ofd.FileName, Encoding.UTF8))?.AsObject();
        if (backup == null) return;

        var installed = GetInstalledMods();
        foreach (var kv in backup)
        {
            var id = kv.Key;
            if (!installed.ContainsKey(id))
            {
                await InstallAndCompileModAsync(id);
            }

            if (kv.Value?["settingsTree"] is JsonObject tree)
            {
                using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{id}");
                using var setKey = modKey.CreateSubKey("Settings");
                ImportRegKeyRecursive(setKey, tree);
                modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
            }
            var dis = kv.Value?["disabled"]?.GetValue<int>() ?? 0;
            ToggleMod(id, dis == 0);
        }
        SendState();
        SendToast("הגיבוי שוחזר במלואו!");
    }

    private void ExportOfflinePack()
    {
        if (!Directory.Exists(_modsSourceDir)) { SendToast("לא נמצאו מודים מותקנים."); return; }
        using var sfd = new SaveFileDialog { Filter = "Offline Mod Pack (*.zip)|*.zip", FileName = "windhawk-offline-pack.zip" };
        if (sfd.ShowDialog() != DialogResult.OK) return;

        if (File.Exists(sfd.FileName)) File.Delete(sfd.FileName);
        using var zip = ZipFile.Open(sfd.FileName, ZipArchiveMode.Create);
        foreach (var file in Directory.GetFiles(_modsSourceDir, "*.wh.cpp"))
            zip.CreateEntryFromFile(file, $"ModsSource/{Path.GetFileName(file)}");
        if (Directory.Exists(_engineModsDir))
        {
            foreach (var dll in Directory.GetFiles(_engineModsDir, "*.dll"))
                zip.CreateEntryFromFile(dll, $"Engine64/{Path.GetFileName(dll)}");
        }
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
            string? singleId = null;
            foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".wh.cpp", StringComparison.OrdinalIgnoreCase)))
            {
                using var r = new StreamReader(entry.Open(), Encoding.UTF8);
                var code = await r.ReadToEndAsync();
                var id = Path.GetFileName(entry.FullName).Replace(".wh.cpp", "");
                singleId = id;
                await InstallAndCompileModAsync(id, code);
                count++;
            }
            var settingsEntry = zip.GetEntry("settings.json");
            if (settingsEntry != null && count == 1 && singleId != null)
            {
                using var sr = new StreamReader(settingsEntry.Open(), Encoding.UTF8);
                var tree = JsonNode.Parse(await sr.ReadToEndAsync())?.AsObject();
                if (tree != null)
                {
                    using var modKey = Registry.LocalMachine.CreateSubKey($@"{RegModsRoot}\{singleId}");
                    using var setKey = modKey.CreateSubKey("Settings");
                    ImportRegKeyRecursive(setKey, tree);
                    modKey.SetValue("SettingsChangeTime", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds(), RegistryValueKind.DWord);
                }
            }
            SendToast($"הותקנו {count} מודים מחבילת האופליין!");
        }
    }

    private async Task<(bool hasUpdate, string latestTag, string? downloadUrl)> FetchLatestReleaseAsync()
    {
        var raw = await _http.GetStringAsync(LatestReleaseApi);
        var rel = JsonNode.Parse(raw);
        var tagStr = rel?["tag_name"]?.GetValue<string>()?.TrimStart('v') ?? AppVersion;
        Version.TryParse(AppVersion, out var curV);
        Version.TryParse(tagStr, out var remV);
        var hasUpd = curV != null && remV != null ? remV > curV : tagStr != AppVersion;

        string? exeUrl = null;
        if (rel?["assets"] is JsonArray assets)
        {
            foreach (var a in assets)
            {
                var name = a?["name"]?.GetValue<string>();
                if (name != null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = a?["browser_download_url"]?.GetValue<string>();
                    break;
                }
            }
        }
        return (hasUpd, tagStr, exeUrl);
    }

    private async Task CheckAppUpdateAsync(bool silentIfLatest)
    {
        try
        {
            var (hasUpd, latestTag, exeUrl) = await FetchLatestReleaseAsync();
            if (!hasUpd)
            {
                if (!silentIfLatest) SendToast($"התוכנה מעודכנת (v{AppVersion}).");
                return;
            }
            if (_autoUpdateApp && !string.IsNullOrEmpty(exeUrl))
            {
                await DownloadAndReplaceExeAsync(exeUrl, latestTag);
            }
            else
            {
                SendJson(new JsonObject { ["type"] = "appUpdateAvailable", ["version"] = latestTag });
                SendToast($"זמינה גרסה חדשה: v{latestTag}!");
            }
        }
        catch { if (!silentIfLatest) SendToast("לא ניתן לבדוק עדכונים כרגע."); }
    }

    private async Task InstallAppUpdateAsync()
    {
        try
        {
            var (hasUpd, latestTag, exeUrl) = await FetchLatestReleaseAsync();
            if (!hasUpd || string.IsNullOrEmpty(exeUrl)) { SendToast("התוכנה כבר מעודכנת."); return; }
            await DownloadAndReplaceExeAsync(exeUrl, latestTag);
        }
        catch { SendToast("שגיאה בהורדת עדכון התוכנה."); }
    }

    private async Task DownloadAndReplaceExeAsync(string url, string tag)
    {
        var curExe = Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrEmpty(curExe)) return;

        SendProgress(true, $"עדכון תוכנה ל-v{tag}", "מוריד את הגרסה החדשה...", 50);
        var tmpExe = Path.Combine(Path.GetTempPath(), "WindhawkHebrewHub_new.exe");
        var bytes = await _http.GetByteArrayAsync(url);
        await File.WriteAllBytesAsync(tmpExe, bytes);

        var cmdPath = Path.Combine(Path.GetTempPath(), "whh_selfupdate.cmd");
        var pid = Environment.ProcessId;
        var script = $"@echo off\r\n:wait\r\ntasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul\r\nif not errorlevel 1 (timeout /t 1 /nobreak >nul & goto wait)\r\ncopy /y \"{tmpExe}\" \"{curExe}\" >nul\r\nstart \"\" \"{curExe}\"\r\ndel \"{tmpExe}\" >nul 2>&1\r\ndel \"%~f0\"\r\n";
        await File.WriteAllTextAsync(cmdPath, script, Encoding.ASCII);

        var needAdmin = curExe.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase) && !IsElevated();
        Process.Start(new ProcessStartInfo(cmdPath)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            Verb = needAdmin ? "runas" : ""
        });
        Application.Exit();
    }
}
