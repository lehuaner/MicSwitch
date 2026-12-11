using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MicSwitch.Services
{
    /// <summary>
    ///     Makes the Task Scheduler startup entry visible in Task Manager's "Startup apps" list.
    ///     The Startup-folder shortcut is preferred; a per-user Run value is also written as a
    ///     fallback because some locked-down profiles deny writes to the Startup folder.
    /// </summary>
    internal static class StartupShortcutService
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static readonly IFluentLog Log = typeof(StartupShortcutService).PrepareLogger();

        public static void Ensure(string taskName, string executablePath)
        {
            if (string.IsNullOrWhiteSpace(taskName) || string.IsNullOrWhiteSpace(executablePath))
            {
                return;
            }

            if (!EnsureStartupShortcut(taskName, executablePath))
            {
                EnsureRunValue(taskName);
            }
        }

        public static void Remove(string taskName)
        {
            if (string.IsNullOrWhiteSpace(taskName))
            {
                return;
            }

            RemoveStartupShortcut(taskName);
            RemoveRunValue(taskName);
        }

        private static bool EnsureStartupShortcut(string taskName, string executablePath)
        {
            try
            {
                var startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                Directory.CreateDirectory(startupFolder);
                var shortcutPath = Path.Combine(startupFolder, $"{taskName}.lnk");
                var schtasksPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

                // WScript.Shell refuses to overwrite a shortcut that was created by another
                // integrity level. Replacing it first keeps the update path consistent.
                try
                {
                    if (File.Exists(shortcutPath))
                    {
                        File.Delete(shortcutPath);
                    }
                }
                catch (Exception e)
                {
                    Log.Warn("Failed to replace existing startup shortcut", e);
                }

                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    Log.Warn("WScript.Shell is not available; cannot create startup shortcut");
                    return false;
                }

                object shell = null;
                object shortcut = null;
                try
                {
                    dynamic dynamicShell = Activator.CreateInstance(shellType);
                    shell = dynamicShell;
                    dynamic dynamicShortcut = dynamicShell.CreateShortcut(shortcutPath);
                    shortcut = dynamicShortcut;

                    dynamicShortcut.TargetPath = schtasksPath;
                    dynamicShortcut.Arguments = $"/run /tn \"{taskName}\"";
                    dynamicShortcut.WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty;
                    dynamicShortcut.IconLocation = $"{executablePath},0";
                    dynamicShortcut.Description = $"{taskName} 开机启动";
                    dynamicShortcut.WindowStyle = 7;
                    dynamicShortcut.Save();
                    Log.Debug(() => $"Created startup shortcut {shortcutPath} for task {taskName}");
                    return true;
                }
                finally
                {
                    ReleaseComObject(shortcut);
                    ReleaseComObject(shell);
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to create startup shortcut", e);
                return false;
            }
        }

        private static void EnsureRunValue(string taskName)
        {
            try
            {
                var schtasksPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
                key?.SetValue(
                    taskName,
                    $"\"{schtasksPath}\" /run /tn \"{taskName}\"",
                    RegistryValueKind.String);
                Log.Debug(() => $"Registered startup Run value {taskName}");
            }
            catch (Exception e)
            {
                Log.Warn("Failed to register startup Run value", e);
            }
        }

        private static void RemoveStartupShortcut(string taskName)
        {
            try
            {
                var shortcutPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                    $"{taskName}.lnk");

                if (File.Exists(shortcutPath))
                {
                    File.Delete(shortcutPath);
                    Log.Debug(() => $"Removed startup shortcut {shortcutPath}");
                }
            }
            catch (Exception e)
            {
                Log.Warn("Failed to remove startup shortcut", e);
            }
        }

        private static void RemoveRunValue(string taskName)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue(taskName, throwOnMissingValue: false);
                Log.Debug(() => $"Removed startup Run value {taskName}");
            }
            catch (Exception e)
            {
                Log.Warn("Failed to remove startup Run value", e);
            }
        }

        private static void ReleaseComObject(object comObject)
        {
            if (comObject == null)
            {
                return;
            }

            try
            {
                if (Marshal.IsComObject(comObject))
                {
                    Marshal.FinalReleaseComObject(comObject);
                }
            }
            catch
            {
                // Ignore COM cleanup races
            }
        }
    }
}
