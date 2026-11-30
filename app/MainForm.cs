using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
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

namespace WindhawkHebrewHub;

public class MainForm : Form
{
    private const string RemoteModsJsonUrl = "https://raw.githubusercontent.com/e0534131896-eng/windhawk-hebrew-hub/main/mods-he.json";
    private const string WindhawkCatalogUrl = "https://mods.windhawk.net/catalog.json";

    private readonly WebView2 _webView = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _modsDir;
    private JsonNode? _catalog;

    public MainForm()
    {
        Text = "Windhawk בעברית — מנהל המודים";
        Size = new Size(1120, 740);
        MinimumSize = new Size(880, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);

        _modsDir = ResolveModsDir();
        _webView.Dock = DockStyle.Fill;
        Controls.Add(_webView);

        Load += async (_, _) => await InitAsync();
    }

    private static string ResolveModsDir()
    {
        var std = @"C:\ProgramData\Windhawk\ModsSource";
        if (Directory.Exists(std)) return std;
        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk", "Data", "ModsSource");
        if (Directory.Exists(pf)) return pf;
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

    private Dictionary<string, string> GetInstalledMods()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(_modsDir)) return map;

        foreach (var file in Directory.GetFiles(_modsDir, "*.wh.cpp"))
        {
            var id = Path.GetFileName(file).Replace(".wh.cpp", "", StringComparison.OrdinalIgnoreCase);
            var ver = "?";
            foreach (var line in File.ReadLines(file).Take(25))
            {
                var m = Regex.Match(line, @"//\s*@version\s+([^\r\n]+)");
                if (m.Success) { ver = m.Groups[1].Value.Trim(); break; }
            }
            map[id] = ver;
        }
        return map;
    }

    private void SendState()
    {
        var mods = _catalog?["mods"] ?? new JsonArray();
        var payload = new JsonObject
        {
            ["type"] = "state",
            ["mods"] = mods.DeepClone(),
            ["installed"] = JsonSerializer.SerializeToNode(GetInstalledMods()),
            ["modsDir"] = _modsDir
        };
        _webView.CoreWebView2?.PostWebMessageAsJson(payload.ToJsonString());
    }

    private void SendToast(string msg)
    {
        var payload = new JsonObject { ["type"] = "toast", ["message"] = msg };
        _webView.CoreWebView2?.PostWebMessageAsJson(payload.ToJsonString());
    }

    private async Task HandleMessageAsync(string raw)
    {
        var msg = JsonNode.Parse(raw);
        var action = msg?["action"]?.GetValue<string>();
        switch (action)
        {
            case "getState":
                SendState();
                break;

            case "syncCatalog":
                await SyncLiveVersionsAsync();
                break;

            case "installMod":
                var id = msg?["id"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(id)) await InstallModAsync(id);
                break;

            case "removeMod":
                var rid = msg?["id"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(rid))
                {
                    var p = Path.Combine(_modsDir, $"{rid}.wh.cpp");
                    if (File.Exists(p)) File.Delete(p);
                    SendState();
                    SendToast($"המוד {rid} הוסר.");
                }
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
                var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windhawk", "windhawk.exe");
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
                    var id = m?["id"]?.GetValue<string>();
                    if (id == null) continue;
                    var ver = live[id]?["metadata"]?["version"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(ver)) m!["version"] = ver;
                }
            }
            SendState();
            SendToast("הקטלוג עודכן בהצלחה!");
        }
        catch
        {
            SendToast("שגיאה בחיבור לשרת העדכונים.");
        }
    }

    private async Task InstallModAsync(string id)
    {
        SendToast($"מוריד את {id}...");
        try
        {
            var code = await _http.GetStringAsync($"https://mods.windhawk.net/mods/{id}.wh.cpp");
            await File.WriteAllTextAsync(Path.Combine(_modsDir, $"{id}.wh.cpp"), code, new UTF8Encoding(false));
            SendState();
            SendToast($"המוד {id} הותקן! פתח את Windhawk לקומפילציה.");
        }
        catch
        {
            SendToast($"שגיאה בהורדת {id}.");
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
            if (id != null && ver != null && installed.TryGetValue(id, out var cur) && cur != ver)
            {
                await InstallModAsync(id);
                count++;
            }
        }
        SendToast(count > 0 ? $"עודכנו {count} מודים!" : "כל המודים המותקנים מעודכנים.");
    }

    private void InstallHebrewUi()
    {
        var locales = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Windhawk", "UI", "resources", "app", "extensions", "windhawk", "webview", "locales");
        var enFile = Path.Combine(locales, "en", "translation.json");
        var bakFile = Path.Combine(locales, "en", "translation.json.bak");
        if (!File.Exists(enFile)) { SendToast("לא נמצאה תיקיית השפות של Windhawk."); return; }
        if (!File.Exists(bakFile)) File.Copy(enFile, bakFile, true);
        File.WriteAllText(enFile, ReadEmbedded("translation.json"), new UTF8Encoding(false));
        SendToast("התרגום לעברית הותקן! סגור ופתח את Windhawk.");
    }

    private void RestoreHebrewUi()
    {
        var locales = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Windhawk", "UI", "resources", "app", "extensions", "windhawk", "webview", "locales");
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
