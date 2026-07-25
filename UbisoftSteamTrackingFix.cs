using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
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

        private readonly object _sweepLock = new object();
        private bool _sweepRunning;
        private bool _sweepPending;
        private bool _autoApplyDisabled;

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
                Action = _ => ApplyInteractive()
            };

            yield return new MainMenuItem
            {
                Description = "Revert (restore Steam plugin play actions)",
                MenuSection = MenuSection,
                Action = _ => Revert()
            };
        }

        // Startup and library updates keep the library correct without anyone having to
        // remember the menu; game installs catch the common single-game case immediately.
        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            // Off the UI thread: the first sweep stats every installed Steam game's folder.
            RunDetached("startup");
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            // Detached for the same reason, and because Playnite's own startup library update
            // lands here while the startup sweep may still be running.
            RunDetached("library update");
        }

        public override void OnGameInstalled(OnGameInstalledEventArgs args)
        {
            var game = args?.Game;
            if (game == null || game.PluginId != SteamLibraryPluginId)
            {
                return;
            }

            try
            {
                lock (_sweepLock)
                {
                    if (_autoApplyDisabled)
                    {
                        return;
                    }

                    // A sweep in flight covers this game too; don't write the same game twice.
                    if (_sweepRunning)
                    {
                        _sweepPending = true;
                        return;
                    }
                }

                var steamExe = SteamClientLocator.GetSteamExePath();
                if (steamExe == null)
                {
                    logger.Warn($"Cannot check newly installed {game.Name}, steam.exe not found.");
                    return;
                }

                var outcome = TryApply(game, steamExe);
                if (outcome == ApplyOutcome.Patched)
                {
                    logger.Info($"Applied tracking fix to newly installed {game.Name}.");
                }
                else
                {
                    // Distinguishes "not a Ubisoft game" from "install directory wasn't ready yet",
                    // which is otherwise indistinguishable from the plugin doing nothing at all.
                    logger.Debug($"Newly installed {game.Name}: {outcome}.");
                }
            }
            catch (Exception e)
            {
                logger.Error(e, $"Failed to apply tracking fix to newly installed {game.Name}.");
            }
        }

        private void RunDetached(string trigger)
        {
            Task.Run(() =>
            {
                try
                {
                    Sweep(trigger, automatic: true);
                }
                catch (Exception e)
                {
                    // An unobserved task exception is discarded silently, so nothing would reach the log.
                    logger.Error(e, $"Sweep ({trigger}) failed.");
                }
            });
        }

        private void ApplyInteractive()
        {
            try
            {
                var steamExe = SteamClientLocator.GetSteamExePath();
                if (steamExe == null)
                {
                    PlayniteApi.Dialogs.ShowErrorMessage("Could not locate steam.exe.", MenuTitle);
                    return;
                }

                lock (_sweepLock)
                {
                    _autoApplyDisabled = false;
                }

                var result = Sweep("menu", automatic: false);
                PlayniteApi.Dialogs.ShowMessage(BuildApplyReport(result), MenuTitle);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to apply tracking fix.");
                PlayniteApi.Dialogs.ShowErrorMessage(e.Message, MenuTitle);
            }
        }

        private SweepResult Sweep(string trigger, bool automatic)
        {
            lock (_sweepLock)
            {
                if (automatic && _autoApplyDisabled)
                {
                    logger.Info($"Sweep ({trigger}) skipped, auto-apply disabled until Apply is run again.");
                    return new SweepResult { Skipped = true };
                }

                if (_sweepRunning)
                {
                    // Coalesce rather than drop: the running sweep snapshotted the library before
                    // whatever triggered this one, so simply returning would lose that work.
                    _sweepPending = true;
                    logger.Info($"Sweep ({trigger}) coalesced into the sweep already running.");
                    return new SweepResult { Skipped = true };
                }

                _sweepRunning = true;
            }

            try
            {
                SweepResult result;
                var pass = trigger;
                while (true)
                {
                    lock (_sweepLock)
                    {
                        _sweepPending = false;
                    }

                    result = SweepOnce(pass);

                    lock (_sweepLock)
                    {
                        if (!_sweepPending)
                        {
                            return result;
                        }
                    }

                    pass = trigger + " (coalesced)";
                }
            }
            finally
            {
                lock (_sweepLock)
                {
                    _sweepRunning = false;
                }
            }
        }

        private SweepResult SweepOnce(string trigger)
        {
            var result = new SweepResult();

            var steamExe = SteamClientLocator.GetSteamExePath();
            if (steamExe == null)
            {
                logger.Warn($"Sweep ({trigger}) aborted, steam.exe not found.");
                result.SteamMissing = true;
                return result;
            }

            using (PlayniteApi.Database.BufferedUpdate())
            {
                foreach (var game in GetSteamGames())
                {
                    try
                    {
                        switch (TryApply(game, steamExe))
                        {
                            case ApplyOutcome.Patched:
                                result.Patched.Add(game.Name);
                                break;
                            case ApplyOutcome.AlreadyApplied:
                                result.AlreadyApplied++;
                                break;
                            case ApplyOutcome.NotApplicable:
                                result.NotApplicable++;
                                break;
                            case ApplyOutcome.NotInstalled:
                                result.NotInstalled++;
                                break;
                        }
                    }
                    catch (Exception e)
                    {
                        logger.Error(e, $"Failed to apply tracking fix to {game.Name}.");
                    }
                }
            }

            logger.Info($"Sweep ({trigger}): patched {result.Patched.Count}, already applied {result.AlreadyApplied}, " +
                $"{result.NotApplicable} not Ubisoft, {result.NotInstalled} not installed.");
            return result;
        }

        private ApplyOutcome TryApply(Game game, string steamExe)
        {
            if (!game.IsInstalled || string.IsNullOrWhiteSpace(game.InstallDirectory))
            {
                return ApplyOutcome.NotInstalled;
            }

            // Checked before detection: an already-patched game must not pay for a directory
            // walk on every startup and library update. TrackingPath is the {InstallDir}
            // variable resolved at launch, so a correct action cannot go stale by moving.
            var desired = CreateTrackedAction(steamExe);
            if (IsUpToDate(game, desired))
            {
                return ApplyOutcome.AlreadyApplied;
            }

            if (!UbisoftConnectDetector.IsUbisoftConnectGame(game.InstallDirectory))
            {
                // A game that stops matching keeps whatever action it already has; only the
                // Revert menu item removes it.
                return ApplyOutcome.NotApplicable;
            }

            var actions = WithoutOwnAction(game);
            actions.Insert(0, desired);
            game.GameActions = actions;
            game.IncludeLibraryPluginAction = false;
            PlayniteApi.Database.Games.Update(game);
            return ApplyOutcome.Patched;
        }

        /// <summary>
        /// Keeps repeat sweeps free of database writes, and re-patches by itself if the action
        /// drifts - a Steam install that moved changes the resolved steam.exe path.
        /// </summary>
        private bool IsUpToDate(Game game, GameAction desired)
        {
            if (game.IncludeLibraryPluginAction)
            {
                return false;
            }

            var existing = game.GameActions?.FirstOrDefault(a => a.Name == ActionName);
            return existing != null && existing.Equals(desired);
        }

        private void Revert()
        {
            try
            {
                lock (_sweepLock)
                {
                    if (_sweepRunning)
                    {
                        PlayniteApi.Dialogs.ShowMessage("A sweep is running, try again in a moment.", MenuTitle);
                        return;
                    }

                    // Without this the next automatic sweep would immediately undo the revert.
                    _autoApplyDisabled = true;
                    _sweepRunning = true;
                }

                var reverted = new List<string>();
                try
                {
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
                }
                finally
                {
                    lock (_sweepLock)
                    {
                        _sweepRunning = false;
                    }
                }

                logger.Info($"Reverted tracking fix on {reverted.Count} game(s), auto-apply disabled for this session.");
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

        private static string BuildApplyReport(SweepResult result)
        {
            if (result.SteamMissing)
            {
                return "Could not locate steam.exe.";
            }

            if (result.Skipped)
            {
                return "A sweep is already running.";
            }

            var report = new StringBuilder();
            if (result.Patched.Count == 0)
            {
                report.Append(result.AlreadyApplied > 0
                    ? $"Already applied to {result.AlreadyApplied} game(s), nothing to change."
                    : "No installed Steam games needed the fix.");
            }
            else
            {
                report.AppendLine($"Applied folder tracking (+{InitialTrackingDelayMs / 1000}s initial delay) to {result.Patched.Count} game(s):");
                report.AppendLine();
                report.Append(string.Join(Environment.NewLine, result.Patched));

                if (result.AlreadyApplied > 0)
                {
                    report.AppendLine();
                    report.AppendLine();
                    report.Append($"{result.AlreadyApplied} game(s) were already up to date.");
                }
            }

            if (result.NotInstalled > 0)
            {
                report.AppendLine();
                report.AppendLine();
                report.Append($"{result.NotInstalled} Steam game(s) are not installed, so they can't be checked. " +
                    "They are checked automatically once installed.");
            }

            return report.ToString();
        }

        private static string BuildRevertReport(List<string> reverted)
        {
            var summary = reverted.Count == 0
                ? "No games were using the tracking fix."
                : $"Reverted {reverted.Count} game(s):" + Environment.NewLine + Environment.NewLine +
                    string.Join(Environment.NewLine, reverted);

            return summary + Environment.NewLine + Environment.NewLine +
                "Automatic re-applying is off until you run Apply again or restart Playnite.";
        }

        private enum ApplyOutcome
        {
            Patched,
            AlreadyApplied,
            NotApplicable,
            NotInstalled
        }

        private class SweepResult
        {
            public List<string> Patched { get; } = new List<string>();
            public int AlreadyApplied { get; set; }
            public int NotApplicable { get; set; }
            public int NotInstalled { get; set; }
            public bool SteamMissing { get; set; }
            public bool Skipped { get; set; }
        }
    }
}
