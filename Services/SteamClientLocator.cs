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
                var normalized = Normalize(fromCurrentUser.Replace('/', '\\'));
                if (normalized != null)
                {
                    return normalized;
                }
            }

            var installPath = ReadRegistryValue(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (!string.IsNullOrEmpty(installPath))
            {
                var normalized = Normalize(Path.Combine(installPath, "steam.exe"));
                if (normalized != null)
                {
                    return normalized;
                }
            }

            return Normalize(DefaultPath);
        }

        // The registry sources disagree on casing and separators, and the resolved path is
        // stored in every patched game's play action - an unnormalized flip between sources
        // would rewrite the whole library.
        private static string Normalize(string path)
        {
            try
            {
                return File.Exists(path) ? Path.GetFullPath(path) : null;
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Failed to normalize path {path}.");
                return null;
            }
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
