using Microsoft.Win32;
using Playnite.SDK;
using System;
using System.IO;

namespace UbisoftSteamTrackingFix.Services
{
    public static class SteamClientLocator
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private const string DefaultPath = @"C:\Program Files (x86)\Steam\steam.exe";

        /// <summary>
        /// Resolves steam.exe, or null when Steam cannot be located.
        /// </summary>
        public static string GetSteamExePath()
        {
            var fromCurrentUser = ReadRegistryValue(Registry.CurrentUser, @"Software\Valve\Steam", "SteamExe");
            if (!string.IsNullOrEmpty(fromCurrentUser))
            {
                var normalized = fromCurrentUser.Replace('/', '\\');
                if (File.Exists(normalized))
                {
                    return normalized;
                }
            }

            var installPath = ReadRegistryValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (!string.IsNullOrEmpty(installPath))
            {
                var candidate = Path.Combine(installPath, "steam.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return File.Exists(DefaultPath) ? DefaultPath : null;
        }

        private static string ReadRegistryValue(RegistryKey hive, string subKey, string valueName)
        {
            try
            {
                using (var key = hive.OpenSubKey(subKey))
                {
                    return key?.GetValue(valueName) as string;
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Failed to read {subKey}\\{valueName}.");
                return null;
            }
        }
    }
}
