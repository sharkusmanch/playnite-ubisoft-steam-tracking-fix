using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using UbisoftSteamTrackingFix.Services;

namespace UbisoftSteamTrackingFix
{
    public class UbisoftSteamTrackingFixPlugin : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private static readonly Guid SteamLibraryPluginId = Guid.Parse("cb91dfc9-b977-43bf-8e70-55f46e410fab");

        private const string MenuTitle = "Ubisoft-on-Steam Tracking Fix";
        private const string MenuSection = "@Ubisoft-on-Steam Tracking Fix";

        /// <summary>
        /// Name of the play action this plugin owns. Actions are identified by it so applying
        /// twice replaces rather than duplicates, and so revert only touches our own work.
        /// </summary>
        private const string ActionName = "Steam (Ubisoft Connect tracked)";

        /// <summary>
        /// The delay only has to outlast the bootstrap window: Steam starts the game executable,
        /// it registers with Ubisoft Connect and exits, and Connect relaunches the real game.
        /// Once the delay expires Playnite polls until a process appears, so the relaunched
        /// process is the one that gets tracked.
        /// </summary>
        private const int InitialTrackingDelayMs = 30000;

        private const int TrackingFrequencyMs = 2000;

        public override Guid Id { get; } = Guid.Parse("8f4c2b1a-9d3e-4f7a-b6c5-1e2d3f4a5b6c");

        public UbisoftSteamTrackingFixPlugin(IPlayniteAPI api) : base(api)
        {
            Properties = new GenericPluginProperties { HasSettings = false };
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            yield return new MainMenuItem
            {
                Description = "Apply folder tracking to Ubisoft games in Steam library",
                MenuSection = MenuSection,
                Action = _ => Apply()
            };

            yield return new MainMenuItem
            {
                Description = "Revert (restore Steam plugin play actions)",
                MenuSection = MenuSection,
                Action = _ => Revert()
            };
        }

        private void Apply()
        {
            try
            {
                var steamExe = SteamClientLocator.GetSteamExePath();
                if (steamExe == null)
                {
                    PlayniteApi.Dialogs.ShowErrorMessage("Could not locate steam.exe.", MenuTitle);
                    return;
                }

                var patched = new List<string>();
                var notInstalled = 0;

                using (PlayniteApi.Database.BufferedUpdate())
                {
                    foreach (var game in GetSteamGames())
                    {
                        try
                        {
                            if (!game.IsInstalled || string.IsNullOrWhiteSpace(game.InstallDirectory))
                            {
                                notInstalled++;
                                continue;
                            }

                            if (!UbisoftConnectDetector.IsUbisoftConnectGame(game.InstallDirectory))
                            {
                                continue;
                            }

                            game.GameActions = BuildActions(game, steamExe);
                            game.IncludeLibraryPluginAction = false;
                            PlayniteApi.Database.Games.Update(game);
                            patched.Add(game.Name);
                        }
                        catch (Exception e)
                        {
                            logger.Error(e, $"Failed to apply tracking fix to {game.Name}.");
                        }
                    }
                }

                logger.Info($"Applied tracking fix to {patched.Count} game(s).");
                PlayniteApi.Dialogs.ShowMessage(BuildApplyReport(patched, notInstalled), MenuTitle);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to apply tracking fix.");
                PlayniteApi.Dialogs.ShowErrorMessage(e.Message, MenuTitle);
            }
        }

        private void Revert()
        {
            try
            {
                var reverted = new List<string>();

                using (PlayniteApi.Database.BufferedUpdate())
                {
                    foreach (var game in GetSteamGames())
                    {
                        try
                        {
                            if (game.GameActions?.Any(a => a.Name == ActionName) != true)
                            {
                                continue;
                            }

                            game.GameActions = WithoutOwnAction(game);
                            game.IncludeLibraryPluginAction = true;
                            PlayniteApi.Database.Games.Update(game);
                            reverted.Add(game.Name);
                        }
                        catch (Exception e)
                        {
                            logger.Error(e, $"Failed to revert tracking fix for {game.Name}.");
                        }
                    }
                }

                logger.Info($"Reverted tracking fix on {reverted.Count} game(s).");
                PlayniteApi.Dialogs.ShowMessage(BuildRevertReport(reverted), MenuTitle);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to revert tracking fix.");
                PlayniteApi.Dialogs.ShowErrorMessage(e.Message, MenuTitle);
            }
        }

        private List<Game> GetSteamGames()
        {
            // Materialized so the collection isn't enumerated while it is being updated.
            return PlayniteApi.Database.Games.Where(g => g.PluginId == SteamLibraryPluginId).ToList();
        }

        private ObservableCollection<GameAction> BuildActions(Game game, string steamExe)
        {
            var actions = WithoutOwnAction(game);
            actions.Insert(0, CreateTrackedAction(steamExe));
            return actions;
        }

        private ObservableCollection<GameAction> WithoutOwnAction(Game game)
        {
            var actions = new ObservableCollection<GameAction>();
            if (game.GameActions == null)
            {
                return actions;
            }

            foreach (var action in game.GameActions.Where(a => a.Name != ActionName))
            {
                actions.Add(action);
            }

            return actions;
        }

        /// <summary>
        /// Reproduces the Steam plugin's own launch, but as a File action so that Playnite
        /// expands variables in the arguments. Playnite skips variable expansion on the path of
        /// URL actions, so a steam:// action would ship "{GameId}" to Steam verbatim.
        /// </summary>
        private GameAction CreateTrackedAction(string steamExe)
        {
            return new GameAction
            {
                Name = ActionName,
                Type = GameActionType.File,
                Path = steamExe,
                Arguments = "-silent \"steam://rungameid/{GameId}\"",
                IsPlayAction = true,
                TrackingMode = TrackingMode.Directory,
                TrackingPath = "{InstallDir}",
                InitialTrackingDelay = InitialTrackingDelayMs,
                TrackingFrequency = TrackingFrequencyMs
            };
        }

        private static string BuildApplyReport(List<string> patched, int notInstalled)
        {
            var report = new StringBuilder();
            if (patched.Count == 0)
            {
                report.Append("No installed Steam games needed the fix.");
            }
            else
            {
                report.AppendLine($"Applied folder tracking (+{InitialTrackingDelayMs / 1000}s initial delay) to {patched.Count} game(s):");
                report.AppendLine();
                report.Append(string.Join(Environment.NewLine, patched));
            }

            if (notInstalled > 0)
            {
                report.AppendLine();
                report.AppendLine();
                report.Append($"{notInstalled} Steam game(s) were skipped because they are not installed. Run this again after installing a Ubisoft title.");
            }

            return report.ToString();
        }

        private static string BuildRevertReport(List<string> reverted)
        {
            if (reverted.Count == 0)
            {
                return "No games were using the tracking fix.";
            }

            return $"Reverted {reverted.Count} game(s):" +
                Environment.NewLine + Environment.NewLine +
                string.Join(Environment.NewLine, reverted);
        }
    }
}
