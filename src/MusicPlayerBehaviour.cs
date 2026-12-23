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
        private Dictionary<EnvironmentType, float> environmentDict = new Dictionary<EnvironmentType, float>
        {
            [EnvironmentType.Outdoor] = 1f
        };

        // Raid/hideout loader generations: a transition or reset invalidates older async continuations
        // so they cannot mutate shared track lists or playback state of the new session.
        private static int raidGeneration = 0;
        private static int hideoutGeneration = 0;
        private static CancellationTokenSource raidLoadCts;
        private static CancellationTokenSource hideoutLoadCts;
        private static bool raidSessionActive = false;

        // Hideout state.
        private static bool prevInHideout = false;
        private static bool HasStartedLoadingHideoutAudio = false;
        // Whether the game's menu-channel volume fade tween has been killed for this hideout visit.
        private static bool hideoutMenuTweenKilled = false;
        // Warn once when the menu music source is missing to avoid logging every frame.
        private static bool hideoutMenuVolumeWarned = false;

        internal void Update()
        {
            Scheduler.Tick();
            Plugin.ProcessRetiredClips();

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
            Plugin.HideoutMusicActive = inHideout && Plugin.HideoutMusicPlaylist != null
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
            }
            else if (!Plugin.InRaid && raidSessionActive)
            {
                raidSessionActive = false;
                ResetRaidPlayback();
            }

            MenuMusicJukebox.MenuMusicControls();
            // The hideout branch must run before the !InRaid / in-raid branches: the hideout never
            // calls GameWorld.OnGameStarted (InRaid stays false there), and the menu branch would
            // reset the raid loading flags.
            if (inHideout)
            {
                UpdateHideoutMusic();
                return;
            }
            if (!Plugin.InRaid)
            {
                if (!MenuMusicPatch.HasReloadedAudio)
                {
                    MenuMusicPatch.LoadAudioClips();
                    UISoundsPatch.LoadUIClips();
                    // Returning to the menu ends the raid-end use case; release cached death/extract clips
                    // (deferred safely if the results clip is still playing).
                    RaidEndMusicPatch.ResetCache();
                }
                MenuMusicPatch.TickMenuMusicRecovery();
                SoundtrackJukebox.soundtrackCalled = false;
                HasStartedLoadingAudio = false;
                spawnTrackHasPlayed = false;
                if (spawnTrackClip != null)
                {
                    Plugin.RetireAudioClip(spawnTrackClip);
                    spawnTrackClip = null;
                }
                spawnTimerActive = false;
                Plugin.ProcessDucks();
                return;
            }

            if (gameWorld == null || gameWorld.MainPlayer == null)
            {
                return;
            }

            if (Audio.soundtrackAudioSource == null)
            {
                Audio.soundtrackAudioSource = gameObject.AddComponent<AudioSource>();
                Audio.spawnAudioSource = gameObject.AddComponent<AudioSource>();
                Audio.combatAudioSource = gameObject.AddComponent<AudioSource>();
                Plugin.LogSource.LogWarning("AudioSources added to game");
            }
            MenuMusicPatch.HasReloadedAudio = false;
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
            Plugin.ProcessDucks();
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
            Plugin.combatTimer = 0f;
            Plugin.lerp = 0f;
            Plugin.ambientTrackNamesArray.Clear();
            StopAndClearSource(Audio.spawnAudioSource);
            StopAndClearSource(Audio.soundtrackAudioSource);
            StopAndClearSource(Audio.combatAudioSource);
            Plugin.RetireAndClearAudioClips(combatMusicClipList);
            Plugin.RetireAndClearAudioClips(Plugin.ambientTrackArray);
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

        private static void CancelHideoutLoading()
        {
            hideoutGeneration++;
            CancellationTokenSource cts = hideoutLoadCts;
            hideoutLoadCts = null;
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

        private static bool IsHideoutLoadValid(int generation, CancellationToken token)
        {
            return generation == hideoutGeneration && !token.IsCancellationRequested;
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
            Plugin.LogSource.LogInfo("进入藏身处：主菜单歌单已暂停（来源=" + (Plugin.HideoutMusicActive ? "藏身处歌单" : "主菜单歌单") + "）");
        }

        // Hideout leave edge: park the hideout playlist (keeps clips and position for the next visit),
        // resume the main menu playlist and reset menu volume takeover so the game's fade-in works.
        private static void OnHideoutLeft()
        {
            ParkHideoutPlaylist();
            MenuMusicJukebox.ResumeForHideout();
            hideoutMenuTweenKilled = false;
            hideoutMenuVolumeWarned = false;
            Plugin.LogSource.LogInfo("离开藏身处：藏身处歌单已停靠，主菜单歌单已恢复");
        }

        private void UpdateHideoutMusic()
        {
            // UI sound duration limits also apply inside the hideout.
            Plugin.ProcessDucks();

            var currentGame = Singleton<AbstractGame>.Instance;
            if (currentGame == null || currentGame.Status != GameStatus.Started)
            {
                // Loading period: the paused main menu playlist stays silent and the hideout playlist does not start.
                return;
            }

            if (Plugin.HideoutMusicActive)
            {
                // Hideout playlist source: keep the main menu playlist paused (covers switching the source mid-visit).
                MenuMusicJukebox.PauseForHideout();
                if (Audio.hideoutAudioSource == null)
                {
                    Audio.hideoutAudioSource = gameObject.AddComponent<AudioSource>();
                    Plugin.LogSource.LogWarning("藏身处音乐 AudioSource added to game");
                }
                if (HasStartedLoadingHideoutAudio && Plugin.AnyClipUnusable(Plugin.hideoutTrackArray))
                {
                    Plugin.LogSource.LogWarning("藏身处歌单音频数据已失效，重新加载藏身处歌单");
                    DiscardHideoutPlaylist();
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
                    Plugin.LogSource.LogWarning("主菜单音乐声道尚未捕获（MenuMusicPatch 未生效或尚未触发过），藏身处内无法续播主菜单音乐");
                }
                return;
            }
            if (!hideoutMenuTweenKilled)
            {
                hideoutMenuTweenKilled = true;
                // Kill all tweens on the menu channel (the game's enter-hideout fade) so it cannot
                // overwrite the volume written here.
                DG.Tweening.DOTween.Kill(Audio.menuMusicAudioSource);
                Plugin.LogSource.LogInfo("藏身处内接管主菜单音乐音量（已终止游戏的音量渐隐 tween）");
            }
            // 0.5 per second ≈ a 2 second transition, matching the game's own fade timing.
            Audio.menuMusicAudioSource.volume = Mathf.MoveTowards(Audio.menuMusicAudioSource.volume, target, Time.deltaTime * 0.5f);
        }

        // Parks the hideout playlist (on hideout exit or when switching to the menu music source):
        // pauses the channel, cancels the track timer and records the remaining time. The clip list,
        // track cursor and AudioClips are kept; the next hideout visit resumes from the pause point.
        // Every step is guarded so repeated calls and never-played states are no-ops.
        private static void ParkHideoutPlaylist()
        {
            if (Audio.hideoutAudioSource == null)
            {
                return;
            }
            // A user pause inside the hideout is also absorbed as a park at the user's pause position.
            if (Audio.hideoutAudioSource.isPlaying || HideoutMusicJukebox.UserPaused)
            {
                if (Audio.hideoutAudioSource.isPlaying)
                {
                    Audio.hideoutAudioSource.Pause();
                    HideoutMusicJukebox.ParkedRemaining = Audio.hideoutAudioSource.clip.length - Audio.hideoutAudioSource.time;
                }
                else
                {
                    HideoutMusicJukebox.ParkedRemaining = HideoutMusicJukebox.UserPausedRemaining;
                }
                HideoutMusicJukebox.Parked = true;
                Plugin.LogSource.LogInfo("藏身处歌单已停靠（剩余 " + HideoutMusicJukebox.ParkedRemaining.ToString("F0") + "s，下次进入藏身处续播）");
            }
            HideoutMusicJukebox.CancelTimer();
            HideoutMusicJukebox.hideoutCalled = false;
            HideoutMusicJukebox.ClearUserPauseState();
        }

        // Discards the current hideout playlist and all parked/paused state, resetting the loader
        // flags so the next visit / next frame rebuilds it from scratch.
        private static void DiscardHideoutPlaylist()
        {
            CancelHideoutLoading();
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
            Plugin.RetireAndClearAudioClips(Plugin.hideoutTrackArray);
            Plugin.hideoutTrackNamesArray.Clear();
        }

        // Discards the current hideout playlist (including parked state) when its length setting changes;
        // the next hideout visit builds a new playlist with the new length.
        internal static void ResetHideoutPlaylist()
        {
            DiscardHideoutPlaylist();
            Plugin.LogSource.LogInfo("藏身处歌单长度已修改：停靠的歌单已丢弃，下次进入藏身处按新长度重建");
        }

        // Prepares the hideout playlist clips once when entering the hideout with the hideout playlist source.
        private void PrepareHideoutAudioClips()
        {
            if (!HasStartedLoadingHideoutAudio)
            {
                HasStartedLoadingHideoutAudio = true;
                CancelHideoutLoading();
                hideoutLoadCts = new CancellationTokenSource();
                LoadHideoutMusicClips();
            }
        }

        private async void LoadHideoutMusicClips()
        {
            int generation = hideoutGeneration;
            CancellationToken token = hideoutLoadCts != null ? hideoutLoadCts.Token : CancellationToken.None;
            float totalLength = 0f;
            Plugin.HasFinishedLoadingHideoutAudio = false;
            Plugin.RetireAndClearAudioClips(Plugin.hideoutTrackArray);
            Plugin.hideoutTrackNamesArray.Clear();
            List<string> tracksToPlay = new List<string>(Plugin.hideoutTrackList);
            if (Plugin.IsNullOrEmpty(tracksToPlay))
            {
                Plugin.LogSource.LogWarning("藏身处歌单为空（HideoutMusic 文件夹没有音频文件），藏身处内不播放音乐。文件夹位置见启动日志。");
                if (IsHideoutLoadValid(generation, token))
                {
                    Plugin.HasFinishedLoadingHideoutAudio = true;
                }
                return;
            }
            float targetLength = 60f * Plugin.HideoutMusicLength.Value;
            Plugin.LogSource.LogInfo("藏身处歌单加载开始（目标长度 " + Plugin.HideoutMusicLength.Value + " 分钟，候选 " + tracksToPlay.Count + " 首）");
            List<AudioClip> loadedClips = new List<AudioClip>();
            List<string> loadedNames = new List<string>();
            // do-while loads at least one track (playlist length 0 means one random track, same as the menu playlist).
            do
            {
                if (!IsHideoutLoadValid(generation, token))
                {
                    Plugin.DestroyAudioClips(loadedClips);
                    return;
                }
                int nextRandom = Plugin.rand.Next(tracksToPlay.Count);
                string track = tracksToPlay[nextRandom];
                string trackName = Path.GetFileName(track);
                AudioClip unityAudioClip = await Plugin.AsyncRequestAudioClip(track, token);
                if (!IsHideoutLoadValid(generation, token))
                {
                    if (unityAudioClip != null)
                    {
                        UnityEngine.Object.Destroy(unityAudioClip);
                    }
                    Plugin.DestroyAudioClips(loadedClips);
                    return;
                }
                if (unityAudioClip == null || !Plugin.IsClipUsable(unityAudioClip))
                {
                    if (unityAudioClip != null)
                    {
                        UnityEngine.Object.Destroy(unityAudioClip);
                        Plugin.LogSource.LogWarning("藏身处歌单曲目音频数据已失效，跳过: " + trackName);
                    }
                    tracksToPlay.Remove(track);
                    continue;
                }
                loadedClips.Add(unityAudioClip);
                loadedNames.Add(trackName);
                tracksToPlay.Remove(track);
                totalLength += unityAudioClip.length;
                Plugin.LogSource.LogInfo(trackName + " has been loaded and added to hideout playlist");
            } while ((totalLength < targetLength) && (!Plugin.IsNullOrEmpty(tracksToPlay)));
            if (!IsHideoutLoadValid(generation, token))
            {
                Plugin.DestroyAudioClips(loadedClips);
                return;
            }
            Plugin.RetireAndClearAudioClips(Plugin.hideoutTrackArray);
            Plugin.hideoutTrackArray.AddRange(loadedClips);
            Plugin.hideoutTrackNamesArray.Clear();
            Plugin.hideoutTrackNamesArray.AddRange(loadedNames);
            Plugin.HasFinishedLoadingHideoutAudio = true;
        }

        // ============ 局内音乐 ============

        private async void LoadAmbientSoundtrackClips(int generation, CancellationToken token)
        {
            float totalLength = 0f;
            Plugin.HasFinishedLoadingAudio = false;
            Plugin.RetireAndClearAudioClips(Plugin.ambientTrackArray);
            Plugin.ambientTrackNamesArray.Clear();
            List<string> tracksToPlay = new List<string>();
            float targetLength = 60f * Plugin.SoundtrackLength.Value;
            string location = Singleton<GameWorld>.Instance.MainPlayer.Location;
            Plugin.LogSource.LogInfo("Map is " + location + ".");

            // Case-insensitive map lookup; unknown maps fall back to the default playlist.
            string[] mapTracks = Array.Empty<string>();
            if (Plugin.MapFolderNames.TryGetValue(location, out string mapFolder))
            {
                mapTracks = Plugin.GetAudioFiles(Path.Combine(Plugin.MapSpecificDir, mapFolder)).ToArray();
            }
            else
            {
                Plugin.LogSource.LogWarning("未识别的地图 ID \"" + location + "\"，使用默认歌单。");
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
            List<AudioClip> loadedClips = new List<AudioClip>();
            List<string> loadedNames = new List<string>();
            while ((totalLength < targetLength) && (!Plugin.IsNullOrEmpty(tracksToPlay)))
            {
                if (!IsRaidLoadValid(generation, token))
                {
                    Plugin.DestroyAudioClips(loadedClips);
                    return;
                }
                int nextRandom = Plugin.rand.Next(tracksToPlay.Count);
                string track = tracksToPlay[nextRandom];
                string trackName = Path.GetFileName(track);
                AudioClip unityAudioClip = await Plugin.AsyncRequestAudioClip(track, token);
                if (!IsRaidLoadValid(generation, token))
                {
                    if (unityAudioClip != null)
                    {
                        UnityEngine.Object.Destroy(unityAudioClip);
                    }
                    Plugin.DestroyAudioClips(loadedClips);
                    return;
                }
                if (unityAudioClip == null || !Plugin.IsClipUsable(unityAudioClip))
                {
                    if (unityAudioClip != null)
                    {
                        UnityEngine.Object.Destroy(unityAudioClip);
                        Plugin.LogSource.LogWarning("环境歌单曲目音频数据已失效，跳过: " + trackName);
                    }
                    tracksToPlay.Remove(track);
                    continue;
                }
                loadedClips.Add(unityAudioClip);
                loadedNames.Add(trackName);
                tracksToPlay.Remove(track);
                // Adding the length of each track to totalLength makes sure that the mod loads the minimum number of random tracks to meet the target length.
                totalLength += unityAudioClip.length;
                Plugin.LogSource.LogInfo(trackName + " has been loaded and added to playlist");
            }
            if (!IsRaidLoadValid(generation, token))
            {
                Plugin.DestroyAudioClips(loadedClips);
                return;
            }
            Plugin.RetireAndClearAudioClips(Plugin.ambientTrackArray);
            Plugin.ambientTrackArray.AddRange(loadedClips);
            Plugin.ambientTrackNamesArray.Clear();
            Plugin.ambientTrackNamesArray.AddRange(loadedNames);
            Plugin.HasFinishedLoadingAudio = true;
        }

        private void CombatLerp()
        {
            Audio.AdjustVolume(Audio.combatAudioSource, Mathf.Lerp(0f, Plugin.combatMusicVolume, Plugin.lerp));
            Audio.AdjustVolume(Audio.soundtrackAudioSource, Mathf.Lerp(Plugin.soundtrackVolume, Plugin.AmbientCombatMultiplier.Value * Plugin.soundtrackVolume, Plugin.lerp));
            Audio.AdjustVolume(Audio.spawnAudioSource, Mathf.Lerp(Plugin.spawnMusicVolume, Plugin.AmbientCombatMultiplier.Value * Plugin.spawnMusicVolume, Plugin.lerp));
        }

        private void CombatMusic()
        {
            // Combat playback is only allowed after the full combat playlist has loaded for this raid.
            if (!combatMusicReady || Audio.combatAudioSource == null || Audio.combatAudioSource.clip == null
                || Plugin.IsNullOrEmpty(combatMusicClipList) || !Plugin.IsClipUsable(Audio.combatAudioSource.clip))
            {
                return;
            }
            if (Plugin.combatTimer > 0)
            {
                if (!Audio.combatAudioSource.isPlaying && Audio.combatAudioSource.loop == false)
                {
                    Audio.combatAudioSource.loop = true;
                    Audio.combatAudioSource.Play();
                }
                if (Plugin.lerp <= 1)
                {
                    CombatLerp();
                    Plugin.lerp += Time.deltaTime / Plugin.CombatInFader.Value;
                }
                Plugin.combatTimer -= Time.deltaTime;
            }
            // When the combat timer runs out, the AudioSource will only stop playing once it's done fading out.
            // If the player re-enters combat in the middle of fading out, the music will smoothly fade back in from the volume it faded out to.
            else if (Plugin.combatTimer <= 0)
            {
                if (Audio.combatAudioSource.isPlaying)
                {
                    Plugin.combatTimer = 0f;
                    CombatLerp();
                    Plugin.lerp -= Time.deltaTime / Plugin.CombatOutFader.Value;
                    if (Plugin.lerp <= 0)
                    {
                        Audio.combatAudioSource.loop = false;
                        Audio.combatAudioSource.Stop();
                        // The combat AudioSource's clip will be randomly selected each time the combat music stops
                        AudioClip nextCombatClip = combatMusicClipList[Plugin.rand.Next(combatMusicClipList.Count)];
                        if (Plugin.IsClipUsable(nextCombatClip))
                        {
                            Audio.combatAudioSource.clip = nextCombatClip;
                        }
                        else
                        {
                            Audio.combatAudioSource.clip = null;
                        }
                    }
                }
            }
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

            Plugin.soundtrackVolume = Plugin.SoundtrackVolume.Value * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;
            Plugin.spawnMusicVolume = Plugin.SpawnMusicVolume.Value * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;
            Plugin.combatMusicVolume = Plugin.CombatMusicVolume.Value * environmentDict[mainPlayer.Environment] * Plugin.headsetMultiplier;

            // Checking whether the combat source is playing lets CombatLerp keep adjusting the ambient and spawn sources.
            if (!Audio.combatAudioSource.isPlaying)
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
            bool invalid = Plugin.AnyClipUnusable(Plugin.ambientTrackArray)
                || Plugin.AnyClipUnusable(combatMusicClipList)
                || (spawnTrackClip != null && !Plugin.IsClipUsable(spawnTrackClip));
            if (!invalid)
            {
                return;
            }
            Plugin.LogSource.LogWarning("局内音乐音频数据已失效，重新加载本局音乐");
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
                // Reset combat/spawn state before any await so a new raid never inherits stale
                // clips, timers or a combat source left looping by the previous raid.
                Plugin.combatTimer = 0f;
                Plugin.lerp = 0f;
                combatMusicReady = false;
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
                    LoadAmbientSoundtrackClips(generation, token);
                }
                else
                {
                    Plugin.HasFinishedLoadingAudio = true;
                    Plugin.LogSource.LogInfo("环境音乐文件夹为空（默认歌单与地图歌单均无音频），跳过环境歌单加载");
                }

                // Decode the death/extract result track in the background so raid end never blocks the main thread.
                RaidEndMusicPatch.PrepareForRaid(token);

                if (!Plugin.IsNullOrEmpty(Plugin.spawnTrackList))
                {
                    // Lazy load: pick one random spawn track and load only that file.
                    string spawnTrack = Plugin.spawnTrackList[Plugin.rand.Next(Plugin.spawnTrackList.Count)];
                    AudioClip spawnClip = await Plugin.AsyncRequestAudioClip(spawnTrack, token);
                    if (!IsRaidLoadValid(generation, token))
                    {
                        if (spawnClip != null)
                        {
                            UnityEngine.Object.Destroy(spawnClip);
                        }
                        return;
                    }
                    if (spawnClip != null && !Plugin.IsClipUsable(spawnClip))
                    {
                        UnityEngine.Object.Destroy(spawnClip);
                        Plugin.LogSource.LogWarning("出生音乐音频数据已失效: " + Path.GetFileName(spawnTrack));
                        spawnClip = null;
                    }
                    spawnTrackClip = spawnClip;
                    spawnTrackHasPlayed = false;
                    if (spawnClip != null)
                    {
                        Plugin.LogSource.LogInfo("懒加载出生音乐: " + Path.GetFileName(spawnTrack));
                    }
                    else
                    {
                        Plugin.LogSource.LogWarning("出生音乐加载失败: " + Path.GetFileName(spawnTrack));
                    }
                }
                if (!IsRaidLoadValid(generation, token))
                {
                    return;
                }
                if (!Plugin.IsNullOrEmpty(Plugin.combatMusicTrackList))
                {
                    Plugin.LogSource.LogWarning("Load music to combat");
                    List<AudioClip> loadedClips = new List<AudioClip>();
                    foreach (var track in Plugin.combatMusicTrackList)
                    {
                        AudioClip clip = await Plugin.AsyncRequestAudioClip(track, token);
                        if (!IsRaidLoadValid(generation, token))
                        {
                            if (clip != null)
                            {
                                UnityEngine.Object.Destroy(clip);
                            }
                            Plugin.DestroyAudioClips(loadedClips);
                            return;
                        }
                        if (clip != null)
                        {
                            if (!Plugin.IsClipUsable(clip))
                            {
                                UnityEngine.Object.Destroy(clip);
                                Plugin.LogSource.LogWarning("战斗音乐音频数据已失效，跳过: " + Path.GetFileName(track));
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
                        AudioClip initialCombatClip = combatMusicClipList[Plugin.rand.Next(combatMusicClipList.Count)];
                        Audio.combatAudioSource.clip = initialCombatClip;
                        combatMusicReady = Plugin.IsClipUsable(initialCombatClip);
                        Plugin.LogSource.LogWarning(combatMusicReady
                            ? $"Music in combat loaded! {initialCombatClip.length}"
                            : "战斗音乐音频数据失效，等待重新加载");
                    }
                    else
                    {
                        combatMusicReady = false;
                        Audio.combatAudioSource.clip = null;
                        Plugin.RetireAndClearAudioClips(combatMusicClipList);
                        Plugin.LogSource.LogWarning("战斗音乐加载失败：没有可用曲目，本局不播放战斗音乐");
                    }
                }
            }
        }

        private void PlaySpawnMusic()
        {
            if (!spawnTrackHasPlayed && spawnTrackClip != null)
            {
                if (!Plugin.IsClipUsable(spawnTrackClip))
                {
                    Plugin.LogSource.LogWarning("出生音乐音频数据已失效，跳过播放并等待重新加载");
                    return;
                }
                Audio.spawnAudioSource.clip = spawnTrackClip;
                Plugin.LogSource.LogInfo("spawnAudioSource.clip assigned (lazy loaded)");
                Audio.spawnAudioSource.Play();
                Plugin.LogSource.LogInfo("spawnAudioSource playing (volume=" + Audio.spawnAudioSource.volume.ToString("F2") + ")");
                float spawnClipLength = spawnTrackClip.length;
                if (Plugin.SpawnMusicMaxLength.Value > 0f && spawnClipLength > Plugin.SpawnMusicMaxLength.Value)
                {
                    spawnTimerActive = true;
                    spawnEndTime = Time.time + Plugin.SpawnMusicMaxLength.Value;
                    Plugin.LogSource.LogInfo("出生音乐限时 " + Plugin.SpawnMusicMaxLength.Value.ToString("F0") + "s（曲长 " + spawnClipLength.ToString("F0") + "s）");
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
                Plugin.LogSource.LogInfo("出生音乐限时结束，已停止（环境音乐将随之开始）");
            }
            else if (remaining < 2f)
            {
                // Multiplicative fade-out on top of the per-frame volume set by VolumeSetter/CombatLerp.
                Audio.spawnAudioSource.volume *= remaining / 2f;
            }
        }
    }
}
