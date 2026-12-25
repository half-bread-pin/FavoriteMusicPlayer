# Music Folder Guide (Which Folder Plays Which Music)

All music lives under `BepInEx\plugins\FavoriteMusicPlayer\` in your game folder (e.g. `E:\ETF_5\BepInEx\plugins\FavoriteMusicPlayer\`). Just drop audio files into the matching folder — **no configuration needed**. Each folder accepts any number of files; each channel's playlist order follows its playback-order setting (default Random).

## Master Table

| Folder | Replaces | Trigger & playback |
|---|---|---|
| `CustomMenuMusic\sounds\` | Main menu music | Loops in the main menu: all files in the folder are ordered by "Menu music playback order" (Sequential/Random, default Random) into a path-only playlist, streaming AudioClips created lazily for the current track and next (next prefetched/prewarmed, failed/corrupt tracks skipped) |
| `HideoutMusic\` | Hideout music (Hideout Playlist source) | All files in the folder are ordered by "Hideout music playback order" (Sequential/Random, default Random) into a playlist on first entry (current + next clips loaded lazily, failed tracks skipped); parked on exit, resumes from the pause point on re-entry; after an audio reset/invalidation keeps the current track and replays it from 0:00; see "Hideout Music" below |
| `Soundtrack\default_soundtrack\` | Ambient soundtrack (global pool) | All candidates are ordered by "Ambient Soundtrack playback order" (Sequential/Random, default Random) into a playlist per raid (current + next clips loaded lazily, failed tracks skipped) |
| `Soundtrack\map_specific_soundtrack\<map>\` | Per-map ambient music | Only participates on that map, per the playlist-source setting |
| `Soundtrack\combat_music\` | Combat music | Loops while in combat, fades out after; a random track each combat |
| `Soundtrack\spawn_music\` | Spawn music | One random track per raid (lazy-loaded) |
| `DeathMusic\` | Death results music (background/results music) | Plays on the death results screen, replacing the game's `ArenaLose` slot (`PlayEndGameSound`); independent of `UISounds\DeathSting\`. Enable switch, volume and max length are in "3. Ambient Soundtrack Settings": "Enable death music", "Death music volume" (final volume = Death music volume × Main interface volume in settings) and "Death music max length (seconds)"; duration-limit countdown starts when the results screen is actually shown |
| `ExtractMusic\` | Extraction results music | Plays on the successful extraction results screen (game's `ArenaWin` slot); enable switch, volume and max length are in "3. Ambient Soundtrack Settings": "Enable extract music", "Extract music volume" (final volume = Extract music volume × Main interface volume in settings) and "Extract music max length (seconds)"; duration-limit countdown starts when the results screen is actually shown |
| `UISounds\QuestCompleted\` | Quest completed sound | Quest completion popup |
| `UISounds\QuestFailed\` | Quest failed sound | Quest failure popup |
| `UISounds\QuestFinished\` | Quest fully finished sound | Whole quest finished |
| `UISounds\QuestStarted\` | Quest accepted sound | Accepting a quest |
| `UISounds\QuestSubtaskComplete\` | Subtask complete sound | Quest objective done. **Note: completing the last objective of a quest fires this AND the "quest completed" sound (two independent events)** |
| `UISounds\DeathSting\` | Death sting | Short sting fired when the death results screen appears, replacing `EUISoundType.PlayerIsDead` (5.0 calls `PlayUISound(PlayerIsDead)` when the results screen is shown); independent of `DeathMusic\`; leave the folder empty to keep the vanilla sting |
| `UISounds\ErrorSound\` | Error sound | Error popups |
| `UISounds\TradeSound\` | Trade sound | Trade / purchase complete |
| `UISounds\MainQuestChapterStarted\` | Main quest chapter started sound | Fires when a main quest chapter starts, replacing `EUISoundType.MainQuestChapterStarted` (enum value 44); uses the `QuestStarted` folder by default ("Main quests use common quest sounds" defaults on), or this folder when that switch is off |
| `UISounds\MainQuestChapterFinished\` | Main quest chapter finished sound | Fires when a main quest chapter finishes, replacing `EUISoundType.MainQuestChapterFinished` (enum value 45); uses `QuestFinished` by default, or this folder when the common-sounds switch is off |
| `UISounds\MainQuestChapterFailed\` | Main quest chapter failed sound | Fires when a main quest chapter fails, replacing `EUISoundType.MainQuestChapterFailed` (enum value 46; shares the vanilla `quest_failed` clip with quest failed but is intercepted as its own slot); uses `QuestFailed` by default, or this folder when the common-sounds switch is off |
| `UISounds\MainQuestTaskFinished\` | Main quest task finished sound | Fires when a main quest task finishes, replacing `EUISoundType.MainQuestTaskFinished` (enum value 47); uses `QuestCompleted` by default, or this folder when the common-sounds switch is off |
| `UISounds\MainQuestTaskFailed\` | Main quest task failed sound | Fires when a main quest task fails, replacing `EUISoundType.MainQuestTaskFailed` (enum value 48); uses `QuestFailed` by default, or this folder when the common-sounds switch is off |

> SPT 5.0 expanded the UI sound types (new main-quest, season, passcode, shop and generic-popup slots); the mod replaces the 13 sounds above (the original 8 + 5 main quest chapter/task sounds, enum values 44–48), and other slots (such as `MainQuestIconClick`) use the vanilla sounds. The game has no "MainQuestTaskStarted" sound slot, so there is no `MainQuestTaskStarted` folder.
> All 13 `UISounds\*` folders are controlled by the "UI sounds volume" (or the per-sound volumes when "Per-UI sound volume" is on), the "UI sounds max length (Seconds)" (or the per-sound max lengths when "Per-UI sound duration" is on) and their individual enable toggles in "6. UI Sound Settings"; main quest sounds map to ordinary quest sounds by default ("Main quests use common quest sounds" defaults on); see "Death/Extract Music and UI Sound Settings" below.
> Channel enable switches (all default on except "Enable hideout music", which defaults off): main menu, ambient, spawn, combat, hideout, death, extract and all 13 UI sounds each have an enable toggle. Turning off an enable switch that has a vanilla counterpart (main menu, death, extract, UI sounds) disables the custom sound and plays the game's vanilla sound (main menu music → the game's vanilla menu tracks; death/extract → the vanilla end-game sound; UI sounds → the vanilla UI sound; vanilla playback is not affected by the mod's volume settings); mod-only channels (ambient/spawn/combat/hideout) have no vanilla counterpart, so off simply skips the custom audio (combat OFF only skips the custom combat clip; the combat state's effect on ambient/spawn volumes still applies by default — combat-state timers/fades and ambient/spawn ducking via "Ambient Soundtrack volume multiplier during combat" — and enabling "Disable combat state effect when combat music is off" disables it completely; spawn OFF never starts spawn music that raid and stops it if turned off mid-play; ambient OFF stops the current custom ambient music; hideout OFF skips custom hideout music and leaves the game's vanilla hideout audio unaffected). Some settings are conditionally displayed (turning off a music channel's enable toggle (main menu/ambient/spawn/combat/hideout/death/extract) hides that channel's other settings (the toggle itself remains); combat exception: while combat music is enabled, "Combat music volume" and all combat-state settings are shown and "Disable combat state effect when combat music is off" is hidden; while combat music is off, "Combat music volume" is hidden and the new switch is shown, and the combat-state settings (trigger distances/durations, Ambient Soundtrack volume multiplier during combat, faders) stay visible while the new switch is off and are hidden when it is on, leaving only "Enable combat music" and the switch itself; turning off a UI sound's enable toggle hides its per-sound volume when "Per-UI sound volume" is on and its per-sound max length when "Per-UI sound duration" is on; enabling "Per-map music volume" hides the global ambient volume; enabling "Per-UI sound volume" hides the global UI volume; enabling "Per-UI sound duration" hides the global "UI sounds max length (Seconds)"; enabling "Main quests use common quest sounds" hides the main quest slot enable toggles; hideout source "Menu Music Playlist" hides "Hideout music playback order"; per-sound volumes and per-sound max lengths are shown only when that slot's enable toggle is visible and on, and per-sound max lengths also require "Per-UI sound duration" on) — display only, runtime logic still follows cfg; changing a controlling option refreshes an open F12 window on the next frame. Enable toggle descriptions are uniformly "When off, disables the custom sound and plays the game's vanilla sound."

### Why a quest completion plays two sounds

Completing a quest fires **two** sound events at once:
`QuestSubTrackComplete` (subtask-complete chime, played directly) + `QuestCompleted` (quest-completed music, played through the notification system).
The mod replaces each only when its folder has audio, so putting music only in `QuestCompleted` leaves the subtask chime playing as vanilla — this is not a bug. To take over both:
- Put music in both folders = both become your sounds
- Want to keep only your quest-completed music and drop the vanilla chime: put a **silent audio file** in the `QuestSubtaskComplete` folder

## Death/Extract Music and UI Sound Settings ("3. Ambient Soundtrack Settings", "6. UI Sound Settings")

### Death/extract items under "3. Ambient Soundtrack Settings"

The old "5. Duration Limits" and "7. Death and Extract Music Settings" sections were deleted; their settings moved into "3. Ambient Soundtrack Settings", and the previous combined death/extract max length is now two separate settings.

| Setting | Default | Notes |
|---|---|---|
| Enable death music | On | When off, disables the custom death music and plays the game's vanilla death results music |
| Death music volume | 1 | 0–1 float. Applies to custom music in `DeathMusic\` (`ArenaLose`, via `TryPlaySound`'s `volumeScale` and routed through the game interface mixer, final volume = Death music volume × Main interface volume in settings); 0 = silent: only the custom results music is silent and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume; default 1 keeps the current loudness |
| Death music max length (seconds) | 0 (unlimited) | Fades out and stops the death results music at the limit; the countdown starts when the death results screen is actually shown; 0 = unlimited |
| Enable extract music | On | When off, disables the custom extract music and plays the game's vanilla extract results music |
| Extract music volume | 1 | 0–1 float. Applies to custom music in `ExtractMusic\` (`ArenaWin`, final volume = Extract music volume × Main interface volume in settings); 0 = silent: only the custom results music is silent and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume; default 1 keeps the current loudness |
| Extract music max length (seconds) | 0 (unlimited) | Fades out and stops the extract results music at the limit; the countdown starts when the extract results screen is actually shown; 0 = unlimited |

### "6. UI Sound Settings" (top to bottom)

| Setting | Default | Notes |
|---|---|---|
| Main quests use common quest sounds | On | Applies to all 5 main quest chapter and task sounds together (no separate chapter/task selection). On: main quest sounds reuse the ordinary quest sound folders (mapping below), and the ordinary folder's enable toggle, volume and max length apply (including that ordinary slot's per-sound volume and per-sound max length); the 5 main quest slot enable toggles are hidden in F12. Off: the 5 `MainQuest*` folders and their individual enable toggles are used. Main quest slot toggles apply only while this switch is off |
| Per-UI sound volume | Off | When on, hides the global "UI sounds volume" and shows 13 `<sound name> volume` entries (each 0–1, default 1; shown only for enabled slots that are not hidden by the main quest mapping); final volume = that sound's volume × Main interface volume in settings. When off, the global UI sounds volume is used. Main quest events resolved to an ordinary quest slot use that ordinary slot's per-sound volume |
| Per-UI sound duration | Off | When on, hides the global "UI sounds max length (Seconds)" and shows 13 `<sound name> max length (Seconds)` entries (each 0–3600 s, default 0 = unlimited; shown only for enabled slots that are not hidden by the main quest mapping); changes apply immediately to subsequently triggered sounds. When off, all UI sounds use the global "UI sounds max length (Seconds)". Main quest events resolved to an ordinary quest slot use that ordinary slot's per-sound max length |
| UI sounds volume | 1 | 0–1 float. Applies to all custom UI sounds in the 13 `UISounds\*` folders (including the 5 main quest chapter/task sounds, via `TryPlaySound`'s `volumeScale` and routed through the game interface mixer, final volume = UI sounds volume × Main interface volume in settings); 0 = silent: only the custom UI sound is silent and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume. Hidden when "Per-UI sound volume" is on, replaced by the 13 per-sound volumes |
| UI sounds max length (seconds) | 0 (unlimited) | Covers all 13 interface sounds (including main quest chapter/task sounds); fades out and stops at the limit; changes apply immediately to subsequently triggered sounds. Hidden when "Per-UI sound duration" is on, replaced by the 13 per-sound max lengths |
| Enable <sound name> | On (one per slot, 13 total) | Titles do not include the folder name (e.g. "Enable quest completed sound"); Off: disables that custom sound and plays the game's vanilla sound. On: when the `UISounds\<FolderName>\` folder has custom audio, a random file replaces vanilla; an empty folder or load failure falls back to vanilla. When "Main quests use common quest sounds" is on, the 5 main quest slot toggles are hidden and the mapped ordinary slot's toggle is used |

**Mapping when "Main quests use common quest sounds" is on (default on):**

| Main quest slot (`UISounds\` folder) | Actually used |
|---|---|
| `MainQuestChapterStarted` | `QuestStarted` |
| `MainQuestChapterFinished` | `QuestFinished` |
| `MainQuestChapterFailed` | `QuestFailed` |
| `MainQuestTaskFinished` | `QuestCompleted` |
| `MainQuestTaskFailed` | `QuestFailed` |

> There is no separate chapter/task choice for main quest sounds; one switch controls all 5 slots. The `aboutThisFolder.txt` in each folder also describes its trigger and mapping.
> Some settings are conditionally displayed (display only; runtime logic still follows cfg values); changing a controlling option refreshes an open F12 window on the next frame. Enable toggle descriptions are uniformly "When off, disables the custom sound and plays the game's vanilla sound."

## Per-Map Folders

Sub-folders of `Soundtrack\map_specific_soundtrack\` and their maps:

| Folder | Map | In-game Location ID |
|---|---|---|
| `customs` | Customs | `bigmap` |
| `factory` | Factory | `factory4_day` / `factory4_night` / `factory_event` |
| `ground_zero` | Ground Zero | `Sandbox` / `Sandbox_high` / `Sandbox_start` |
| `icebreaker` | Icebreaker | `Icebreaker` |
| `interchange` | Interchange | `Interchange` |
| `labs` | The Lab | `laboratory` / `laboratory_dark` / `laboratory_event` |
| `labyrinth` | Labyrinth | `Labyrinth` |
| `lighthouse` | Lighthouse | `Lighthouse` / `Lighthouse2` |
| `reserve` | Reserve | `RezervBase` |
| `shoreline` | Shoreline | `Shoreline` |
| `streets` | Streets of Tarkov | `TarkovStreets` |
| `terminal` | Terminal | `Terminal` / `Terminal_ui` |
| `woods` | Woods | `Woods` |

> Lookup is case-insensitive; unrecognized map IDs fall back to the default playlist (with a log warning). The hideout is not part of the per-map system — it has its own "Hideout Music" mechanism (next section).

## Hideout Music ("5. Hideout Music Settings")

"Enable hideout music" (default off) is the master switch for custom hideout music; "Hideout music volume" defaults to 0.5 (50%) (0 = off), so enable the switch to hear music (set the volume to 0 to mute). Entering the hideout plays music according to the "Hideout music playlist source" setting (both sources first pause the main menu playlist; the loading screen is silent; the "Hideout music playlist source" always follows the user's configured value and stays visible in F12 whenever hideout music is enabled — never auto-switched or hidden):

- **When "Enable hideout music" is off**: entering the hideout still pauses the main menu music (regardless of source); custom hideout music is skipped (only the game's vanilla hideout audio plays) and the main menu music stays paused inside the hideout; on exit, the main menu music resumes from the pause point (custom menu music if main menu music is on, game vanilla menu music if off).
- **The playlist source always follows the user's setting**: while hideout music is enabled, "Hideout music playlist source" always uses the configured value and stays visible in F12 — it is never auto-switched or hidden because of the main menu music toggle; manual cfg edits are honored too. With the Menu Music Playlist source: regardless of the main menu music toggle, the custom main-menu playlist (`CustomMenuMusic\` folder) continues inside the hideout at the Hideout music volume (when the `CustomMenuMusic\` folder is empty, the vanilla menu-track fallback applies). On exit, with main menu music on the custom menu music continues naturally; with it off the hideout playback stops and the main menu switches to the game's vanilla menu music.
- **Live toggling inside the hideout**: source and toggle changes take effect live. Switching "Enable hideout music" from on to off pauses both the main menu music and the hideout music (only the game's vanilla hideout audio remains; on exit playback resumes according to the menu toggle); toggling "Main menu music" inside the hideout does not interrupt the hideout's current playback and only affects the main menu after exit: with the Menu Music Playlist source the hideout keeps playing the custom main-menu playlist at the Hideout music volume (leaving with main menu music off stops it and switches to the game's vanilla menu music; leaving with it on continues the custom menu music naturally); with the Hideout Playlist source the hideout playlist keeps playing and the menu music stays paused (on exit, main menu music off plays the game's vanilla menu music, on plays the custom main menu music). With both enable switches off the hideout is silent (menu music stays paused there) and the game's vanilla menu music plays in the menu and after exit.
- **Menu Music Playlist** (default): the main menu music is paused on entry, then after loading finishes the custom main-menu playlist (`CustomMenuMusic\` folder) **resumes from the pause point** at the hideout music volume, eased in smoothly, regardless of the main menu music toggle (if the `CustomMenuMusic\` folder is empty, the vanilla menu-track fallback applies); on leaving, the custom menu music continues naturally when main menu music is on, while with it off the hideout playback stops and the menu switches to the game's vanilla menu music.
- **Hideout Playlist**: regardless of the main menu music toggle, a dedicated `HideoutMusic\` playlist plays for the whole hideout visit (all files ordered by "Hideout music playback order", loads lazily for the current track and next, failed tracks skipped) while the main menu playlist stays paused; **on exit the playlist is parked (tracks and progress retained) and resumes from the pause point on the next visit** — including after a raid in between; on leaving the hideout the main menu music resumes from the pause point (custom menu music if main menu music is on, game vanilla menu music if off).
- **Playback order**: Sequential sorts by file name using pure lexicographic comparison (e.g. `10` before `2`); Random shuffles once when the playlist is generated and loops in that order without re-shuffling. Changing it while the hideout playlist is playing does not interrupt the current track — the old playlist is discarded on exit or source switch and the new order applies on the next hideout visit; changing it in other states (parked/not active) discards the old playlist immediately (changing back still counts as a change and triggers a rebuild). The vanilla fallback menu music used when no custom menu tracks are configured is not affected by the menu playback order.
- **Audio-reset/invalidation recovery** (dedicated Hideout Playlist source only): on an audio-system reset or unusable loaded clips, the current track index, path order, cursor and user-pause/park flags are preserved, loaded clips are dropped, and the same track is reloaded lazily and played **from 0:00** (no playback-seconds snapshot/restore, no seek). While paused or parked no sound starts automatically; resuming/unpausing or the next hideout entry lazily reloads the preserved track from 0:00. Normal (non-reset) pause/park still resumes from the remaining seconds. Manual restart/previous/skip clears the pending state and plays the chosen target from 0:00. The main menu playlist and the Menu Music Playlist source keep their existing behavior (reset rebuilds/resumes the same track from the start).

Related settings:

| Setting | Default | Notes |
|---|---|---|
| Enable hideout music | Off | When off, disables custom hideout music (skips the custom audio; the game's vanilla hideout audio is unaffected); main menu music stays paused inside the hideout and resumes from the pause point on exit according to the menu toggle (on = custom menu music, off = game vanilla menu music) |
| Hideout music playback order | Random | Sequential / Random; only used by the Hideout Playlist source (hidden when the source is Menu Music Playlist), applies the next time the hideout playlist is generated (see above for changes made while playing) |
| Hideout music volume | 0.5 (50%; 0 = off) | 0–1 float. Defaults to 0.5; at 0 the vanilla hideout silence is preserved, raise it to enable |
| Hideout music playlist source | Menu Music Playlist | Always follows the user's configured value and stays visible in F12 whenever hideout music is enabled (unaffected by the main menu music toggle, never auto-switched or hidden; manual cfg edits are honored too). Switching the source inside the hideout takes effect immediately (smooth pause/resume transitions). With Menu Music Playlist: the custom main-menu playlist (`CustomMenuMusic\` folder) continues at the Hideout music volume regardless of the main menu music toggle (falls back to the game's vanilla menu tracks when the folder is empty); the main menu music toggle only affects the main menu after leaving the hideout |

> The "Hideout music playlist length (Minutes)" setting was removed (the Menu Music and Ambient Soundtrack playlist length settings were removed too; config sections are now 0, 1, 2, 3, 4, 5, 6: 2 Custom Menu Music, 3 Ambient Soundtrack, 4 Combat Music, 5 Hideout Music, 6 UI Sound. The old "5. Duration Limits" and "7. Death and Extract Music Settings" sections were deleted; Hideout Music moved from 6 to 5 and UI Sound from 8 to 6. An old cfg is migrated automatically on first load: the old "5. Duration Limits" spawn / death-and-extract / UI sound max lengths are written to the matching keys in the new sections (death and extract are split into two settings); the old "6. Hideout Music Settings" hideout playlist source/volume are written to the new "5. Hideout Music Settings", and when the new "Enable hideout music" key is absent hideout music is auto-enabled from the old hideout config (an old volume of 0 stays 0); existing new keys are never overwritten, and after migration the old keys are removed and the cfg saved (obsolete menu/ambient/hideout playlist-length keys are cleaned up too), so no manual cfg deletion is needed). The hideout playlist simply uses all files in `HideoutMusic\` ordered by the playback-order setting.

The jukebox hotkeys also work in the hideout: with the Menu Music Playlist source they control the resuming main menu music; with the Hideout Playlist source they control the hideout music; when "Enable hideout music" is off the jukebox does not control the menu music inside the hideout.

> The vanilla rest-area radio (the one you toggle by interacting) is a completely separate audio channel — it does not interfere with the mod technically. With both active you simply hear both at once; turn the radio off manually if you prefer.

> Config group "3. Ambient Soundtrack Settings" also contains "Enable ambient soundtrack", "Per-map music volume", and spawn/death/extract enable switches, volumes and max lengths; changing the ambient playback order does not affect the current raid (it applies the next time a raid generates the playlist).

## Ambient Playlist Modes

In-game F1 (ConfigurationManager) → "3. Ambient Soundtrack Settings" → "Ambient Soundtrack playlist selection":

- **CombinedPlaylists** (default): `default_soundtrack` + the current map's folder are merged into one candidate list and ordered together by "Ambient Soundtrack playback order" (Sequential sorts default and map tracks together by file name)
- **MapSpecificPlaylistOnly**: only the current map's folder; falls back to default if empty
- **DefaultPlaylistOnly**: only `default_soundtrack`, ignoring map folders

### Ambient volume and enable switch

- **Enable ambient soundtrack** (default on): when off, stops the custom ambient soundtrack and stops the current ambient music; when turned back on, playlist playback continues.
- **Ambient Soundtrack volume** (default 0.05, 0–1): final volume = Ambient Soundtrack volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier (the headset multiplier applies when wearing a headset). The 0.05 default is intentionally low.
- **Per-map music volume** (default off): when on, hides the global "Ambient Soundtrack volume" and shows 13 `<map name> ambient music volume` entries (top to bottom: Customs/Factory/Ground Zero/Icebreaker/Interchange/Labs/Labyrinth/Lighthouse/Reserve/Shoreline/Streets/Woods/Terminal, each 0–1, default 0.05). These apply to all ambient music in that map (both `map_specific_soundtrack` and `default_soundtrack` tracks), not vanilla SFX; the formula is the same: final volume = that map's ambient music volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier. Unknown maps fall back to 0.05. Spawn and combat music volumes remain separate settings in their own groups and are not affected by map volumes; final spawn volume = Spawn music volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier (affected by "Ambient Soundtrack volume multiplier during combat" in "4. Combat Music Settings").

## Combat Triggers (combat_music)

Any of the following raises the combat timer to the configured duration; combat music loops while it runs:

| Event | Default duration |
|---|---|
| Hit by a bullet | 20 s |
| Shot at (bullets whizzing by) | 12 s |
| Enemy fires within 15 m | 12 s |
| Grenade explodes within 20 m | 12 s |
| You fire your gun | 8 s |

Combat music fades in over 4 s and fades out over 8 s after combat ends (both configurable); ambient and spawn music are ducked while in combat ("Ambient Soundtrack volume multiplier during combat", default 0 = muted). "Enable combat music" (default on) in "4. Combat Music Settings" turns off the custom combat clip, but by default the dynamic combat effect still applies (combat-state timer/fade and in-combat ambient/spawn ducking via the multiplier); enabling "Disable combat state effect when combat music is off" (default off, visible and effective only when combat music is off) makes the combat state no longer affect ambient/spawn volumes when combat music is off (the multiplier does not apply and ambient/spawn music stays at normal volume), and the combat-state settings are hidden leaving only "Enable combat music" and that switch.

## Jukebox Hotkeys

Shared between the menu, in-raid ambient music and hideout music (numpad defaults, rebindable); inside the hideout they follow the selected hideout music source (Menu Music Playlist → controls the continuing menu music, Hideout Playlist → controls the hideout music):

| Key | Action |
|---|---|
| Numpad 5 | Pause / resume |
| Numpad 2 | Restart current track |
| Numpad 4 | Previous track |
| Numpad 6 | Skip to next |

## Duration Limits (the old "5. Duration Limits" section was deleted; settings moved into each sound's group)

The old "5. Duration Limits" section was deleted; max play time settings moved to their channel groups (**0 = unlimited** by default):

- **Spawn music**: "3. Ambient Soundtrack Settings" → "Spawn music max length (seconds)"; fades out and stops at the limit; ambient music starts earlier as a result
- **Death music / Extract music**: "3. Ambient Soundtrack Settings" → "Death music max length (seconds)" and "Extract music max length (seconds)" (the old combined setting is now two separate settings); fades out and stops at the limit on the results screen; the countdown starts when the death/extract results screen is **actually displayed** (it does not run during the preceding black transition)
- **UI sounds**: "6. UI Sound Settings" → "UI sounds max length (seconds)"; one limit for all 13 sounds (including main quest chapter/task sounds); enabling "Per-UI sound duration" hides the global entry and switches to 13 `<sound name> max length (Seconds)` entries (each 0–3600 s, default 0 = unlimited; shown only for enabled slots not hidden by the main quest mapping; main quest events resolved to an ordinary quest slot use that ordinary slot's max length); changes apply immediately to subsequently triggered sounds

This is implemented as playback-time control (fade + stop the source at the deadline); files on disk are never modified. Menu, ambient and combat music are not subject to duration limits.

> Technical note: the SPT 5.0 game build ships without Unity's audio loading module, so the mod decodes audio in managed code and feeds it on demand from a background thread into a ring buffer consumed by Unity's streaming audio callback (`AudioClip.Create(..., stream: true, ...)`); every channel uses streaming playback (UI sounds reuse a small per-file pool of streaming instances, creating a temporary one only when overlapping triggers exceed the pool cap; death/extract results music creates a streaming instance per trigger), so whole playlists are no longer pre-decoded into memory; death/extract and UI sounds still apply volume through `TryPlaySound`'s `volumeScale` (routed through the game interface mixer, so effective loudness includes the game's "Main interface" volume setting): death/extract use "Death music volume" / "Extract music volume", while UI sounds use "UI sounds volume" or "this sound's volume" for the resolved slot (when "Per-UI sound volume" is on; main quest slots resolved to ordinary slots use that ordinary slot's per-sound volume), and UI sound max length is likewise read for the resolved slot (per-sound max length when "Per-UI sound duration" is on — the ordinary slot's max length for mapped main quest slots — otherwise the global "UI sounds max length (seconds)") (a volume of 0 is still passed to `TryPlaySound`, so the custom sound plays silently and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume); UI sounds first resolve the slot via `UiSoundRouting.ResolveSlot` according to the "Main quests use common quest sounds" switch, and when that slot's enable toggle is off they likewise skip the custom sound so the game's vanilla sound plays — these settings are independent of the streaming/pooling mechanism; the main menu, ambient and hideout playlists only order all files in the folder by their playback-order setting (default Random = one shuffle per playlist generation; Sequential = pure file-name lexicographic order) into a path-only list and create streaming AudioClips lazily for the current track and next (next prefetched/prewarmed in the background, failed/corrupt tracks skipped automatically), without probing the whole playlist up front. Duration limits are still playback-time timed fade-outs and never modify audio files. Runtime-created AudioClips can become invalid after scene switches / audio engine resets, so the mod validates audio data and falls back to vanilla sounds or reloads playlists when invalid; on an audio-system reset the main menu playlist only drops the loaded current/next clips and rebuilds them lazily (keeping path order and cursor) instead of recreating the whole playlist; the dedicated hideout playlist keeps the current track index, path order, cursor and pause/park flags on an audio-system reset or unusable loaded clip, drops loaded clips, reloads lazily and replays the same track from 0:00 (no playback-seconds snapshot/restore and no seek; paused/parked states stay silent until unpaused or the next hideout entry, which resumes from 0:00; normal non-reset pause/park still resumes from the remaining seconds); resuming a paused menu track on leaving the hideout or on user unpause also validates the clip first and reloads the playlist when invalid. Created clips set `DontUnloadUnusedAsset`, which only prevents `Resources.UnloadUnusedAssets` from unloading them and does not guard against audio engine resets. One-shot death/extract music and UI sounds (via `PlayOneShot`) are not destroyed while playing: retired clips are released only after playback ends or the duration limit stops them; streaming startup/decode failures are logged with their error. Each of the main menu / ambient / hideout channels performs at most 3 automatic retries per game process (5-second waits after the first all-failed scan; reset recovery does not restore the budget), after which no further automatic retries occur for the rest of the process (the menu falls back to vanilla music while ambient/hideout stay silent); normal playlist generation or entering a new raid/hideout still performs one initial load attempt; an explicit hideout playlist rebuild (e.g. playback-order change) also only performs one normal initial load and does not restore the automatic retry quota. Probed metadata (channels, sample rate, total frames, file length and UTC mtime) is persisted to `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat` (preferred; falls back to `BepInEx\config\FavoriteMusicPlayer\stream-info-cache.dat` when the cache directory is unavailable, or memory-only with one warning if neither works), shared by streaming clip creation and UI sound / death-extract results probing; metadata only, no audio content, safe to delete and rebuilt automatically; file size/mtime changes invalidate and re-probe; the second launch hits the cache and skips probing, and streaming creation never pre-probes the whole playlist. The format is versioned binary (magic `FMPSCHE1`) with atomic writes, max 10,000 entries / 8 MiB (over 10,000 writes the first 10,000 with an aggregate warning; over-long paths are skipped on save; duplicate paths keep the last valid entry; a corrupt file is ignored as a whole with one warning and rebuilt), the cache is checked at most once every 3 seconds, the dirty-save debounce is 10 seconds with background saving (abrupt exit may lose the last ~10 seconds), and the background incremental prune validates at most 200 entries every 20 minutes (file stamps are checked on a background thread and removals are applied on the main thread, so the whole cache is never stat-ed on the main thread), and never writes to music folders or the game install directory.

## Formats & Tips

- Supported extensions: `.wav` `.ogg` `.mp2` `.mp3` `.aiff` `.flac`
- The SPT 5.0 game build removed Unity's audio loading module; audio is decoded in pure managed code by the mod (own WAV/AIFF parsers, NVorbis for OGG, NLayer for MP2/MP3, PureFlac for FLAC) and streamed into Unity's audio callback. The 4.x `.s3m` `.it` `.mod` `.xm` `.xma` `.vag` formats are no longer loaded
- `.ogg`, `.mp3` or `.flac` are recommended (small files or lossless compression); `.flac` or `.wav` for lossless quality
- Avoid exotic formats; loudness differs between sources — normalize your tracks beforehand for a consistent experience
