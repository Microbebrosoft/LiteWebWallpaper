using System;
using System.IO;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LiteWebWallpaper
{
    internal sealed class AppSettings
    {
        public string WallpaperPath;
        public bool MouseInteraction;
        public bool AutoPauseFullscreen;
        public bool AutoPauseMaximized;
        public int FpsLimit;
        public int MonitorIndex; // -1 = Primary, -2 = All monitors, >= 0 = Screen index
        public bool MuteAudio;
        public bool TrustedWallpaperWarningAccepted;

        private readonly string _filePath;

        public AppSettings(string filePath)
        {
            _filePath = filePath;
            WallpaperPath = @"wallpapers\interactive_demo\index.html";
            MouseInteraction = true;
            AutoPauseFullscreen = true;
            AutoPauseMaximized = true;
            FpsLimit = 60;
            MonitorIndex = -1;
            MuteAudio = true;
        }

        public static AppSettings LoadOrCreate(string baseDir)
        {
            string path = Path.Combine(baseDir, "config.ini");
            AppSettings settings = new AppSettings(path);

            if (!File.Exists(path))
            {
                settings.Save();
                return settings;
            }

            try
            {
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";") || line.StartsWith("["))
                        continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    if (key.Equals("WallpaperPath", StringComparison.OrdinalIgnoreCase))
                        settings.WallpaperPath = val;
                    else if (key.Equals("MouseInteraction", StringComparison.OrdinalIgnoreCase))
                        settings.MouseInteraction = ParseBool(val, true);
                    else if (key.Equals("AutoPauseFullscreen", StringComparison.OrdinalIgnoreCase))
                        settings.AutoPauseFullscreen = ParseBool(val, true);
                    else if (key.Equals("AutoPauseMaximized", StringComparison.OrdinalIgnoreCase))
                        settings.AutoPauseMaximized = ParseBool(val, true);
                    else if (key.Equals("FpsLimit", StringComparison.OrdinalIgnoreCase))
                        settings.FpsLimit = ParseInt(val, 60);
                    else if (key.Equals("MonitorIndex", StringComparison.OrdinalIgnoreCase))
                        settings.MonitorIndex = ParseInt(val, -1);
                    else if (key.Equals("MuteAudio", StringComparison.OrdinalIgnoreCase))
                        settings.MuteAudio = ParseBool(val, true);
                    else if (key.Equals("TrustedWallpaperWarningAccepted", StringComparison.OrdinalIgnoreCase))
                        settings.TrustedWallpaperWarningAccepted = ParseBool(val, false);
                }
            }
            catch
            {
            }

            if (settings.FpsLimit != 0 && settings.FpsLimit != 30 && settings.FpsLimit != 60) settings.FpsLimit = 60;
            if (settings.MonitorIndex < -2) settings.MonitorIndex = -1;
            return settings;
        }

        public void Save()
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("; LiteWebWallpaper - portable configuration");
                sb.AppendLine("[General]");
                sb.AppendLine("WallpaperPath=" + (WallpaperPath ?? ""));
                sb.AppendLine("MouseInteraction=" + (MouseInteraction ? "true" : "false"));
                sb.AppendLine("AutoPauseFullscreen=" + (AutoPauseFullscreen ? "true" : "false"));
                sb.AppendLine("AutoPauseMaximized=" + (AutoPauseMaximized ? "true" : "false"));
                sb.AppendLine("FpsLimit=" + FpsLimit.ToString());
                sb.AppendLine("MonitorIndex=" + MonitorIndex.ToString());
                sb.AppendLine("MuteAudio=" + (MuteAudio ? "true" : "false"));
                sb.AppendLine("TrustedWallpaperWarningAccepted=" + (TrustedWallpaperWarningAccepted ? "true" : "false"));
                string temp = _filePath + ".tmp";
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));
                File.Move(temp, _filePath, true);
            }
            catch (Exception ex)
            {
                Log.Write("Save settings: " + ex.Message);
            }
        }

        public string ResolveWallpaperPath(string baseDir)
        {
            if (string.IsNullOrEmpty(WallpaperPath))
                return string.Empty;

            if (IsExternalUrl(WallpaperPath))
                return WallpaperPath;

            if (Path.IsPathRooted(WallpaperPath))
                return WallpaperPath;

            return Path.GetFullPath(Path.Combine(baseDir, WallpaperPath));
        }

        public static bool IsExternalUrl(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            return value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        // Do not probe UNC paths (SMB can leak NetNTLM) or mapped network drives.
        public static bool IsLocalFilePath(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || IsExternalUrl(value) || !Path.IsPathFullyQualified(value))
                return false;
            try
            {
                string full = Path.GetFullPath(value);
                string root = Path.GetPathRoot(full);
                if (full.StartsWith(@"\\", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
                    return false;
                return new DriveInfo(root).DriveType != DriveType.Network;
            }
            catch
            {
                return false;
            }
        }

        public string MakePortablePath(string fullPath, string baseDir)
        {
            if (string.IsNullOrEmpty(fullPath) || IsExternalUrl(fullPath))
                return fullPath;

            try
            {
                string normBase = Path.GetFullPath(baseDir).TrimEnd('\\') + "\\";
                string normFull = Path.GetFullPath(fullPath);
                if (normFull.StartsWith(normBase, StringComparison.OrdinalIgnoreCase))
                    return normFull.Substring(normBase.Length);
            }
            catch
            {
            }
            return fullPath;
        }

        private static bool ParseBool(string val, bool def)
        {
            bool res;
            if (bool.TryParse(val, out res)) return res;
            if (val == "1") return true;
            if (val == "0") return false;
            return def;
        }

        private static int ParseInt(string val, int def)
        {
            int res;
            return int.TryParse(val, out res) ? res : def;
        }
    }

    internal static class AutostartManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppValueName = "LiteWebWallpaper";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(AppValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = Application.ExecutablePath;
                        key.SetValue(AppValueName, "\"" + exePath + "\"", RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(AppValueName, false);
                    }
                }
            }
            catch
            {
            }
        }

        public static void SyncPathIfEnabled()
        {
            if (IsEnabled())
                SetEnabled(true);
        }
    }
}
