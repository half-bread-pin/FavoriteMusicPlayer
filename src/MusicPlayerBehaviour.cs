using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using FavoriteMusicPlayer.Patches;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;
using HeadsetClass = EFT.InventoryLogic.Headphones;

namespace FavoriteMusicPlayer
{
    // Per-frame music state machine of the plugin. Attached via Plugin.AddComponent; owns the
    // raid/hideout playback logic and creates the plugin's own AudioSources on its GameObject.
    public class MusicPlayerBehaviour : MonoBehaviour
    {
        public MusicPlayerBehaviour(IntPtr pointer) : base(pointer) { }

        // Raid audio loading and spawn state.
        private bool HasStartedLoadingAudio = false;
        private AudioClip spawnTrackClip;
        private bool spawnTrackHasPlayed = false;
        private bool spawnTimerActive = false;
        private float spawnEndTime = 0f;
        private List<AudioClip> combatMusicClipList = new List<AudioClip>();
        private bool combatMusicReady = false;
        // Combat track startup failures: a clip whose streaming startup failed is skipped; when
        // every track has failed the failure marks are cleared for the next rotation so transient
        // failures can recover instead of silencing combat music for the rest of the raid.
        private readonly HashSet<AudioClip> failedCombatClips = new HashSet<AudioClip>();
        private readonly HashSet<AudioClip> combatFailureLoggedClips = new HashSet<AudioClip>();
        private float nextCombatPlayAttemptTime = 0f;
        private bool combatAllFailedWarned = false;
        private const float CombatPlayRetryDelaySeconds = 2f;
        // Set once the disabled ambient channel has released its loaded clips and prewarm state.
        private bool soundtrackDisabledCleanupDone = false;
        private Dictionary<EnvironmentType, float> environmentDict = new Dictionary<EnvironmentType, float>
        {
            [EnvironmentType.Outdoor] = 1f
        };

        // Raid/hideout loader generations: a transition or reset invalidates older async continuations
        // so they cannot mutate shared track lists or playback state of the new session.
        private static int raidGeneration = 0;
        private static CancellationTokenSource raidLoadCts;
        private static bool raidSessionActive = false;
        // Returning from a raid runs a one-time UI sound clip reload and raid-end cache cleanup once
        // per raid session.
        private static bool menuResumeTasksPending = false;

        // Hideout state.
        private static bool prevInHideout = false;
        internal static bool HasStartedLoadingHideoutAudio = false;
        // Whether the game's menu-channel volume fade tween has been killed for this hideout visit.
        private static bool hideoutMenuTweenKilled = false;
        // Warn once when the menu music source is missing to avoid logging every frame.
        private static bool hideoutMenuVolumeWarned = false;
        // Set when the hideout playback order changes while the hideout playlist is playing: the
        // current track keeps playing, and ParkHideoutPlaylist discards the old playlist on exit or
        // source switch so the next hideout visit rebuilds it with the new order.
        private static bool orderChangeRebuildPending = false;

        internal void Update()
        {
            StreamingAudio.TickPersistentCache();
            Plugin.TickSettingsRefresh();
            if (Plugin.ConsumeAudioSystemReset())
            {
                try
                {
                    MenuMusicPatch.HandleAudioSystemReset();
                }
                catch (Exception e)
                {
                    Plugin.LogSource?.LogError("处理音频系统重置时出错: " + e);
                }
                try
                {
                    HideoutMusicJukebox.HandleAudioSystemReset();
                }
                catch (Exception e)
                {
                    Plugin.LogSource?.LogError("处理藏身处音频系统重置时出错: " + e);
                }
            }
            Scheduler.Tick();
            Plugin.ProcessRetiredClips();
            Plugin.ProcessDucks();
            StreamingAudio.ReleaseUnusedSessions();

            // Hideout detection: the hideout GameWorld stays cached after leaving the hideout, so
            // LocationId alone is not enough. InHideout = world is hideout && (first load in progress
            // || hideout UI shown). HideoutGame is the active game only while the hideout is loaded;
            // Status Running covers the first loading screen, HideoutShown is driven by the hideout patches.
            var gameWorld = Singleton<GameWorld>.Instance;
            bool worldInHideout = gameWorld != null && gameWorld.LocationId == "hideout";
            var hideoutGame = Singleton<AbstractGame>.Instance;
            bool hideoutLoading = worldInHideout && hideoutGame != null
                && hideoutGame.TryCast<HideoutGame>() != null
                && hideoutGame.Status == GameStatus.Running;
            bool inHideout = worldInHideout && (hideoutLoading || Plugin.HideoutShown);
            Plugin.InHideout = inHideout;
            Plugin.HideoutMusicActive = inHideout && Plugin.HideoutMusicEnabled.Value
                && Plugin.HideoutMusicPlaylist != null
                && Plugin.HideoutMusicPlaylist.Value == Plugin.EHideoutMusicPlaylist.HideoutPlaylist;

            // Enter/exit edges trigger one-time actions; per-frame hideout behavior is maintained by UpdateHideoutMusic.
            if (inHideout && !prevInHideout)
            {
                OnHideoutEntered();
            }
            else if (!inHideout && prevInHideout)
            {
                OnHideoutLeft();
            }
            prevInHideout = inHideout;

            // Raid session edges: reset playback once on entering/leaving a raid (backup in case the
            // world dispose patch did not fire in this transition).
            if (Plugin.InRaid && !raidSessionActive)
            {
                raidSessionActive = true;
                ResetRaidPlayback();
                MenuMusicPatch.OnRaidStarted();
                menuResumeTasksPending = true;
            }
            else if (!Plugin.InRaid && raidSessionActive)
            {
                raidSessionActive = false;
                ResetRaidPlayback();
            }

            MenuMusicPatch.TickMenuMusicEnableState(inHideout);

            MenuMusicJukebox.MenuMusicControls();
            // The hideout branch must run before the !InRaid / in-raid branches: the hideout never
            // calls GameWorld.OnGameStarted (InRaid stays false there), and the menu branch would
            // reset the raid loading flags.
            if (inHideout)
            {
                UpdateHideoutMusic();
                MenuMusicPatch.RecordMenuSourceState();
                return;
            }
            if (!Plugin.InRaid)
            {
                if (menuResumeTasksPending)
                {
                    menuResumeTasksPending = false;
                    UISoundsPatch.LoadUIClips();
                    // Returning to the menu ends the raid-end use case; release cached death/extract clips
                    // (deferred safely if the results clip is still playing).
                    RaidEndMusicPatch.ResetCache();
                }
                if (!MenuMusicPatch.HasReloadedAudio)
                {
                    MenuMusicPatch.LoadAudioClips();
                }
                MenuMusicPatch.TickMenuMusicRecovery();
                MenuMusicPatch.RecordMenuSourceState();
                SoundtrackJukebox.soundtrackCalled = false;
                HasStartedLoadingAudio = false;
                spawnTrackHasPlayed = false;
                if (spawnTrackClip != null)
                {
                    Plugin.RetireAudioClip(spawnTrackClip);
                    spawnTrackClip = null;
                }
                spawnTimerActive = false;
                return;
            }

            MenuMusicPatch.RecordMenuSourceState();
            if (gameWorld == null || gameWorld.MainPlayer == null)
            {
                return;
            }

            if (Audio.soundtrackAudioSource == null)
            {
                Audio.soundtrackAudioSource = gameObject.AddComponent<AudioSource>();
                Audio.spawnAudioSource = gameObject.AddComponent<AudioSource>();
                Audio.combatAudioSource = gameObject.AddComponent<AudioSource>();
                Plugin.LogWarning("AudioSources added to game");
            }
            RecoverInvalidRaidAudioIfNeeded();
            PrepareRaidAudioClips();

            var currentGame = Singleton<AbstractGame>.Instance;
            if (currentGame == null || currentGame.Status != GameStatus.Started)
            {
                return;
            }

            CombatMusic();
            VolumeSetter();
            PlaySpawnMusic();
            ProcessSpawnFade();
            SoundtrackJukebox.SoundtrackControls();
            SoundtrackJukebox.soundtrackCalled = true;
            SoundtrackJukebox.PlaySoundtrack();
            MaintainAmbientChannelCleanup();
        }

        // Called when the raid world is disposed: treat the raid session as ended immediately.
        internal static void OnRaidWorldDisposed()
        {
            raidSessionActive = false;
            ResetRaidPlayback();
        }

        // Stops and clears all raid-owned playback, invalidates in-flight raid loaders and resets
        // jukebox pause/timer state so nothing bleeds into results, menu or the next raid.
        internal static void ResetRaidPlayback()
        {
            raidGeneration++;
            CancelRaidLoading();
            SoundtrackJukebox.ResetState();
            MenuMusicJukebox.ResetState();
            if (Plugin.Behaviour != null)
            {
                Plugin.Behaviour.ResetRaidPlaybackState();
            }
        }

        private void ResetRaidPlaybackState()
        {
            AudioClip oldSpawnTrackClip = spawnTrackClip;
            HasStartedLoadingAudio = false;
            Plugin.HasFinishedLoadingAudio = false;
            spawnTrackHasPlayed = false;
            spawnTrackClip = null;
            spawnTimerActive = false;
            spawnEndTime = 0f;
            combatMusicReady = false;
            ResetCombatRetryState();
            soundtrackDisabledCleanupDone = false;
            Plugin.combatTimer = 0f;
            Plugin.lerp = 0f;
            StopAndClearSource(Audio.spawnAudioSource);
            StopAndClearSource(Audio.soundtrackAudioSource);
            StopAndClearSource(Audio.combatAudioSource);
            Plugin.RetireAndClearAudioClips(combatMusicClipList);
            SoundtrackJukebox.Playlist.Clear();
            Plugin.RetireAudioClip(oldSpawnTrackClip);
        }

        private static void StopAndClearSource(AudioSource source)
        {
            if (source == null)
            {
                return;
            }
            source.Stop();
            source.loop = false;
            source.clip = null;
        }

        private static void CancelRaidLoading()
        {
            CancellationTokenSource cts = raidLoadCts;
            raidLoadCts = null;
            if (cts != null)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        private static bool IsRaidLoadValid(int generation, CancellationToken token)
        {
            return generation == raidGeneration && !token.IsCancellationRequested;
        }

        // ============ 藏身处音乐 ============
        // The hideout path never calls GameWorld.OnGameStarted (InRaid stays false), and the game
        // does not restart menu music after leaving the hideout (only FadeBackgroundMusic restores
        // the menu channel volume). Pausing and resuming the menu playlist is therefore driven by
        // the enter/exit edges below.

        // Hideout enter edge: pause the main menu playlist. With the hideout playlist source the
        // menu chain stays paused for the whole visit; with the menu music source it resumes from
        // the pause point once loading finishes (UpdateHideoutMusic).
        private static void OnHideoutEntered()
        {
            MenuMusicJukebox.PauseForHideout();
            Plugin.LogInfo("进入藏身处：主菜单歌单已暂停（来源=" + (Plugin.HideoutMusicActive ? "藏身处歌单" : "主菜单歌单") + "）");
        }

        // Hideout leave edge: park the hideout playlist (keeps clips and position for the next visit),
        // resume the main menu playlist and reset menu volume takeover so the game's fade-in works.
        private static void OnHideoutLeft()
        {
            ParkHideoutPlaylist();
            MenuMusicJukebox.ResumeForHideout();
            hideoutMenuTweenKilled = false;
            hideoutMenuVolumeWarned = false;
            Plugin.LogInfo("离开藏身处：藏身处歌单已停靠，主菜单歌单已恢复");
        }

        private void UpdateHideoutMusic()
        {
            var currentGame = Singleton<AbstractGame>.Instance;
            if (currentGame == null || currentGame.Status != GameStatus.Started)
            {
                // Loading period: the paused main menu playlist stays silent and the hideout playlist does not start.
                return;
            }

            if (!Plugin.HideoutMusicEnabled.Value)
            {
                // Hideout music disabled: menu stays paused for the whole visit and nothing custom plays.
                ParkHideoutPlaylist();
                MenuMusicJukebox.PauseForHideout();
                return;
            }

            if (Plugin.HideoutMusicActive)
            {
                // Hideout playlist source: keep the main menu playlist paused (covers switching the source mid-visit).
                MenuMusicJukebox.PauseForHideout();
                if (Audio.hideoutAudioSource == null)
                {
                    Audio.hideoutAudioSource = gameObject.AddComponent<AudioSource>();
                    Plugin.LogWarning("藏身处音乐 AudioSource added to game");
                }
                if (HasStartedLoadingHideoutAudio && HideoutMusicJukebox.Playlist.AnyLoadedClipUnusable())
                {
                    HideoutMusicJukebox.RecoverInvalidClips();
                }
                PrepareHideoutAudioClips();
                // The hideout channel volume follows the config value directly (no indoor/headset multipliers).
                // The menu channel is left untouched: its playlist is paused and the game's fades handle it.
                Audio.AdjustVolume(Audio.hideoutAudioSource, Plugin.HideoutMusicVolume.Value);
                // Resume a playlist parked on the previous exit (no-op when nothing is parked).
                HideoutMusicJukebox.ResumeIfParked();
                HideoutMusicJukebox.HideoutControls();
                HideoutMusicJukebox.hideoutCalled = true;
                HideoutMusicJukebox.PlayHideoutMusic();
            }
            else
            {
                // Menu music playlist source: resume the paused menu playlist after loading finishes
                // (no-op once resumed); switching back to this source mid-visit parks the hideout playlist.
                ParkHideoutPlaylist();
                MenuMusicJukebox.ResumeForHideout();
                FadeMenuMusicInHideout(Plugin.HideoutMusicVolume.Value);
                MenuMusicPatch.EnsureMenuMusicPlayingInHideout();
            }
        }

        // Takes over the main menu channel volume inside the hideout. The game fades the menu channel
        // to 0 when entering the hideout; this kills that tween once per visit and moves the volume
        // smoothly towards the target value each frame. The game fades the channel back to 1 on exit.
        private static void FadeMenuMusicInHideout(float target)
        {
            if (Audio.menuMusicAudioSource == null)
            {
                if (!hideoutMenuVolumeWarned)
                {
                    hideoutMenuVolumeWarned = true;
                    Plugin.LogWarning("主菜单音乐声道尚未捕获（MenuMusicPatch 未生效或尚未触发过），藏身处内无法续播主菜单音乐");
                }
                return;
            }
            if (!hideoutMenuTweenKilled)
            {
                hideoutMenuTweenKilled = true;
                // Kill all tweens on the menu channel (the game's enter-hideout fade) so it cannot
                // overwrite the volume written here.
                DG.Tweening.DOTween.Kill(Audio.menuMusicAudioSource);
                Plugin.LogInfo("藏身处内接管主菜单音乐音量（已终止游戏的音量渐隐 tween）");
            }
            // 0.5 per second ≈ a 2 second transition, matching the game's own fade timing.
            Audio.menuMusicAudioSource.volume = Mathf.MoveTowards(Audio.menuMusicAudioSource.volume, target, Time.deltaTime * 0.5f);
        }

        // Main thread: called when HideoutMusicPlaybackOrder changes. While the dedicated hideout
        // playlist is active inside the hideout, playback is not interrupted; the old playlist is
        // marked so ParkHideoutPlaylist discards it on exit or source switch and the next visit
        // rebuilds it with the new order. In every other case (not in hideout, parked, or the menu
        // music source selected) the hideout playlist is discarded immediately.
        internal static void OnHideoutPlaybackOrderChanged()
        {
            if (Plugin.InHideout && Plugin.HideoutMusicActive)
            {
                orderChangeRebuildPending = true;
                Plugin.LogInfo("藏身处歌单播放方式已变更：不打断当前播放，离开藏身处或切换来源时丢弃旧歌单");
                return;
            }
            Plugin.LogInfo("藏身处歌单播放方式已变更：立即丢弃藏身处歌单，下次进入藏身处按新顺序重建");
            DiscardHideoutPlaylist();
        }

        // Parks the hideout playlist (on hideout exit or when switching to the menu music source):
        // pauses the channel, cancels the track timer and records the remaining time. The clip list,
        // track cursor and AudioClips are kept; the next hideout visit resumes from the pause point.
        // When the playback position was invalidated (audio reset, invalid clip), the track keeps
        // its index and pending target and the next visit reloads it from the start. Every step is
        // guarded so repeated calls and never-played states are no-ops.
        private static void ParkHideoutPlaylist()
        {
            // An order change while playing invalidates the parked playlist: discard it instead of
            // parking so the next visit rebuilds with the new order. Checked before the source null guard.
            if (orderChangeRebuildPending)
            {
                DiscardHideoutPlaylist();
                return;
            }
            // A position-lost parked playlist is already inert; repeated per-frame park calls keep
            // pending/currentIndex/parkedPositionLost without stopping or logging again.
            if (HideoutMusicJukebox.Parked && HideoutMusicJukebox.parkedPositionLost)
            {
                HideoutMusicJukebox.CancelTimer();
                HideoutMusicJukebox.hideoutCalled = false;
                return;
            }
            AudioSource source = Audio.hideoutAudioSource;
            if (source == null)
            {
                return;
            }
            int count = HideoutMusicJukebox.Playlist.Count;
            bool positionLost = HideoutMusicJukebox.pausedPositionLost
                || HideoutMusicJukebox.parkedPositionLost
                || HideoutMusicJukebox.pendingPlayIndex >= 0
                || ((source.isPlaying || HideoutMusicJukebox.UserPaused) && !Plugin.IsClipUsable(source.clip));
            if (positionLost)
            {
                if (HideoutMusicJukebox.pendingPlayIndex < 0)
                {
                    int current = HideoutMusicJukebox.ClampIndex(HideoutMusicJukebox.currentIndex, count);
                    if (current >= 0)
                    {
                        HideoutMusicJukebox.pendingPlayIndex = current;
                    }
                }
                // Do not read remaining time from an unusable clip; the next visit reloads from 0.
                source.Stop();
                HideoutMusicJukebox.Parked = true;
                HideoutMusicJukebox.ParkedRemaining = 0f;
                HideoutMusicJukebox.parkedPositionLost = true;
                HideoutMusicJukebox.activePlaying = false;
                HideoutMusicJukebox.CancelTimer();
                HideoutMusicJukebox.hideoutCalled = false;
                HideoutMusicJukebox.ClearUserPauseState();
                Plugin.LogInfo("藏身处歌单已停靠（播放位置已失效，下次进入藏身处从曲首重新恢复）");
                return;
            }
            // A user pause inside the hideout is also absorbed as a park at the user's pause position.
            if (source.isPlaying || HideoutMusicJukebox.UserPaused)
            {
                if (source.isPlaying)
                {
                    source.Pause();
                    HideoutMusicJukebox.ParkedRemaining = source.clip.length - source.time;
                }
                else
                {
                    HideoutMusicJukebox.ParkedRemaining = HideoutMusicJukebox.UserPausedRemaining;
                }
                HideoutMusicJukebox.Parked = true;
                HideoutMusicJukebox.parkedPositionLost = false;
                Plugin.LogInfo("藏身处歌单已停靠（剩余 " + HideoutMusicJukebox.ParkedRemaining.ToString("F0") + "s，下次进入藏身处续播）");
            }
            HideoutMusicJukebox.activePlaying = false;
            HideoutMusicJukebox.CancelTimer();
            HideoutMusicJukebox.hideoutCalled = false;
            HideoutMusicJukebox.ClearUserPauseState();
        }

        // Discards the current hideout playlist and all parked/paused state, resetting the loader
        // flags and playback state so the next visit / next frame rebuilds it from scratch.
        // The retry tracker is intentionally left untouched.
        private static void DiscardHideoutPlaylist()
        {
            if (Audio.hideoutAudioSource != null)
            {
                Audio.hideoutAudioSource.Stop();
                Audio.hideoutAudioSource.clip = null;
            }
            HideoutMusicJukebox.CancelTimer();
            HideoutMusicJukebox.hideoutCalled = false;
            HideoutMusicJukebox.ResetPauseState();
            HasStartedLoadingHideoutAudio = false;
            Plugin.HasFinishedLoadingHideoutAudio = false;
            orderChangeRebuildPending = false;
            HideoutMusicJukebox.Playlist.Clear();
        }

        // Prepares the hideout path playlist once when entering the hideout with the hideout playlist source.
        private void PrepareHideoutAudioClips()
        {
            if (!HasStartedLoadingHideoutAudio)
            {
                HasStartedLoadingHideoutAudio = true;
                BuildHideoutPlaylist();
            }
        }

        private void BuildHideoutPlaylist()
        {
            // This build uses the current HideoutMusicPlaybackOrder setting, so any pending
            // rebuild marker from the previous order is obsolete.
            orderChangeRebuildPending = false;
            Plugin.HasFinishedLoadingHideoutAudio = false;
            HideoutMusicJukebox.CancelTimer();
            HideoutMusicJukebox.ResetPauseState();
            List<string> candidates = new List<string>(Plugin.hideoutTrackList);
            if (Plugin.IsNullOrEmpty(candidates))
            {
                HideoutMusicJukebox.Playlist.Clear();
                Plugin.LogWarning("藏身处歌单为空（HideoutMusic 文件夹没有音频文件），藏身处内不播放音乐。文件夹位置见启动日志。");
                Plugin.HasFinishedLoadingHideoutAudio = true;
                return;
            }
            Plugin.EPlaylistOrder order = Plugin.HideoutMusicPlaybackOrder.Value;
            HideoutMusicJukebox.Playlist.Reset(candidates, order);
            HideoutMusicJukebox.BeginNewPlaylistGeneration();
            Plugin.LogInfo("藏身处歌单已生成（" + HideoutMusicJukebox.Playlist.Count + " 首，按需加载，播放方式=" + Plugin.GetPlaybackOrderDisplayName(order) + "）");
            if (HideoutMusicJukebox.Playlist.Count > 0)
            {
                Plugin.LogInfo("藏身处歌单顺序: " + HideoutMusicJukebox.Playlist.GetOrderDescription());
            }
            Plugin.HasFinishedLoadingHideoutAudio = true;
            int count = HideoutMusicJukebox.Playlist.Count;
            int next = count > 1 ? HideoutMusicJukebox.Playlist.FindNextPlayable(1) : 0;
            HideoutMusicJukebox.Playlist.SetWindow(0, next);
            HideoutMusicJukebox.Playlist.GetOrStartLoad(0, prewarm: true);
            if (next > 0)
            {
                HideoutMusicJukebox.Playlist.GetOrStartLoad(next, prewarm: true);
            }
        }

        // ============ 局内音乐 ============

        private void BuildAmbientSoundtrackPlaylist()
        {
            Plugin.HasFinishedLoadingAudio = false;
            List<string> tracksToPlay = new List<string>();
            string location = Singleton<GameWorld>.Instance.MainPlayer.Location;
            Plugin.LogInfo("Map is " + location + ".");

            // Case-insensitive map lookup; unknown maps fall back to the default playlist.
            string[] mapTracks = Array.Empty<string>();
            if (Plugin.MapFolderNames.TryGetValue(location, out string mapFolder))
            {
                mapTracks = Plugin.GetAudioFiles(Path.Combine(Plugin.MapSpecificDir, mapFolder)).ToArray();
            }
            else
            {
                Plugin.LogWarning("未识别的地图 ID \"" + location + "\"，使用默认歌单。");
            }

            if (Plugin.IsNullOrEmpty(mapTracks) || Plugin.SoundtrackPlaylist.Value == Plugin.ESoundtrackPlaylist.DefaultPlaylistOnly)
            {
                tracksToPlay.AddRange(Plugin.defaultTrackList);
            }
            else if (Plugin.SoundtrackPlaylist.Value == Plugin.ESoundtrackPlaylist.CombinedPlaylists)
            {
                tracksToPlay.AddRange(Plugin.defaultTrackList);
                tracksToPlay.AddRange(mapTracks);
            }
            else if (Plugin.SoundtrackPlaylist.Value == Plugin.ESoundtrackPlaylist.MapSpecificPlaylistOnly)
            {
                tracksToPlay.AddRange(mapTracks);
            }
            // Combined tracks are merged into one list above before ordering, so Sequential sorts
            // default and map tracks together.
            Plugin.EPlaylistOrder order = Plugin.AmbientSoundtrackPlaybackOrder.Value;
            SoundtrackJukebox.Playlist.Reset(tracksToPlay, order);
            SoundtrackJukebox.BeginNewPlaylistGeneration();
            if (SoundtrackJukebox.Playlist.Count == 0)
            {
                Plugin.LogInfo("环境音乐歌单为空（无可用音频文件）");
                return;
            }
            Plugin.LogInfo("环境歌单已生成（" + SoundtrackJukebox.Playlist.Count + " 首，按需加载，播放方式=" + Plugin.GetPlaybackOrderDisplayName(order) + "）");
            if (SoundtrackJukebox.Playlist.Count > 0)
            {
                Plugin.LogInfo("环境音乐歌单顺序: " + SoundtrackJukebox.Playlist.GetOrderDescription());
            }
            if (!Plugin.AmbientMusicEnabled.Value)
            {
                Plugin.LogInfo("环境音乐已关闭，仅生成环境路径歌单，不加载音频");
                return;
            }
            int count = SoundtrackJukebox.Playlist.Count;
            int next = count > 1 ? SoundtrackJukebox.Playlist.FindNextPlayable(1) : 0;
            SoundtrackJukebox.Playlist.SetWindow(0, next);
            SoundtrackJukebox.Playlist.GetOrStartLoad(0, prewarm: true);
            if (next > 0)
            {
                SoundtrackJukebox.Playlist.GetOrStartLoad(next, prewarm: true);
            }
        }

        private void CombatLerp()
        {
            // 战斗音乐声道只在启用战斗音乐时调整音量；环境音乐与出生音乐始终按战斗渐变值缩放。
            if (Plugin.CombatMusicEnabled.Value && Audio.combatAudioSource != null)
            {
                Audio.AdjustVolume(Audio.combatAudioSource, Mathf.Lerp(0f, Plugin.combatMusicVolume, Plugin.lerp));
            }
            Audio.AdjustVolume(Audio.soundtrackAudioSource, Mathf.Lerp(Plugin.soundtrackVolume, Plugin.AmbientCombatMultiplier.Value * Plugin.soundtrackVolume, Plugin.lerp));
            Audio.AdjustVolume(Audio.spawnAudioSource, Mathf.Lerp(Plugin.spawnMusicVolume, Plugin.AmbientCombatMultiplier.Value * Plugin.spawnMusicVolume, Plugin.lerp));
        }

        // 战斗音乐关闭但未停用战斗状态影响时，沿用战斗计时器与淡入淡出推进渐变，
        // 只调整环境音乐与出生音乐音量，不播放战斗音乐。
        private void CombatStateLerpWithoutMusic()
        {
            if (Plugin.lerp < 0f)
            {
                Plugin.lerp = 0f;
            }
            if (Plugin.combatTimer > 0f)
            {
                // 启用战斗音乐时 lerp 可能单次超过 1，先限制上限避免插值超出目标倍率。
                if (Plugin.lerp > 1f)
                {
                    Plugin.lerp = 1f;
                }
                CombatLerp();
                if (Plugin.lerp < 1f)
                {
                    Plugin.lerp += Time.deltaTime / Plugin.CombatInFader.Value;
                    if (Plugin.lerp > 1f)
                    {
                        Plugin.lerp = 1f;
                    }
                }
                Plugin.combatTimer -= Time.deltaTime;
            }
            else if (Plugin.lerp > 0f)
            {
                if (Plugin.lerp > 1f)
                {
                    Plugin.lerp = 1f;
                }
                Plugin.combatTimer = 0f;
                CombatLerp();
                Plugin.lerp -= Time.deltaTime / Plugin.CombatOutFader.Value;
                if (Plugin.lerp <= 0f)
                {
                    Plugin.lerp = 0f;
                }
            }
        }

        private void CombatMusic()
        {
            if (!Plugin.CombatMusicEnabled.Value)
            {
                AudioSource disabledSource = Audio.combatAudioSource;
                if (disabledSource != null)
                {
                    if (disabledSource.loop)
                    {
                        disabledSource.loop = false;
                    }
                    if (disabledSource.isPlaying)
                    {
                        disabledSource.Stop();
                    }
                    if (disabledSource.clip != null)
                    {
                        disabledSource.clip = null;
                    }
                }
                // 保留已加载的战斗曲目列表以便中途重新开启后恢复；列表为空时 ready 与失败状态失效。
                if (Plugin.IsNullOrEmpty(combatMusicClipList))
                {
                    combatMusicReady = false;
                    ResetCombatRetryState();
                }
                if (Plugin.CombatMusicOffDisablesCombatEffect.Value)
                {
                    Plugin.lerp = 0f;
                    Plugin.combatTimer = 0f;
                    return;
                }
                CombatStateLerpWithoutMusic();
                return;
            }
            if (Plugin.lerp < 0f)
            {
                Plugin.lerp = 0f;
            }
            AudioSource combatSource = Audio.combatAudioSource;
            if (Plugin.combatTimer > 0f)
            {
                // Starting the combat track never blocks the combat timer or the lerp progression:
                // the ambient/spawn ducking still applies when no clip is playable yet.
                if (combatSource != null && !combatSource.isPlaying)
                {
                    TryStartCombatMusic(combatSource);
                }
                if (Plugin.lerp > 1f)
                {
                    Plugin.lerp = 1f;
                }
                CombatLerp();
                if (Plugin.lerp < 1f)
                {
                    Plugin.lerp += Time.deltaTime / Plugin.CombatInFader.Value;
                    if (Plugin.lerp > 1f)
                    {
                        Plugin.lerp = 1f;
                    }
                }
                Plugin.combatTimer -= Time.deltaTime;
                return;
            }
            // When the combat timer runs out, the AudioSource will only stop playing once it's done fading out.
            // If the player re-enters combat in the middle of fading out, the music will smoothly fade back in from the volume it faded out to.
            Plugin.combatTimer = 0f;
            bool sourcePlaying = combatSource != null && combatSource.isPlaying;
            if (!sourcePlaying && Plugin.lerp <= 0f)
            {
                Plugin.lerp = 0f;
                return;
            }
            if (Plugin.lerp > 1f)
            {
                Plugin.lerp = 1f;
            }
            CombatLerp();
            Plugin.lerp -= Time.deltaTime / Plugin.CombatOutFader.Value;
            if (Plugin.lerp <= 0f)
            {
                Plugin.lerp = 0f;
                if (sourcePlaying)
                {
                    combatSource.loop = false;
                    combatSource.Stop();
                    // The combat AudioSource's clip will be randomly selected each time the combat music stops
                    combatSource.clip = PickNextCombatClip();
                }
            }
        }

        // Starts the combat source for an active combat state. A failed streaming startup is
        // treated as that single track failing: the track is skipped, the next usable track is
        // selected and the next startup attempt waits for a short cooldown. When every usable
        // track has failed, the failure marks are cleared so the playlist rotates again instead
        // of staying silent for the rest of the raid.
        private void TryStartCombatMusic(AudioSource source)
        {
            if (source == null)
            {
                return;
            }
            if (!combatMusicReady || Plugin.IsNullOrEmpty(combatMusicClipList))
            {
                source.loop = false;
                return;
            }
            if (Time.unscaledTime < nextCombatPlayAttemptTime)
            {
                source.loop = false;
                return;
            }
            if (source.clip == null || !Plugin.IsClipUsable(source.clip) || failedCombatClips.Contains(source.clip))
            {
                source.clip = PickNextCombatClip();
            }
            if (source.clip == null)
            {
                source.loop = false;
                return;
            }
            AudioClip clip = source.clip;
            // Only the first failed startup of a clip in a rotation writes the detailed error;
            // later cooldown retries rely on the one-time warning below.
            bool firstFailure = !combatFailureLoggedClips.Contains(clip);
            if (StreamingAudio.PrepareForPlay(clip, logFailure: firstFailure))
            {
                nextCombatPlayAttemptTime = 0f;
                source.loop = true;
                source.Play();
                return;
            }
            failedCombatClips.Add(clip);
            if (combatFailureLoggedClips.Add(clip))
            {
                Plugin.LogWarning("战斗音乐流式播放启动失败，跳过: " + clip.name);
            }
            source.loop = false;
            source.clip = null;
            nextCombatPlayAttemptTime = Time.unscaledTime + CombatPlayRetryDelaySeconds;
            source.clip = PickNextCombatClip();
        }

        // Picks a random usable combat clip that has not failed startup. Failed tracks are not
        // picked again until every usable track has failed; then the marks are cleared for a new
        // rotation so transient failures can recover.
        private AudioClip PickNextCombatClip()
        {
            if (Plugin.IsNullOrEmpty(combatMusicClipList))
            {
                return null;
            }
            int usableCount = 0;
            int availableCount = 0;
            for (int i = 0; i < combatMusicClipList.Count; i++)
            {
                AudioClip clip = combatMusicClipList[i];
                if (!Plugin.IsClipUsable(clip))
                {
                    continue;
                }
                usableCount++;
                if (!failedCombatClips.Contains(clip))
                {
                    availableCount++;
                }
            }
            if (usableCount == 0)
            {
                return null;
            }
            if (availableCount == 0)
            {
                failedCombatClips.Clear();
                if (!combatAllFailedWarned)
                {
                    combatAllFailedWarned = true;
                    Plugin.LogWarning("战斗音乐所有曲目启动失败，稍后轮换重试");
                }
                availableCount = usableCount;
            }
            int pick = Plugin.rand.Next(availableCount);
            for (int i = 0; i < combatMusicClipList.Count; i++)
            {
                AudioClip clip = combatMusicClipList[i];
                if (!Plugin.IsClipUsable(clip) || failedCombatClips.Contains(clip))
                {
                    continue;
                }
                if (pick == 0)
                {
                    return clip;
                }
                pick--;
            }
            return null;
        }

        private void ResetCombatRetryState()
        {
            failedCombatClips.Clear();
            combatFailureLoggedClips.Clear();
            nextCombatPlayAttemptTime = 0f;
            combatAllFailedWarned = false;
        }

        private void VolumeSetter()
        {
            // Headset detection adapted from Fontaine's Realism Mod.
            var mainPlayer = Singleton<GameWorld>.Instance.MainPlayer;
            var equipment = mainPlayer.Equipment;
            if (equipment != null)
            {
                CompoundItem headwear = equipment.GetSlot(EquipmentSlot.Headwear)?.ContainedItem?.TryCast<CompoundItem>();
                HeadsetClass headset = equipment.GetSlot(EquipmentSlot.Earpiece)?.ContainedItem?.TryCast<HeadsetClass>()
                    ?? FindHeadphonesInHeadwear(headwear);
                if (headset != null)
                {
                    Plugin.headsetMultiplier = Plugin.HeadsetMultiplier.Value;
                }
                else
                {
                    Plugin.headsetMultiplier = 1f;
                }
            }
            else
            {
                Plugin.headsetMultiplier = 1f;
            }

            // Each in-raid AudioSource volume = configured volume * indoor multiplier * headset multiplier.
            environmentDict[EnvironmentType.Indoor] = Plugin.IndoorMultiplier.Value;

            Plugin.soundtrackVolume = Plugin.GetAmbientMusicBaseVolume(mainPlayer.Location) * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;
            Plugin.spawnMusicVolume = Plugin.SpawnMusicVolume.Value * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;
            Plugin.combatMusicVolume = Plugin.CombatMusicVolume.Value * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;

            // 战斗声道播放中，或战斗状态正在驱动音量渐变时，由 CombatLerp 负责环境/出生音量，避免此处覆盖。
            bool combatMusicPlaying = Audio.combatAudioSource != null && Audio.combatAudioSource.isPlaying;
            bool combatStateDrivesVolumes = combatMusicPlaying || Plugin.lerp > 0f;
            if (!combatStateDrivesVolumes)
            {
                Audio.AdjustVolume(Audio.soundtrackAudioSource, Plugin.soundtrackVolume);
                Audio.AdjustVolume(Audio.spawnAudioSource, Plugin.spawnMusicVolume);
            }
            if (Plugin.lerp >= 1)
            {
                Audio.AdjustVolume(Audio.combatAudioSource, Plugin.combatMusicVolume);
            }
        }

        // Finds a headset item inside the headwear item's contents (helmet-mounted headsets).
        // Interop items are returned as Item wrappers, so TryCast is required for the runtime type check.
        private static HeadsetClass FindHeadphonesInHeadwear(CompoundItem headwear)
        {
            if (headwear == null)
            {
                return null;
            }
            var items = ItemExtensions.GetAllItemsFromCollection(headwear);
            if (items == null)
            {
                return null;
            }
            foreach (Item item in items)
            {
                if (item == null)
                {
                    continue;
                }
                HeadsetClass headphones = item.TryCast<HeadsetClass>();
                if (headphones != null)
                {
                    return headphones;
                }
            }
            return null;
        }

        // Runtime-created AudioClips can lose their audio data after a scene switch or audio
        // engine reset. If any loaded raid clip became unusable, stop the current raid channels,
        // discard the stale clips and let PrepareRaidAudioClips reload them for this raid.
        private void RecoverInvalidRaidAudioIfNeeded()
        {
            if (!HasStartedLoadingAudio)
            {
                return;
            }
            bool invalid = SoundtrackJukebox.Playlist.AnyLoadedClipUnusable()
                || Plugin.AnyClipUnusable(combatMusicClipList)
                || (spawnTrackClip != null && !Plugin.IsClipUsable(spawnTrackClip));
            if (!invalid)
            {
                return;
            }
            Plugin.LogWarning("局内音乐音频数据已失效，重新加载本局音乐");
            raidGeneration++;
            CancelRaidLoading();
            SoundtrackJukebox.ResetState();
            ResetRaidPlaybackState();
        }

        // Called once when loading into a raid; makes sure every raid AudioClip is ready to play.
        private async void PrepareRaidAudioClips()
        {
            if (!HasStartedLoadingAudio)
            {
                HasStartedLoadingAudio = true;
                // 环境歌单可提前在后台预加载，但必须等出生曲目的加载/判定完成后才允许环境音乐开始播放，避免两路音乐重叠。
                Plugin.HasFinishedLoadingAudio = false;
                // Reset combat/spawn state before any await so a new raid never inherits stale
                // clips, timers or a combat source left looping by the previous raid.
                Plugin.combatTimer = 0f;
                Plugin.lerp = 0f;
                combatMusicReady = false;
                ResetCombatRetryState();
                soundtrackDisabledCleanupDone = false;
                AudioClip oldSpawnTrackClip = spawnTrackClip;
                spawnTrackClip = null;
                spawnTrackHasPlayed = false;
                spawnTimerActive = false;
                spawnEndTime = 0f;
                StopAndClearSource(Audio.combatAudioSource);
                StopAndClearSource(Audio.spawnAudioSource);
                Plugin.RetireAndClearAudioClips(combatMusicClipList);
                Plugin.RetireAudioClip(oldSpawnTrackClip);

                CancellationTokenSource cts = new CancellationTokenSource();
                raidLoadCts = cts;
                CancellationToken token = cts.Token;
                int generation = raidGeneration;

                bool hasDefaultTracks = !Plugin.IsNullOrEmpty(Plugin.defaultTrackList);
                bool usesMapTracks = Plugin.SoundtrackPlaylist.Value != Plugin.ESoundtrackPlaylist.DefaultPlaylistOnly
                    && Plugin.HasMapSpecificAudio;
                if (hasDefaultTracks || usesMapTracks)
                {
                    BuildAmbientSoundtrackPlaylist();
                }
                else
                {
                    Plugin.LogInfo("环境音乐文件夹为空（默认歌单与地图歌单均无音频），跳过环境歌单加载");
                }

                // Decode the death/extract result track in the background so raid end never blocks the main thread.
                RaidEndMusicPatch.PrepareForRaid(token);

                if (!Plugin.SpawnMusicEnabled.Value)
                {
                    spawnTrackHasPlayed = true;
                    Plugin.LogInfo("出生音乐已关闭，跳过出生曲目加载");
                }
                else if (!Plugin.IsNullOrEmpty(Plugin.spawnTrackList))
                {
                    // Lazy load: pick one random spawn track and load only that file.
                    string spawnTrack = Plugin.spawnTrackList[Plugin.rand.Next(Plugin.spawnTrackList.Count)];
                    AudioClip spawnClip = await Plugin.AsyncRequestStreamingClip(spawnTrack, token);
                    if (!IsRaidLoadValid(generation, token))
                    {
                        if (spawnClip != null)
                        {
                            StreamingAudio.ForgetClip(spawnClip);
                            UnityEngine.Object.Destroy(spawnClip);
                        }
                        return;
                    }
                    if (!Plugin.SpawnMusicEnabled.Value)
                    {
                        // 加载期间出生音乐被关闭：丢弃刚加载的曲目，不保存到出生声道。
                        if (spawnClip != null)
                        {
                            StreamingAudio.ForgetClip(spawnClip);
                            UnityEngine.Object.Destroy(spawnClip);
                        }
                        spawnTrackClip = null;
                        spawnTrackHasPlayed = true;
                        Plugin.LogInfo("出生音乐已关闭，丢弃已加载的出生曲目");
                    }
                    else
                    {
                        if (spawnClip != null && !Plugin.IsClipUsable(spawnClip))
                        {
                            StreamingAudio.ForgetClip(spawnClip);
                            UnityEngine.Object.Destroy(spawnClip);
                            Plugin.LogWarning("出生音乐音频数据已失效: " + Path.GetFileName(spawnTrack));
                            spawnClip = null;
                        }
                        spawnTrackClip = spawnClip;
                        spawnTrackHasPlayed = false;
                        if (spawnClip != null)
                        {
                            Plugin.LogInfo("懒加载出生音乐: " + Path.GetFileName(spawnTrack));
                        }
                        else
                        {
                            Plugin.LogWarning("出生音乐加载失败: " + Path.GetFileName(spawnTrack));
                        }
                    }
                }
                if (!IsRaidLoadValid(generation, token))
                {
                    return;
                }
                // 出生曲目加载/判定已完成，放开环境音乐播放门闩。
                Plugin.HasFinishedLoadingAudio = true;
                if (!Plugin.CombatMusicEnabled.Value)
                {
                    // 进局时关闭战斗音乐则本局不加载战斗曲目，保持 ready=false，局内重新开启需下一局生效。
                    combatMusicReady = false;
                    ResetCombatRetryState();
                    if (Audio.combatAudioSource != null)
                    {
                        Audio.combatAudioSource.clip = null;
                    }
                    Plugin.LogInfo("战斗音乐已关闭，跳过战斗曲目加载");
                }
                else if (!Plugin.IsNullOrEmpty(Plugin.combatMusicTrackList))
                {
                    Plugin.LogWarning("Load music to combat");
                    List<AudioClip> loadedClips = new List<AudioClip>();
                    foreach (var track in Plugin.combatMusicTrackList)
                    {
                        AudioClip clip = await Plugin.AsyncRequestStreamingClip(track, token);
                        if (!IsRaidLoadValid(generation, token))
                        {
                            if (clip != null)
                            {
                                StreamingAudio.ForgetClip(clip);
                                UnityEngine.Object.Destroy(clip);
                            }
                            Plugin.DestroyAudioClips(loadedClips);
                            return;
                        }
                        if (clip != null)
                        {
                            if (!Plugin.IsClipUsable(clip))
                            {
                                StreamingAudio.ForgetClip(clip);
                                UnityEngine.Object.Destroy(clip);
                                Plugin.LogWarning("战斗音乐音频数据已失效，跳过: " + Path.GetFileName(track));
                                continue;
                            }
                            loadedClips.Add(clip);
                        }
                    }
                    if (!IsRaidLoadValid(generation, token))
                    {
                        Plugin.DestroyAudioClips(loadedClips);
                        return;
                    }
                    if (!Plugin.IsNullOrEmpty(loadedClips))
                    {
                        Plugin.RetireAndClearAudioClips(combatMusicClipList);
                        combatMusicClipList.AddRange(loadedClips);
                        ResetCombatRetryState();
                        AudioClip initialCombatClip = PickNextCombatClip();
                        if (initialCombatClip != null)
                        {
                            Audio.combatAudioSource.clip = initialCombatClip;
                            combatMusicReady = true;
                            Plugin.LogWarning($"Music in combat loaded! {initialCombatClip.length}");
                        }
                        else
                        {
                            Audio.combatAudioSource.clip = null;
                            combatMusicReady = false;
                            Plugin.LogWarning("战斗音乐音频数据失效，等待重新加载");
                        }
                    }
                    else
                    {
                        combatMusicReady = false;
                        Audio.combatAudioSource.clip = null;
                        Plugin.RetireAndClearAudioClips(combatMusicClipList);
                        ResetCombatRetryState();
                        Plugin.LogWarning("战斗音乐加载失败：没有可用曲目，本局不播放战斗音乐");
                    }
                }
            }
        }

        // Releases the ambient channel's loaded clips, prewarm flags and decoder sessions when
        // ambient music is turned off mid-raid. The path playlist and order are kept so turning
        // the switch back on resumes lazy loading; only the ambient channel is touched.
        private void MaintainAmbientChannelCleanup()
        {
            if (Plugin.AmbientMusicEnabled.Value)
            {
                soundtrackDisabledCleanupDone = false;
                return;
            }
            if (soundtrackDisabledCleanupDone)
            {
                return;
            }
            soundtrackDisabledCleanupDone = true;
            if (Audio.soundtrackAudioSource != null)
            {
                Audio.soundtrackAudioSource.Stop();
                Audio.soundtrackAudioSource.clip = null;
            }
            SoundtrackJukebox.Playlist.SetWindow(-1, -1);
            SoundtrackJukebox.Playlist.DropLoadedClips(preserveFailures: true);
            Plugin.LogInfo("环境音乐已关闭，已释放环境歌单缓存与预热状态");
        }

        private void PlaySpawnMusic()
        {
            if (!Plugin.SpawnMusicEnabled.Value)
            {
                if (Audio.spawnAudioSource != null)
                {
                    if (Audio.spawnAudioSource.isPlaying)
                    {
                        Audio.spawnAudioSource.Stop();
                    }
                    Audio.spawnAudioSource.clip = null;
                }
                if (spawnTrackClip != null)
                {
                    Plugin.RetireAudioClip(spawnTrackClip);
                    spawnTrackClip = null;
                }
                spawnTimerActive = false;
                spawnTrackHasPlayed = true;
                return;
            }
            if (!spawnTrackHasPlayed && spawnTrackClip != null)
            {
                if (!Plugin.IsClipUsable(spawnTrackClip))
                {
                    Plugin.LogWarning("出生音乐音频数据已失效，跳过播放并等待重新加载");
                    return;
                }
                Audio.spawnAudioSource.clip = spawnTrackClip;
                Plugin.LogInfo("spawnAudioSource.clip assigned (lazy loaded)");
                if (!StreamingAudio.PrepareForPlay(spawnTrackClip))
                {
                    Plugin.LogWarning("出生音乐流式播放启动失败，跳过: " + spawnTrackClip.name);
                    spawnTrackHasPlayed = true;
                    spawnTimerActive = false;
                    return;
                }
                Audio.spawnAudioSource.Play();
                Plugin.LogInfo("spawnAudioSource playing (volume=" + Audio.spawnAudioSource.volume.ToString("F2") + ")");
                float spawnClipLength = spawnTrackClip.length;
                if (Plugin.SpawnMusicMaxLength.Value > 0f && spawnClipLength > Plugin.SpawnMusicMaxLength.Value)
                {
                    spawnTimerActive = true;
                    spawnEndTime = Time.time + Plugin.SpawnMusicMaxLength.Value;
                    Plugin.LogInfo("出生音乐限时 " + Plugin.SpawnMusicMaxLength.Value.ToString("F0") + "s（曲长 " + spawnClipLength.ToString("F0") + "s）");
                }
                spawnTrackHasPlayed = true;
            }
        }

        // Spawn music duration limit on the plugin's own channel.
        private void ProcessSpawnFade()
        {
            if (!spawnTimerActive || Audio.spawnAudioSource == null || !Audio.spawnAudioSource.isPlaying)
            {
                spawnTimerActive = false;
                return;
            }
            float remaining = spawnEndTime - Time.time;
            if (remaining <= 0f)
            {
                Audio.spawnAudioSource.Stop();
                spawnTimerActive = false;
                Plugin.LogInfo("出生音乐限时结束，已停止（环境音乐将随之开始）");
            }
            else if (remaining < 2f)
            {
                // Multiplicative fade-out on top of the per-frame volume set by VolumeSetter/CombatLerp.
                Audio.spawnAudioSource.volume *= remaining / 2f;
            }
        }
    }
}
