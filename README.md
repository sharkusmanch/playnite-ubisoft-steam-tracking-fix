# Ubisoft-on-Steam Tracking Fix

A Playnite extension that repairs play time tracking for Steam-library games that hand off to Ubisoft Connect.

## The problem

Playnite's Steam library plugin ignores a game's Tracking Mode. `SteamPlayController` launches `steam.exe -silent "steam://rungameid/<id>"` and then hardcodes a directory watch on the install folder with a 2000 ms poll and **no** start delay.

Ubisoft titles bought on Steam do a launcher handoff: Steam starts the game executable, that executable registers with Ubisoft Connect and exits, and Connect re-launches the real game seconds later. Playnite polls into that gap, finds nothing in the install folder, ends the session, and never looks again -- every session is recorded as ~2 seconds.

```
GamesEditor:Starting Assassin's Creed Black Flag Resynced, ..., 3751950, cb91dfc9-...
GamesEditor:Using plugin to start a game.
GamesEditor:Started Assassin's Creed Black Flag Resynced game.        <- +2.2s
GamesEditor:Game Assassin's Creed Black Flag Resynced stopped after 2 seconds.
```

## What it does

For every Steam-library game whose install folder shows a Ubisoft Connect dependency, the extension:

- unticks **Include library integration play actions**, so the Steam plugin no longer owns startup
- inserts a play action that reproduces the plugin's launch but with tracking Playnite can configure:

| Field | Value |
| --- | --- |
| Type | File |
| Path | `steam.exe` (resolved from the registry) |
| Arguments | `-silent "steam://rungameid/{GameId}"` |
| Tracking mode | Folder |
| Tracking path | `{InstallDir}` |
| Initial tracking delay | 30000 ms |
| Tracking frequency | 2000 ms |

The initial delay only has to outlast the bootstrap window, not the whole launch: after it expires, Playnite polls indefinitely until a process appears under `{InstallDir}`, so the post-Connect re-launch is the one that gets tracked.

The action must be `File` rather than `URL` -- Playnite deliberately skips variable expansion on `Path` for URL actions, so `{GameId}` would be passed through literally. `Arguments` and `TrackingPath` are expanded, which is what makes one identical action work for the whole library.

## Detection

A Steam game is treated as a Ubisoft Connect title when its install folder contains any of:

- `UbisoftConnectInstaller.exe`, `UplayInstaller.exe`, `UbisoftGameLauncherInstaller.exe`
- `uplay_r1_loader*.dll` or `upc_r2_loader*.dll` (searched up to two levels deep)

Uninstalled games are skipped and reported as a count -- there is no install folder to inspect, and guessing from publisher metadata would put a 30 s delay on Ubisoft-published Steam games that do not use Connect. They are checked automatically once installed, so nothing is lost by skipping them.

## Installation

Download the latest `.pext` from [Releases](https://github.com/sharkusmanch/playnite-ubisoft-steam-tracking-fix/releases) and open it.

## Usage

It applies itself. A sweep runs on Playnite startup, after every library update, and when a
game finishes installing, so a newly installed Ubisoft title is patched without anyone
touching a menu. Sweeps are silent and write to `extensions.log`:

```
Sweep (startup): patched 0, already applied 3, 12 not Ubisoft, 1847 not installed.
```

Repeat sweeps cost no database writes -- a game is rewritten only when its action is missing
or has drifted (a moved Steam install changes the resolved `steam.exe` path, and the sweep
repairs it).

Main menu > **Extensions** > **Ubisoft-on-Steam Tracking Fix** for manual control:

- **Apply folder tracking to Ubisoft games in Steam library** -- runs a sweep now and reports what changed.
- **Revert (restore Steam plugin play actions)** -- removes the action and re-ticks **Include library integration play actions**. Reverting also disables automatic re-applying, so it sticks; running Apply or restarting Playnite turns automatic sweeps back on.

## Caveats

- If you quit a game before the initial delay expires, the startup check never satisfies and Playnite will show the game as running until you stop it manually. Keep the delay at 30 s rather than raising it aggressively.
- The resolved absolute path to `steam.exe` is written into each patched game. If you move your Steam install, run Apply again to refresh it.
- Complementary setting: **Settings > General > `Import playtime of games in library` = `Always`** lets Steam's own totals backfill anything a mis-tracked session lost. That fixes totals only, not session length or start/stop events.

## Building

Requires .NET Framework 4.6.2 SDK, [Task](https://taskfile.dev), and a local Playnite install (for `Toolbox.exe`).

```bash
git clone https://github.com/sharkusmanch/playnite-ubisoft-steam-tracking-fix.git
cd playnite-ubisoft-steam-tracking-fix
task all
```

## License

[MIT](LICENSE)
