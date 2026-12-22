// SPDX-License-Identifier: BSD-3-Clause

using System;
using System.IO;
using Microsoft.UI.Xaml;
using RadiusXtract.ViewModels;

namespace RadiusXtract;

public partial class App : Application
{
    private Window? _window;
    public Window? MainWindow => _window;

    public App()
    {
        this.InitializeComponent();

        // Log all unhandled exceptions into %LocalAppData%\RadiusXtract
        this.UnhandledException += (s, e) => WriteCrashLog("crash_log.txt", e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            _window = new MainWindow();
            _window.Activate();
        }
        catch (Exception ex)
        {
            WriteCrashLog("crash_log_startup.txt", ex);
            throw;
        }
    }

    private static void WriteCrashLog(string fileName, Exception ex)
    {
        try
        {
            Directory.CreateDirectory(SettingsViewModel.DataDirectoryPath);
            string logPath = Path.Combine(SettingsViewModel.DataDirectoryPath, fileName);
            string body = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] Exception: {ex.Message}\nStack Trace:\n{ex.StackTrace}\n";
            File.WriteAllText(logPath, body);
        }
        catch
        {
            // Swallow secondary logging failures during crash handling
        }
    }
}
