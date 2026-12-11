// Where the app keeps its data, its tiny log, and the Start-with-Windows entry.
using System;
using System.IO;
using Microsoft.Win32;

namespace NobsCursorCloak
{
    internal static class AppPaths
    {
        public const string ProductName = "Nobs CursorCloak";

        /// <summary>%LOCALAPPDATA%\Nobs CursorCloak, or NOBS_CURSORCLOAK_DATA (tests).</summary>
        public static string DataDir
        {
            get
            {
                string overridden = Environment.GetEnvironmentVariable("NOBS_CURSORCLOAK_DATA");
                string dir = !string.IsNullOrEmpty(overridden)
                    ? overridden
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SettingsFile { get { return Path.Combine(DataDir, "settings.json"); } }
        public static string LogFile { get { return Path.Combine(DataDir, "cursorcloak.log"); } }
    }

    /// <summary>A short log (a few lines per session), kept under 256 KB.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private const long MaxBytes = 256 * 1024;

        public static void Line(string text)
        {
            try
            {
                lock (Gate)
                {
                    string file = AppPaths.LogFile;
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = file + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(file, old);
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
                }
            }
            catch
            {
                // Logging must never stop the app.
            }
        }
    }

    /// <summary>Start with Windows: a value under HKCU\...\Run that starts the app in the tray.</summary>
    internal static class Autostart
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "Nobs CursorCloak";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey, false))
                {
                    return key != null && key.GetValue(ValueName) != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void Set(bool enabled, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (key == null) return;
                    if (enabled) key.SetValue(ValueName, "\"" + exePath + "\" --background");
                    else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception e)
            {
                Log.Line("Could not change Start with Windows: " + e.Message);
            }
        }
    }
}
