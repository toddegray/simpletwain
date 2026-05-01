// SPDX-License-Identifier: MIT
using System;
using System.Windows.Forms;

namespace SimpleTwain.Samples.WinForms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}
