# FavoriteMusicPlayer (Custom Music Player for SPT — Escape from Tarkov Offline)

> Written and ported by ZCode (AI coding assistant), based on the original [Bobby's Music Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) project by BobbyRenzobbi.
> Special thanks to the original author for open-sourcing his work, and to the SPT community's client modding documentation — this project would not exist without them. The original targets SPT 3.11.x; this project is a full port to **SPT 5.0.0 (EFT 1.3.5.1.48982, IL2CPP / BepInXDX 6 / .NET 10)** with several improvements. The 4.x line (SPT 4.0.13 / 4.1.6-4.1.7) is preserved on the `spt-4.1` branch and the `v1.1.0-spt4.1` tag.

[中文版本](README.md)

## Overview

A BepInEx client plugin (not a server mod) that replaces the game's music and UI sounds with your own audio files. Built for **SPT 5.0.0** (EFT 1.3.5.1.48982, ships with BepInXDX / BepInEx 6).

> SPT 4.0.13 / 4.1.6-4.1.7 users should use the `spt-4.1` branch or the matching 4.x release (`v1.1.0-spt4.1`). The 5.0 and 4.x lines are maintained independently and are not merged into each other.

| Feature | Description |
|---|---|
| Main menu music | Loops in the main menu |
| Hideout music | Plays inside the hideout: the main menu playlist (paused on entry, resumes from the pause point after loading), or a separate random HideoutMusic playlist (parked on exit, resumes from the pause point on re-entry); volume and playlist length configurable |
| Ambient soundtrack | Random playlist per raid; global pool + per-map folders for 13 maps (including the new SPT 5.0 Icebreaker map) |
| Spawn music | One random track per raid (lazy-loaded) |
| Combat music | Triggered by firing / being hit / nearby shots / explosions, with fade in/out |
| Death / Extract music | Results screen music |
| UI sounds | 8 interface sounds (quests, trading, errors, ...); other SPT 5.0 UI sound slots fall back to vanilla |
| Jukebox | Numpad 2/4/5/6: restart / previous / next / pause (menu, in-raid and hideout; in the hideout the hotkeys follow the selected music source) |
| Duration limits | Optional max play time for spawn / results / UI sounds with automatic fade-out |
| Bilingual config panel | English / Chinese switch in ConfigurationManager |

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
> Uninstall: delete `BepInEx\plugins\FavoriteMusicPlayer\` and `BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg`.
> Upgrading from 4.x: the plugin GUID is unchanged, so the existing cfg at `BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg` is reused; supported audio formats have changed, though (see below).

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
└── UISounds\                        ← interface sounds (one folder per sound)
```

**Supported formats**: `.wav` `.ogg` `.mp2` `.mp3` `.aiff`. The SPT 5.0 game build ships without Unity's audio loading module, so the mod now decodes audio in managed code (own WAV/AIFF parsers, NVorbis for OGG, NLayer for MPEG audio) and creates AudioClips from the decoded PCM. The 4.x tracker formats (`.s3m` `.it` `.mod` `.xm` `.xma` `.vag`) are no longer loaded; `.flac` is still unsupported — convert to ogg/mp3.

## Configuration

Open ConfigurationManager in-game (F1 / F12):

- "0. Language Settings": switch EN/中文 display
- Volumes, playlist source (combined / map-only / default-only), playlist length, combat triggers and durations, indoor/headset multipliers, jukebox hotkeys
- "6. Hideout Music Settings": hideout music source (Menu Music Playlist = the main menu playlist is paused on entry and resumes from the pause point after loading / Hideout Playlist = a random playlist from the HideoutMusic folder plays during the hideout visit, parked on exit and resumed on re-entry), hideout music volume (0–1, default 0 = off), hideout playlist length (minutes, applies to the Hideout Playlist source only; changing it discards the parked playlist, rebuilt on next entry)
- "5. Duration Limits": max play time (seconds) for spawn / results / UI sounds, 0 = unlimited (the death/extract countdown starts when the results screen appears)

**Advanced settings** (shown after enabling the "Advanced settings" toggle at the top of the panel, inside their normal categories):

| Setting | Default | Range | Takes effect |
|---|---|---|---|
| Menu Music playlist length (Minutes) | 60 | 0–600 | On game restart or after a raid (playlist rebuild) |
| Ambient Soundtrack playlist length (Minutes) | 50 | 0–600 | Next raid |
| Hideout music playlist length (Minutes) | 60 | 0–600 | Next hideout visit (changing it discards the currently parked hideout playlist) |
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

Log file: `<game folder>\BepInEx\LogOutput.log` (log source `FavoriteMusicPlayer`); `tushonka.log` holds SPT's own logs:

| Symptom | Fix |
|---|---|
| No custom music at all | Search the log for `FavoriteMusicPlayer` — check `plugin loaded!`; check the `ModulePatch.Summarise` line `FavoriteMusicPlayer: N patch(es) applied`; search `找不到` for failed patches |
| Quest completion plays my music **and** the system chime | By design: completing a quest fires two separate sound events; put music (or a silent file) into `UISounds\QuestSubtaskComplete\` too |
| A file fails to load / never plays | Look for the load/decode error for that file in the log — usually a format issue (`.flac` and the 4.x `.s3m/.it/.mod/.xm` formats are no longer supported); convert to wav/ogg/mp3 |
| Ambient music too quiet | 0.05 default volume is intentional; raise it in the F1 panel |
| No map-specific music | Check playlist source setting and that the map folder has audio files |
| No music in the hideout | Hideout music volume defaults to 0 = off — raise it first; with the Hideout Playlist source, make sure `HideoutMusic\` has audio files |
| My music plays alongside the hideout radio | The rest-area radio is a separate vanilla channel — no technical conflict with the mod, they are just both audible. Interact with the radio to turn it off manually (it also goes silent when the generator is off) |

## Credits & License

- Original project: [BobbyRenzobbi/Bobbys-Music-Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) (v1.2.4, SPT 3.11.x) — all core mechanics originate from it
- Audio decoding: NVorbis (MIT, © 2020 Andrew Ward; `Floor0.cs`/`Residue0.cs` include portions derived from Xiph.Org libvorbis, BSD-3-Clause) for OGG, NLayer (MIT, © 2018 Mark Heath, Andrew Ward & Contributors; `LayerDecoderBase.cs`/`LayerIIIDecoder.cs` include Fluendo S.A. dual-licensed portions, used under MIT here) for MPEG audio; sources bundled under `src/ThirdParty/` — see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) for full notices
- The [SPT modding wiki](https://wiki.sp-tushonka.com/modding/Modding_Resources) and Jehree's client mod template
- License: MIT (see [LICENSE](LICENSE)). The original project ships without a license; this port is released under MIT in the spirit of community sharing with full attribution, and will be taken down or adjusted upon the original author's request
