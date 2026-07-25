using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;

namespace UbisoftSteamTrackingFix.Services
{
    /// <summary>
    /// Identifies Steam-installed games that hand off to Ubisoft Connect, by inspecting
    /// the install folder rather than trusting publisher metadata.
    /// </summary>
    public static class UbisoftConnectDetector
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private static readonly string[] InstallerMarkers =
        {
            "UbisoftConnectInstaller.exe",
            "UplayInstaller.exe",
            "UbisoftGameLauncherInstaller.exe"
        };

        private static readonly string[] LoaderPrefixes =
        {
            "uplay_r1_loader",
            "upc_r2_loader"
        };

        /// <summary>
        /// Depth of the loader DLL search, relative to the install folder. Loaders live either
        /// in the game root or a level or two down (bin\, Binaries\Win64\); bounding the walk
        /// keeps this cheap on installs with thousands of asset files.
        /// </summary>
        private const int LoaderSearchDepth = 2;

        public static bool IsUbisoftConnectGame(string installDirectory)
        {
            if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
            {
                return false;
            }

            foreach (var marker in InstallerMarkers)
            {
                if (File.Exists(Path.Combine(installDirectory, marker)))
                {
                    return true;
                }
            }

            foreach (var directory in EnumerateDirectories(installDirectory, LoaderSearchDepth))
            {
                if (ContainsLoaderLibrary(directory))
                {
                    return true;
                }
            }

            return false;
        }

        // Matched by name rather than a search pattern: Windows wildcard matching also
        // considers 8.3 short names, which makes "*.dll" patterns match more than they look like.
        private static bool IsLoaderLibrary(string fileName)
        {
            if (!fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            foreach (var prefix in LoaderPrefixes)
            {
                if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<string> EnumerateDirectories(string root, int depth)
        {
            yield return root;

            if (depth <= 0)
            {
                yield break;
            }

            List<string> children;
            try
            {
                children = new List<string>(Directory.EnumerateDirectories(root));
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Failed to enumerate subdirectories of {root}.");
                yield break;
            }

            foreach (var child in children)
            {
                foreach (var directory in EnumerateDirectories(child, depth - 1))
                {
                    yield return directory;
                }
            }
        }

        // Streamed rather than materialized: game folders can hold tens of thousands of files,
        // and the first loader match ends the scan.
        private static bool ContainsLoaderLibrary(string directory)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    if (IsLoaderLibrary(Path.GetFileName(file)))
                    {
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, $"Failed to enumerate files in {directory}.");
            }

            return false;
        }
    }
}
