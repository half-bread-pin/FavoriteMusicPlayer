# FavoriteMusicPlayer (Custom Music Player for SPT — Escape from Tarkov Offline)

> Written and ported by ZCode (AI coding assistant), based on the original [Bobby's Music Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) project by BobbyRenzobbi.
> Special thanks to the original author for open-sourcing his work, and to the SPT community's client modding documentation — this project would not exist without them. The original targets SPT 3.11.x; this project is a full port to **SPT 5.0.0 (EFT 1.3.5.1.48982, IL2CPP / BepInXDX 6 / .NET 10)** with several improvements. The 4.x line (SPT 4.0.13 / 4.1.6-4.1.7) is preserved on the `spt-4.1` branch and the `v1.1.0-spt4.1` tag.

[中文版本](README.md)

## Overview

A BepInEx client plugin (not a server mod) that replaces the game's music and UI sounds with your own audio files. Built for **SPT 5.0.0** (EFT 1.3.5.1.48982, ships with BepInXDX / BepInEx 6).

> SPT 4.0.13 / 4.1.6-4.1.7 users should use the `spt-4.1` branch or the matching 4.x release (`v1.1.0-spt4.1`). The 5.0 and 4.x lines are maintained independently and are not merged into each other.

| Feature | Description |
|---|---|
| Main menu music | Plays main menu music in sequential or random order |
| Hideout music | Plays music in the hideout, with selectable source and playback order |
| Ambient soundtrack | Background music in raids; supports global music + per-map exclusive music for 13 maps |
| Spawn music | Plays one random track on each spawn |
| Combat music | Triggered by firing / being hit / nearby shots / grenade explosions, with automatic fade in/out |
| Death / Extract music | Results-screen music |
| UI sounds | 13 interface sounds for quests, trading, error prompts, main quest chapters/tasks, etc.; other game sounds keep the vanilla game sounds |
| Enable switches | Main menu, ambient, spawn, combat, hideout, death/extract and all 13 UI sounds each have an enable switch: off = skip the custom audio, and play vanilla where the game has corresponding audio |
| Jukebox | Numpad 2/4/5/6: restart / previous / next / pause (menu, in-raid and hideout; in the hideout the hotkeys follow the selected music source) |
| Duration limits | Spawn / death / extract / UI sounds can each set a max play length (death and extract set separately), fading out and stopping when reached |
| Bilingual config panel | English / Chinese switch in ConfigurationManager (Language / 语言) |
| Metadata cache | Probed audio metadata is persisted to `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat` (safe to delete, rebuilt automatically; capped at 10,000 entries, over the cap only the first 10,000 are written with one aggregate warning) |

## Installation

1. **Requirements**: an SPT 5.0.0 installation (BepInXDX / BepInEx 6 included; for SPT 4.0.13 / 4.1.6-4.1.7 use the 4.x release)
2. **Remove old versions**: if you have the original Bobby's Music Player or any other music-replacement mod installed, delete its plugin folder first — running two music mods together causes patch conflicts / doubled playback
3. **Download & extract**: download the FavoriteMusicPlayer archive **for SPT 5.0** (e.g. `FavoriteMusicPlayer-2.0.0-5.0.0.zip`) from this repo's **Releases** page, and extract its **entire contents** into your SPT root folder (the one containing `EscapeFromTarkov.exe`). 4.x archives remain on the `spt-4.1` branch and its tags/releases
4. **Add music**: drop audio files into the matching folders (see the table below, or the aboutThisFolder.txt in each folder)
5. **Launch**: press F1 (F12 on some setups) in the main menu — a "FavoriteMusicPlayer 2.0.0" panel with its config groups (e.g. "0. Language Settings") in ConfigurationManager means it works

Layout after extraction:

```
BepInEx\plugins\FavoriteMusicPlayer\
├── FavoriteMusicPlayer.dll
├── LICENSE
├── THIRD-PARTY-NOTICES.txt
├── CustomMenuMusic\
├── DeathMusic\
├── ExtractMusic\
├── HideoutMusic\
├── Soundtrack\
└── UISounds\
```

> Tip: the mod auto-creates the full music folder tree on first launch (even if you only extracted the DLL).
> The archive includes a LICENSE (MIT) file and THIRD-PARTY-NOTICES.txt (third-party license and attribution notices).
> Uninstall: delete `BepInEx\plugins\FavoriteMusicPlayer\` and `BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg` (optionally also `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat`).
> Upgrading from 4.x: the plugin GUID is unchanged, but config sections/keys have changed (see "Configuration"); an existing cfg is migrated automatically on first load (existing new keys are never overwritten; old keys are removed and the cfg saved afterwards), so there is no need to delete it manually. Supported audio formats have changed too (see below).

## Music Folder Reference

Music lives under `BepInEx\plugins\FavoriteMusicPlayer\` (full guide: [docs/MusicFoldersGuide_EN.md](docs/MusicFoldersGuide_EN.md)):

```
FavoriteMusicPlayer\
├── CustomMenuMusic\sounds\          ← main menu music
├── Soundtrack\
│   ├── default_soundtrack\          ← ambient music (all maps)
│   ├── combat_music\                ← combat music
│   ├── spawn_music\                 ← spawn music
│   └── map_specific_soundtrack\     ← per-map ambient music
│       ├── customs, factory, ground_zero, icebreaker, interchange, labs,
│       ├── labyrinth, lighthouse, reserve, shoreline, streets, terminal, woods
├── DeathMusic\                      ← death results music
├── ExtractMusic\                    ← successful extraction music
├── HideoutMusic\                    ← hideout music (used by the Hideout Playlist source)
└── UISounds\                        ← interface sounds (one folder per sound: 8 original quest/trade/etc. + 5 MainQuest* chapter/task sounds)
```

**Supported formats**: `.wav` `.ogg` `.mp2` `.mp3` `.aiff` `.flac`. The SPT 5.0 game build ships without Unity's audio loading module, so the mod decodes audio in managed code (own WAV/AIFF parsers, NVorbis for OGG, NLayer for MPEG audio, PureFlac for FLAC) and feeds the decoded PCM into streaming AudioClips. The 4.x tracker formats (`.s3m` `.it` `.mod` `.xm` `.xma` `.vag`) are no longer loaded. All channels use streaming playback: only the current track is decoded on demand by a background thread into a ring buffer consumed by Unity's audio callback, instead of pre-decoding whole playlists into memory; the main menu, ambient and hideout playlists only order all files in the folder into a path-only list according to their playback-order setting (Random = one Fisher-Yates shuffle per playlist generation, looped in that order; Sequential = file-name pure lexicographic order, so `10` comes before `2`) and create streaming AudioClips lazily for the current track and the next one (the next track is prefetched/prewarmed in the background; failed or corrupt tracks are skipped automatically) without probing the whole playlist up front; UI sounds reuse a small per-file pool of streaming instances (temporary instances are created only when overlapping triggers exceed the pool cap), and death/extract results music creates a streaming instance per trigger. Probed metadata (channels, sample rate, total frames, file length and last-write time) is cached at `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat` (metadata only, no audio content; safe to delete and rebuilt automatically; capped at 10,000 entries, over the cap only the first 10,000 are written with one aggregate warning; checks at most once every 3 seconds, 10-second dirty-save debounce with background save, background incremental prune validates at most 200 entries every 20 minutes), skipping probing on later launches or while files are unchanged. Each of the main menu / ambient / hideout channels performs at most 3 automatic retries per game process (5-second intervals after the first all-failed scan); once the cap is reached, no further automatic retries occur for the rest of the process (the menu falls back to vanilla music while ambient/hideout stay silent), and restarting the game restores the budget.

## Configuration

Open ConfigurationManager in-game (F1 / F12):

- "0. Language Settings": switch between English and Chinese display.
- "1. General Settings": jukebox hotkeys, indoor/headset music volume multipliers ("Active headset multiplier" takes effect when the character wears a headset), Detailed logging (default off; off = error-related logs only, on = full logs).
- Volume, sound enable switches, playlist source, sound duration, combat trigger conditions and durations, indoor/headset volume multipliers, jukebox hotkeys and other settings.

**Advanced settings** (shown after enabling the "Advanced settings" toggle at the top of the panel, inside their normal categories):

| Setting | Default | Range | Takes effect |
|---|---|---|---|
| Combat entry fader (seconds) | 4 | 0.1–30 | Immediately (applies live during fades) |
| Combat exit fader (seconds) | 8 | 0.1–120 | Immediately (applies live during fades) |

Config file: `BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg`.

## Building

SPT 5.0 uses a single project (`src/FavoriteMusicPlayer.csproj`, target framework net10.0):

```powershell
cd src
dotnet build FavoriteMusicPlayer.csproj -c Release       # SPT 5.0.0 → dist\5.0.0\BepInEx\plugins\FavoriteMusicPlayer\
```

- Requires .NET 10 SDK; no NuGet dependencies (`src/ThirdParty` bundles the NVorbis and NLayer sources, so builds work offline)
- References `E:\ETF_5` by default (this machine's 5.0 game folder); override with `-p:GameDir="..."`. The game folder must have been launched once so `BepInEx\interop` assemblies exist. Builds only **read** game DLLs and never write to the game folder
- Name release archives per version line (e.g. `FavoriteMusicPlayer-2.0.0-5.0.0.zip`); the 4.x line (dual csproj) lives on the `spt-4.1` branch
- The repo contains no game files. After a game update, verify patch target signatures first (see AGENTS_EN.md; 5.0 is IL2CPP, so check the interop `[InlinedInto]` / `[CallerCount]` attributes)
- After switching from the 4.x branch, clean `src\bin` and `src\obj` if the build complains about stale artifacts (netstandard2.1 and net10.0 outputs are not interchangeable)

## Troubleshooting

Log file: `<game folder>\BepInEx\LogOutput.log` (log source `FavoriteMusicPlayer`); `tushonka.log` holds SPT's own logs. "Detailed logging" ("1. General Settings") is off by default, so only error-related logs are emitted (info/warning logs are suppressed); when troubleshooting, enable "Detailed logging" in F12 and reproduce to see the full log (errors are always logged; enabling the switch logs an enable confirmation):

| Symptom | Fix |
|---|---|
| No custom music at all | Enable "Detailed logging", then check the log for `FavoriteMusicPlayer`'s `plugin loaded!` and `FavoriteMusicPlayer: N patch(es) applied`; search `找不到` for patches that did not apply |
| Quest completion plays my music **and** the system chime | Normal: the game fires both the sub-objective and quest-completion sounds; put music or a silent file into `UISounds\QuestSubtaskComplete\` too |
| A file fails to load / never plays | Check the log for that file's load/decode error — usually a damaged file or unsupported format; playlists skip failed tracks automatically; when every track in a channel fails, it retries every 5 seconds up to 3 times, then stops retrying for the rest of the session (restart restores it) |
| Hideout playlist restarts from 0:00 after an audio reset/invalidation | The dedicated hideout playlist keeps the current track and replays it from 0:00 on an audio-system reset or unusable clip; paused/parked states stay silent; manual track changes during reload clear the pending restore state; log keywords `音频系统重置`, `藏身处歌单` |
| Clear the probe cache | Delete `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat` and it rebuilds automatically |
| Ambient music too quiet | The 0.05 default is intentional; raise it in the F1 panel; with "Per-map music volume" on, raise that map's ambient music volume instead |
| No map-specific music | Check the playlist source setting and that the map folder has audio files |
| No music in the hideout | Check that "Enable hideout music" is on (default off) and "Hideout music volume" is not 0 (default 0.5); with the Hideout Playlist source check `HideoutMusic\` has audio, with the Menu Music Playlist source check `CustomMenuMusic\` has audio (falls back to the game's vanilla menu music when empty) |
| A setting is missing from the config panel | Some settings are conditionally shown: turning off a channel's enable switch, enabling per-item volume/duration or switching to the Menu Music Playlist source hides or replaces related settings; hidden settings remain in the cfg and still apply; changing a controlling option refreshes the F12 panel automatically |
| The vanilla sound plays after turning an enable switch off | Normal: turning off the main menu / death / extract / UI enable switches plays the game's vanilla sounds; ambient/spawn/combat/hideout have no vanilla counterpart, so they are simply skipped; turning "Enable combat music" off keeps the combat-state ducking of channels by default |
| My music plays alongside the hideout radio | The vanilla rest-area radio is a separate channel and does not interfere with the mod; interact with the radio to turn it off |

## Credits & License

- Original project: [BobbyRenzobbi/Bobbys-Music-Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) (v1.2.4, SPT 3.11.x) — all core mechanics originate from it
- Audio decoding: NVorbis (MIT, © 2020 Andrew Ward; `Floor0.cs`/`Residue0.cs` include portions derived from Xiph.Org libvorbis, BSD-3-Clause) for OGG, NLayer (MIT, © 2018 Mark Heath, Andrew Ward & Contributors; `LayerDecoderBase.cs`/`LayerIIIDecoder.cs` include Fluendo S.A. dual-licensed portions, used under MIT here) for MPEG audio, PureFlac (MIT, © 2026 JohnShu; ported from David Reid's dr_flac, MIT-0/public domain) for FLAC; sources bundled under `src/ThirdParty/` — see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) for full notices
- The [SPT modding wiki](https://wiki.sp-tushonka.com/modding/Modding_Resources) and Jehree's client mod template
- License: MIT (see [LICENSE](LICENSE)). The original project ships without a license; this port is released under MIT in the spirit of community sharing with full attribution, and will be taken down or adjusted upon the original author's request
