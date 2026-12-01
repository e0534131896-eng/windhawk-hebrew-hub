using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace WindhawkHebrewHub;

internal static class Program
{
    private static Mutex? _mutex;

    [STAThread]
    static void Main()
    {
        _mutex = new Mutex(true, @"Local\WindhawkHebrewHub_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "התוכנה 'Windhawk בעברית' כבר פתוחה ברקע.",
                "Windhawk בעברית",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button1,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            return;
        }

        ApplicationConfiguration.Initialize();

        try
        {
            var ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
            if (string.IsNullOrWhiteSpace(ver)) throw new Exception("Missing WebView2");
        }
        catch
        {
            var res = MessageBox.Show(
                "רכיב Microsoft Edge WebView2 אינו מותקן במחשב זה (נדרש ב-Windows 10 ישנים).\nהאם לפתוח את דף ההורדה הרשמי של מיקרוסופט?",
                "חסר רכיב תצוגה",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button1,
                MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign);
            if (res == DialogResult.Yes)
            {
                Process.Start(new ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
            }
            return;
        }

        Application.Run(new MainForm());
        GC.KeepAlive(_mutex);
    }
}
