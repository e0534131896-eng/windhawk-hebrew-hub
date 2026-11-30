using System;
using System.Windows.Forms;

namespace WindhawkHebrewHub;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
