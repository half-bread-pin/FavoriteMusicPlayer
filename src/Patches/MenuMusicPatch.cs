using Comfort.Common;
using SPTushonka.Reflection.Patching;
using EFT.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using HarmonyLib;

namespace FavoriteMusicPlayer.Patches
{
    // 接管 GUISounds.PlayNextMenuTrack：用模组的曲目队列替换游戏的菜单音乐播放链，
    // 未配置自定义主菜单音乐时优先使用 _activeTracks（已含 base/overlay 合成），
    // 为空时回退 _baseTracks，原版回退歌单仍随机排列（不受播放顺序选项影响）。
    public class MenuMusicPatch : ModulePatch
    {
        internal static int trackCounter;
        internal static List<string> menuTrackList = new List<string>();
        // 未配置自定义主菜单音乐时的原版回退歌单（游戏自己的 AudioClip）。
        internal static List<AudioClip> trackArray = new List<AudioClip>();
        private static List<string> trackNamesArray = new List<string>();
        internal static bool HasReloadedAudio = false;

        // 自定义主菜单歌单：整个文件夹按播放顺序选项（顺序/随机）生成路径列表，只按需创建当前曲与下一首的流式 clip。
        private static readonly LazyClipPlaylist playlist = new LazyClipPlaylist("主菜单歌单");
        // 当前菜单会话是否已经开始播放自定义曲目；开始前目标 clip 还在加载时放行原版音乐，
        // 开始后（跳曲/上一首/重播等）加载期间保持声道静音，避免混入原版曲目。
        private static bool customPlaybackStarted = false;
        // Set when a selected track clip became unusable and the playlist must be rebuilt.
        private static bool recoveryPending = false;
        // 上一帧是否允许使用自定义主菜单歌单，用于处理开关与藏身处上下文切换。
        private static bool previousCustomMenuAllowed = false;
        private static bool menuEnableStateInitialized = false;
        // 自定义歌单当前加载/待播的目标索引；-1 表示没有明确的待播目标，按 trackCounter 游标选择。
        private static int pendingCustomIndex = -1;
        // 自定义歌单当前活动曲目（正在播放、暂停或加载/待播目标）的索引；-1 表示未持有自定义曲目。
        private static int currentCustomIndex = -1;
        // 自定义歌单全部不可用后已交还声道并触发一次原版回退；恢复/重建/上下文切换时复位。
        private static bool allFailedFallbackActive = false;
        // 同一帧只推进一次全失败重试状态机。
        private static int lastAllFailedFrame = -1;
        // 原版回退歌单的来源快照（未洗牌），用于检测游戏活跃曲目变化并重建 trackArray。
        private static readonly List<AudioClip> vanillaTrackSource = new List<AudioClip>();
        // Shared per-channel retry state: at most 3 automatic retries, 5 seconds apart.
        private static readonly AllFailedRetryTracker retryTracker = new AllFailedRetryTracker();
        // 每帧记录重置前主菜单声道是否正在播放自定义歌单曲目。
        private static bool menuTrackWasPlaying;

        // Original game mixer group of the menu music source; captured once so that vanilla
        // menu music (no custom playlist configured / fallback) keeps the game's own routing.
        private static UnityEngine.Audio.AudioMixerGroup originalMenuMixerGroup;
        private static bool hasOriginalMenuMixerGroup = false;

        // 是否配置了自定义主菜单歌单曲目。
        internal static bool HasCustomMenuTracks
        {
            get { return !Plugin.IsNullOrEmpty(menuTrackList); }
        }

        // 当前上下文是否使用自定义主菜单歌单：
        // - 主菜单：仅在「启用自定义主菜单音乐」开启时使用；
        // - 藏身处：启用藏身处音乐且来源为「主菜单歌单」时始终使用，不受主菜单开关影响。
        internal static bool IsCustomMenuAllowedNow
        {
            get
            {
                if (!HasCustomMenuTracks)
                {
                    return false;
                }
                if (Plugin.MenuMusicEnabled != null && Plugin.MenuMusicEnabled.Value)
                {
                    return true;
                }
                return Plugin.InHideout
                    && Plugin.HideoutMusicEnabled != null && Plugin.HideoutMusicEnabled.Value
                    && Plugin.HideoutMusicPlaylist != null
                    && Plugin.HideoutMusicPlaylist.Value == Plugin.EHideoutMusicPlaylist.MenuMusicPlaylist;
            }
        }

        // 供点唱机获取曲目数量（自定义歌单=路径数量，原版回退=游戏 clip 数量）。
        internal static int PlaylistCount
        {
            get
            {
                return IsCustomMenuAllowedNow ? playlist.Count : trackArray.Count;
            }
        }

        internal static bool IsCustomPlaylistClip(AudioClip clip)
        {
            return playlist.IndexOfClip(clip) >= 0;
        }

        // 当前自定义歌单的活动目标：加载/待播中的目标优先，其次是正在播放/暂停的曲目；
        // 没有活动目标时返回 -1，由点唱机按游标回退。
        internal static int ActiveCustomTrackIndex
        {
            get
            {
                int count = playlist.Count;
                if (count <= 0)
                {
                    return -1;
                }
                if (pendingCustomIndex >= 0 && pendingCustomIndex < count)
                {
                    return pendingCustomIndex;
                }
                if (currentCustomIndex >= 0 && currentCustomIndex < count)
                {
                    return currentCustomIndex;
                }
                AudioSource source = Audio.menuMusicAudioSource;
                if (source != null && source.clip != null)
                {
                    int index = playlist.IndexOfClip(source.clip);
                    if (index >= 0 && index < count)
                    {
                        return index;
                    }
                }
                return -1;
            }
        }

        // 手动点唱机选择自定义歌单目标（重播当前、上一首或下一首）：登记待播目标，
        // 并让 trackCounter 始终指向该目标的下一首。
        internal static void RequestCustomTrack(int index)
        {
            int count = playlist.Count;
            if (count <= 0)
            {
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                return;
            }
            int target = ((index % count) + count) % count;
            pendingCustomIndex = target;
            currentCustomIndex = target;
            trackCounter = count > 1 ? (target + 1) % count : 0;
        }

        // 清理自定义歌单的待播/当前/回退状态；上下文切换、重新启用与歌单重建时调用。
        internal static void ResetCustomPlaybackState(bool resetCursor)
        {
            pendingCustomIndex = -1;
            currentCustomIndex = -1;
            customPlaybackStarted = false;
            recoveryPending = false;
            allFailedFallbackActive = false;
            if (resetCursor)
            {
                trackCounter = 0;
            }
        }

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(GUISounds), "PlayNextMenuTrack");
            if (method == null)
            {
                Plugin.LogSource.LogError("MenuMusicPatch: 找不到 GUISounds.PlayNextMenuTrack，主菜单音乐补丁未生效");
            }
            return method;
        }

        // Marks the playlist stale and regenerates the path list. No-op when no custom tracks are
        // configured (vanilla fallback only).
        internal static void MarkPlaylistStaleForRecovery()
        {
            if (!IsCustomMenuAllowedNow)
            {
                return;
            }
            recoveryPending = true;
            HasReloadedAudio = false;
            LoadAudioClips(isRetry: true);
        }

        // Handles the all-failed state of the menu playlist. RetryNow regenerates the path list
        // synchronously; WaitStarted/ExhaustedNow only log; None is silent. Only one scan is
        // evaluated per frame so Tick and a direct PlayMenuMusic cannot advance the tracker twice.
        private static void HandleMenuAllFailed()
        {
            if (lastAllFailedFrame == Time.frameCount)
            {
                return;
            }
            lastAllFailedFrame = Time.frameCount;
            RetryAction action = retryTracker.OnAllFailed(Time.unscaledTime);
            if (action == RetryAction.WaitStarted)
            {
                Plugin.LogWarning("主菜单歌单所有曲目均无法加载，5 秒后重试（第 "
                    + (retryTracker.RetriesUsed + 1) + "/" + AllFailedRetryTracker.MaxRetries + " 次）");
            }
            else if (action == RetryAction.RetryNow)
            {
                Plugin.LogWarning("主菜单歌单所有曲目均无法加载，开始第 "
                    + retryTracker.RetriesUsed + "/" + AllFailedRetryTracker.MaxRetries + " 次重试");
                MarkPlaylistStaleForRecovery();
            }
            else if (action == RetryAction.ExhaustedNow)
            {
                Plugin.LogWarning("主菜单歌单所有曲目均无法加载，已重试 3 次，本次游戏期间不再重试");
            }
        }

        // 生成整份自定义主菜单歌单的路径顺序（按 MenuMusicPlaybackOrder）；不预加载全部曲目，
        // 仅开始加载当前曲与下一首。
        // menuTrackList 为空时直接返回，保留 trackArray 中已有的歌单（原版回退用）。
        internal static void LoadAudioClips(bool isRetry = false)
        {
            if (!isRetry)
            {
                retryTracker.BeginNewGeneration();
            }
            if (menuTrackList == null || menuTrackList.Count == 0)
            {
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                allFailedFallbackActive = false;
                HasReloadedAudio = true;
                return;
            }
            Plugin.EPlaylistOrder order = Plugin.MenuMusicPlaybackOrder.Value;
            playlist.Reset(menuTrackList, order);
            trackCounter = 0;
            pendingCustomIndex = -1;
            currentCustomIndex = -1;
            allFailedFallbackActive = false;
            HasReloadedAudio = true;
            Plugin.LogInfo("主菜单歌单已生成（" + playlist.Count + " 首，按需加载，播放方式=" + Plugin.GetPlaybackOrderDisplayName(order) + "）");
            if (playlist.Count > 0)
            {
                Plugin.LogInfo("主菜单歌单顺序: " + playlist.GetOrderDescription());
            }
            EnsureUpcomingLoaded();
            if (!IsCustomMenuAllowedNow)
            {
                // 未启用自定义歌单时 trackCounter 属于原版回退歌单游标，不被自定义预选推进。
                trackCounter = 0;
            }
        }

        private static int NormalizeIndex(int count)
        {
            if (count <= 0)
            {
                return 0;
            }
            if (trackCounter < 0 || trackCounter >= count)
            {
                trackCounter = ((trackCounter % count) + count) % count;
            }
            return trackCounter;
        }

        private static int FindNextPlayableAfter(int index, int count)
        {
            if (count <= 0)
            {
                return -1;
            }
            if (count == 1)
            {
                return index;
            }
            return playlist.FindNextPlayable((index + 1) % count);
        }

        // 解析自定义歌单当前要加载/播放的目标：已有待播目标时继续加载它（失效/失败则按下一首
        // 游标前进），否则按下一首游标选择可播放曲目。登记待播/当前索引并保持 trackCounter 指向
        // 目标的下一首，同时启动当前与下一首的惰性加载。返回目标索引（全部不可用时为 -1）。
        private static int ResolveCustomTarget(int count, out AudioClip clip)
        {
            clip = null;
            if (count <= 0)
            {
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                return -1;
            }
            if (pendingCustomIndex >= 0)
            {
                int pending = pendingCustomIndex;
                if (pending < count && !playlist.IsFailed(pending))
                {
                    currentCustomIndex = pending;
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                    int next = FindNextPlayableAfter(pending, count);
                    playlist.SetWindow(pending, next);
                    clip = playlist.GetOrStartLoad(pending, prewarm: true);
                    if (next >= 0 && next != pending)
                    {
                        playlist.GetOrStartLoad(next, prewarm: true);
                    }
                    return pending;
                }
                if (pending < count)
                {
                    playlist.MarkFailed(pending);
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                }
                else
                {
                    NormalizeIndex(count);
                }
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
            }
            int cursor = NormalizeIndex(count);
            int effective = playlist.FindNextPlayable(cursor);
            if (effective < 0)
            {
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                return -1;
            }
            pendingCustomIndex = effective;
            currentCustomIndex = effective;
            trackCounter = count > 1 ? (effective + 1) % count : 0;
            int nextIndex = FindNextPlayableAfter(effective, count);
            playlist.SetWindow(effective, nextIndex);
            clip = playlist.GetOrStartLoad(effective, prewarm: true);
            if (nextIndex >= 0 && nextIndex != effective)
            {
                playlist.GetOrStartLoad(nextIndex, prewarm: true);
            }
            return effective;
        }

        // 开始加载当前待播曲，并后台预取/预热下一首。驱动方（Tick/TryPlayNextTrack）在后续帧
        // 发现当前 clip 就绪后再真正播放。
        private static void EnsureUpcomingLoaded()
        {
            int count = playlist.Count;
            if (count == 0)
            {
                return;
            }
            AudioClip clip;
            ResolveCustomTarget(count, out clip);
        }

        // Raid start edge: the menu playlist must be rebuilt when returning to the menu, and
        // pending recovery/prewarm state from the previous menu session is discarded.
        internal static void OnRaidStarted()
        {
            HasReloadedAudio = false;
            recoveryPending = false;
            menuTrackWasPlaying = false;
            customPlaybackStarted = false;
            pendingCustomIndex = -1;
            currentCustomIndex = -1;
            allFailedFallbackActive = false;
            playlist.Clear();
        }

        // Main thread, every frame: records whether the custom menu playlist is currently playing.
        // The reset callback fires after the engine has already stopped the source, so this is the
        // only reliable signal of what was audible at reset time.
        internal static void RecordMenuSourceState()
        {
            if (Plugin.InRaid)
            {
                menuTrackWasPlaying = false;
                return;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            menuTrackWasPlaying = source != null && source.isPlaying && IsPlaylistClip(source.clip);
        }

        // Main thread: drops the invalidated streaming clips after an audio engine reset while
        // preserving the path playlist/cursor, so the current and next clips are rebuilt lazily
        // from cached stream info.
        internal static void HandleAudioSystemReset()
        {
            try
            {
                if (!IsCustomMenuAllowedNow)
                {
                    return;
                }
                if (Plugin.InRaid)
                {
                    playlist.Clear();
                    HasReloadedAudio = false;
                    recoveryPending = false;
                    menuTrackWasPlaying = false;
                    pendingCustomIndex = -1;
                    currentCustomIndex = -1;
                    allFailedFallbackActive = false;
                    return;
                }
                if (!HasReloadedAudio || playlist.Count == 0)
                {
                    Plugin.LogInfo("音频系统重置：主菜单歌单为空，重新生成歌单");
                    LoadAudioClips();
                    return;
                }
                AudioSource source = Audio.menuMusicAudioSource;
                GUISounds guiSounds = Singleton<GUISounds>.Instance;
                if (source == null && guiSounds != null)
                {
                    source = guiSounds._backgroundMusicAudioSource;
                }
                int count = playlist.Count;
                int playingOldIndex = source != null && source.clip != null ? playlist.IndexOfClip(source.clip) : -1;
                bool wasPlayingCustom = menuTrackWasPlaying;
                int restoreIndex = playingOldIndex;
                bool hadPending = pendingCustomIndex >= 0 && pendingCustomIndex < count;
                if (restoreIndex < 0 && currentCustomIndex >= 0 && currentCustomIndex < count)
                {
                    restoreIndex = currentCustomIndex;
                }
                if (restoreIndex < 0 && hadPending)
                {
                    restoreIndex = pendingCustomIndex;
                }
                if (restoreIndex < 0 && wasPlayingCustom && count > 0)
                {
                    restoreIndex = ((trackCounter - 1) % count + count) % count;
                }
                bool userPaused = MenuMusicJukebox.IsUserPaused;
                bool hideoutPaused = MenuMusicJukebox.IsHideoutPaused;
                int oldCounter = trackCounter;
                if (source != null && playingOldIndex >= 0)
                {
                    source.Stop();
                    source.clip = null;
                }
                // Only the track-end timer is tied to the old clip. User and hideout pause state is
                // kept so the existing resume paths continue the rebuilt playlist.
                MenuMusicJukebox.CancelTimer();
                // Reset recovery is a normal initial attempt: keep failed markers only when the
                // automatic retry budget is exhausted so all-failed stays silent.
                bool exhausted = retryTracker.IsExhausted;
                playlist.DropLoadedClips(preserveFailures: exhausted);
                retryTracker.BeginNewGeneration();

                bool restoreCurrent = restoreIndex >= 0
                    && (playingOldIndex >= 0 || wasPlayingCustom || hadPending || userPaused || hideoutPaused);
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                allFailedFallbackActive = false;
                if (restoreCurrent)
                {
                    pendingCustomIndex = restoreIndex;
                    currentCustomIndex = restoreIndex;
                    trackCounter = count > 1 ? (restoreIndex + 1) % count : 0;
                }
                else if (count > 0)
                {
                    trackCounter = ((oldCounter % count) + count) % count;
                }
                else
                {
                    trackCounter = 0;
                }
                recoveryPending = false;
                HasReloadedAudio = true;
                string message = "音频系统重置，已清理主菜单歌单缓存（" + playlist.Count + " 首，按需重建）";
                if (restoreCurrent)
                {
                    message += "，将恢复当前曲目: " + playlist.GetName(restoreIndex);
                }
                Plugin.LogInfo(message);
                EnsureUpcomingLoaded();
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogError("处理音频系统重置时出错: " + e);
            }
        }

        // Returns true when the given clip is one of the current custom playlist clips (or a
        // vanilla fallback clip).
        private static bool IsPlaylistClip(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            if (playlist.IndexOfClip(clip) >= 0)
            {
                return true;
            }
            for (int i = 0; i < trackArray.Count; i++)
            {
                if (trackArray[i] == clip)
                {
                    return true;
                }
            }
            return false;
        }

        private static void HandBackMenuChannelToGame(AudioSource source)
        {
            if (source == null || !hasOriginalMenuMixerGroup)
            {
                return;
            }
            if (source.outputAudioMixerGroup != originalMenuMixerGroup)
            {
                source.outputAudioMixerGroup = originalMenuMixerGroup;
            }
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds != null && guiSounds.BackgroundMusicActive
                && Mathf.Abs(source.volume - 1f) > 0.001f)
            {
                DG.Tweening.DOTween.Kill(source);
                source.volume = 1f;
            }
        }

        // 自定义歌单全部不可用时的原版回退：交还声道混音组，声道当前确实在播放非自定义
        // 原版曲目时复用当前播放且不重复启动；声道未在播放原版曲目（含回退标志残留但声道
        // 已停止）时重新启动一次原版菜单音乐。
        private static void EnsureVanillaFallbackPlaying(AudioSource source)
        {
            if (source != null)
            {
                HandBackMenuChannelToGame(source);
            }
            bool vanillaPlaying = source != null && source.isPlaying && source.clip != null
                && !IsCustomPlaylistClip(source.clip);
            if (allFailedFallbackActive && vanillaPlaying)
            {
                return;
            }
            allFailedFallbackActive = true;
            if (vanillaPlaying)
            {
                return;
            }
            Plugin.PlayMenuMusic();
        }

        // Stops a playing custom clip whose audio data became unusable and reloads the playlist
        // starting from that track.
        private static void RecoverFromInvalidPlayingClip(AudioSource source, int playingIndex)
        {
            Plugin.LogWarning("主菜单歌单曲目音频数据已失效，重新加载当前曲目");
            if (source != null)
            {
                source.Stop();
                source.clip = null;
            }
            MenuMusicJukebox.CancelTimer();
            int count = playlist.Count;
            pendingCustomIndex = playingIndex;
            currentCustomIndex = playingIndex;
            trackCounter = count > 1 ? (playingIndex + 1) % count : 0;
            bool exhausted = retryTracker.IsExhausted;
            playlist.DropLoadedClips(preserveFailures: exhausted);
            retryTracker.BeginNewGeneration();
            recoveryPending = true;
            allFailedFallbackActive = false;
            EnsureUpcomingLoaded();
        }

        // Keeps the custom menu playlist in control of the game's menu music channel while the
        // game reports background music as active (BackgroundMusicActive is false in raid,
        // hideout, results and full-screen screens). Handles:
        // - loading/ensuring the current and next clips lazily;
        // - switching back to the custom playlist after its clips are ready;
        // - starting the playlist when the channel is silent;
        // - replacing a non-playlist (vanilla) track once the current custom clip is ready.
        internal static void TickMenuMusicRecovery()
        {
            if (Plugin.InRaid || Plugin.InHideout)
            {
                return;
            }
            if (!IsCustomMenuAllowedNow)
            {
                return;
            }
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds == null || !guiSounds.BackgroundMusicActive)
            {
                return;
            }
            if (MenuMusicJukebox.IsAnyPaused)
            {
                return;
            }
            if (Audio.menuMusicAudioSource == null)
            {
                Audio.menuMusicAudioSource = guiSounds._backgroundMusicAudioSource;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source == null)
            {
                return;
            }
            if (!HasReloadedAudio)
            {
                LoadAudioClips();
                if (playlist.Count == 0)
                {
                    HandleMenuAllFailed();
                    EnsureVanillaFallbackPlaying(source);
                }
                return;
            }
            if (playlist.Count == 0)
            {
                HandleMenuAllFailed();
                EnsureVanillaFallbackPlaying(source);
                return;
            }
            int count = playlist.Count;
            int playingIndex = source.isPlaying ? playlist.IndexOfClip(source.clip) : -1;
            if (playingIndex >= 0)
            {
                if (!Plugin.IsClipUsable(source.clip))
                {
                    RecoverFromInvalidPlayingClip(source, playingIndex);
                    return;
                }
                pendingCustomIndex = -1;
                currentCustomIndex = playingIndex;
                trackCounter = count > 1 ? (playingIndex + 1) % count : 0;
                allFailedFallbackActive = false;
                recoveryPending = false;
                int playingNext = FindNextPlayableAfter(playingIndex, count);
                playlist.SetWindow(playingIndex, playingNext);
                if (playingNext >= 0 && playingNext != playingIndex)
                {
                    playlist.GetOrStartLoad(playingNext, prewarm: true);
                }
                float targetVolume = Plugin.GetMenuMusicTargetVolume();
                if (Mathf.Abs(source.volume - targetVolume) > 0.001f)
                {
                    DG.Tweening.DOTween.Kill(source);
                    source.volume = targetVolume;
                }
                return;
            }
            AudioClip clip;
            int effective = ResolveCustomTarget(count, out clip);
            if (effective < 0)
            {
                HandleMenuAllFailed();
                EnsureVanillaFallbackPlaying(source);
                return;
            }
            if (clip == null)
            {
                // Still loading: leave any vanilla track playing; countdown resumes next frame.
                return;
            }
            if (source.isPlaying && !recoveryPending)
            {
                // A non-playlist (vanilla) track is playing while background music is active;
                // switch to the custom playlist now that the current clip is ready.
                Plugin.LogInfo("主菜单正在播放非自定义曲目，切换为自定义主菜单音乐");
                Plugin.PlayMenuMusic();
                return;
            }
            if (recoveryPending)
            {
                recoveryPending = false;
                Plugin.LogInfo("主菜单歌单已重新加载，切回自定义主菜单音乐");
                Plugin.PlayMenuMusic();
                return;
            }
            if (!source.isPlaying)
            {
                Plugin.LogInfo("主菜单音乐声道未播放，开始播放自定义主菜单音乐");
                Plugin.PlayMenuMusic();
            }
        }

        // Drives the menu playlist to playback inside the hideout when the menu music source is
        // selected: lazily created, skipped or previous tracks become ready over several frames.
        // The hideout volume is handled by FadeMenuMusicInHideout.
        internal static void EnsureMenuMusicPlayingInHideout()
        {
            if (Plugin.InRaid || !Plugin.InHideout || Plugin.HideoutMusicActive)
            {
                return;
            }
            if (!IsCustomMenuAllowedNow)
            {
                return;
            }
            if (MenuMusicJukebox.IsAnyPaused)
            {
                return;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source == null)
            {
                return;
            }
            if (!HasReloadedAudio || playlist.Count == 0)
            {
                if (!HasReloadedAudio)
                {
                    LoadAudioClips();
                    if (playlist.Count == 0)
                    {
                        HandleMenuAllFailed();
                        EnsureVanillaFallbackPlaying(source);
                    }
                    return;
                }
                HandleMenuAllFailed();
                EnsureVanillaFallbackPlaying(source);
                return;
            }
            int count = playlist.Count;
            int playingIndex = source.isPlaying ? playlist.IndexOfClip(source.clip) : -1;
            if (playingIndex >= 0)
            {
                if (!Plugin.IsClipUsable(source.clip))
                {
                    RecoverFromInvalidPlayingClip(source, playingIndex);
                    return;
                }
                pendingCustomIndex = -1;
                currentCustomIndex = playingIndex;
                trackCounter = count > 1 ? (playingIndex + 1) % count : 0;
                allFailedFallbackActive = false;
                recoveryPending = false;
                int playingNext = FindNextPlayableAfter(playingIndex, count);
                playlist.SetWindow(playingIndex, playingNext);
                if (playingNext >= 0 && playingNext != playingIndex)
                {
                    playlist.GetOrStartLoad(playingNext, prewarm: true);
                }
                return;
            }
            AudioClip clip;
            int effective = ResolveCustomTarget(count, out clip);
            if (effective < 0)
            {
                HandleMenuAllFailed();
                EnsureVanillaFallbackPlaying(source);
                return;
            }
            if (clip == null)
            {
                return;
            }
            recoveryPending = false;
            Plugin.PlayMenuMusic();
        }

        // 每帧由 MusicPlayerBehaviour.Update() 调用：跟踪当前上下文是否允许自定义主菜单歌单
        // （主菜单跟随主菜单开关；藏身处内来源为「主菜单歌单」且启用藏身处音乐时始终允许）。
        internal static void TickMenuMusicEnableState(bool inHideout)
        {
            bool allowed = IsCustomMenuAllowedNow;
            if (!menuEnableStateInitialized)
            {
                menuEnableStateInitialized = true;
                previousCustomMenuAllowed = allowed;
                return;
            }
            if (allowed == previousCustomMenuAllowed)
            {
                return;
            }
            previousCustomMenuAllowed = allowed;
            try
            {
                if (allowed)
                {
                    HandleMenuMusicEnabled(inHideout);
                }
                else
                {
                    HandleMenuMusicDisabled(inHideout);
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogError("处理主菜单音乐启用状态切换时出错: " + e);
            }
        }

        // 自定义主菜单歌单切换为不可用（关闭主菜单音乐、离开藏身处且主菜单音乐关闭、
        // 藏身处内关闭藏身处音乐或切到藏身处歌单来源）：停止自定义播放、把声道交还游戏的混音组；
        // 在主菜单立即切回原版音乐，在藏身处保留正在播放的曲目暂停位置并标记藏身处暂停，
        // 使离开时清理并重启当前来源。
        private static void HandleMenuMusicDisabled(bool inHideout)
        {
            AudioSource source = Audio.menuMusicAudioSource;
            bool reuseVanilla = !inHideout && !Plugin.InRaid && source != null
                && source.isPlaying && source.clip != null && !IsCustomPlaylistClip(source.clip);
            if (!reuseVanilla)
            {
                // 复用正在播放的原版曲目时保留其播完计时器，避免切回后停在当前曲末尾。
                MenuMusicJukebox.CancelTimer();
            }
            bool preserveHideoutPause = inHideout && source != null && source.clip != null
                && Plugin.IsClipUsable(source.clip) && (source.isPlaying || source.time > 0f);
            float remaining = 0f;
            if (source != null)
            {
                if (preserveHideoutPause)
                {
                    if (source.isPlaying)
                    {
                        remaining = Mathf.Max(0f, source.clip.length - source.time);
                        source.Pause();
                    }
                    else if (source.time > 0f)
                    {
                        remaining = Mathf.Max(0f, source.clip.length - source.time);
                    }
                }
                else if (!reuseVanilla)
                {
                    DG.Tweening.DOTween.Kill(source);
                    source.Stop();
                    source.clip = null;
                }
            }
            if (!preserveHideoutPause)
            {
                ResetCustomPlaybackState(!reuseVanilla);
            }
            MenuMusicJukebox.ResetUserPause();
            if (inHideout)
            {
                if (preserveHideoutPause)
                {
                    MenuMusicJukebox.MarkHideoutPaused(remaining);
                }
                else
                {
                    // 藏身处内停用自定义主菜单歌单时仍标记藏身处暂停，
                    // 使离开藏身处时 ResumeForHideout 能执行恢复原版音乐的路径。
                    MenuMusicJukebox.MarkHideoutPaused(0f);
                }
            }
            if (!preserveHideoutPause)
            {
                HandBackMenuChannelToGame(source);
            }
            if (!inHideout && !Plugin.InRaid)
            {
                if (reuseVanilla)
                {
                    Plugin.EnsureMenuMusicAudible(source, "恢复原版菜单音乐");
                }
                else
                {
                    Plugin.PlayMenuMusic();
                    if (Audio.menuMusicAudioSource != null)
                    {
                        Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "恢复原版菜单音乐");
                    }
                }
            }
            if (preserveHideoutPause)
            {
                Plugin.LogInfo("自定义主菜单歌单已停用：藏身处内保留暂停位置");
            }
            else if (inHideout)
            {
                Plugin.LogInfo("自定义主菜单歌单已停用");
            }
            else
            {
                Plugin.LogInfo("自定义主菜单歌单已停用：已停止自定义播放并切回原版音乐");
            }
        }

        // 自定义主菜单歌单切换为可用：重置会话状态；在主菜单重新生成歌单并切回自定义音乐，
        // 在藏身处/raid 内交给对应的每帧逻辑处理。
        private static void HandleMenuMusicEnabled(bool inHideout)
        {
            ResetCustomPlaybackState(!inHideout && !Plugin.InRaid);
            Plugin.LogInfo("自定义主菜单歌单已启用");
            if (inHideout || Plugin.InRaid)
            {
                return;
            }
            if (!HasReloadedAudio || playlist.Count == 0)
            {
                LoadAudioClips();
            }
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds != null && guiSounds.BackgroundMusicActive && !MenuMusicJukebox.IsAnyPaused)
            {
                Plugin.PlayMenuMusic();
            }
        }

        private static void CaptureMenuMixerGroup(AudioSource source)
        {
            if (hasOriginalMenuMixerGroup || source == null)
            {
                return;
            }
            originalMenuMixerGroup = source.outputAudioMixerGroup;
            hasOriginalMenuMixerGroup = true;
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, ref bool __result)
        {
            try
            {
                Audio.menuMusicAudioSource = __instance._backgroundMusicAudioSource;
                CaptureMenuMixerGroup(Audio.menuMusicAudioSource);

                if (Plugin.InRaid)
                {
                    return true;
                }

                if (!IsCustomMenuAllowedNow)
                {
                    // 未配置自定义主菜单音乐（或已停用）：读取游戏当前活跃歌单（_activeTracks，已含
                    // base/overlay 合成结果），为空时回退 _baseTracks；游戏曲目列表变化时重建并
                    // 重新随机原版回退歌单，未变化时保留现有顺序与游标。点唱机控制同样使用该列表。
                    List<AudioClip> currentTracks = ReadVanillaTrackClips(__instance);
                    if (trackArray.Count == 0 || VanillaTrackListChanged(currentTracks))
                    {
                        RebuildVanillaTrackArray(currentTracks);
                    }
                    if (trackArray.Count == 0)
                    {
                        return true;
                    }
                    return TryPlayNextTrack(__instance, ref __result);
                }

                // 自定义歌单的路径列表尚未生成或为空：生成后先放行原版，当前 clip 加载完成后
                // 由 TickMenuMusicRecovery 切换到自定义音乐。
                if (!HasReloadedAudio || playlist.Count == 0)
                {
                    if (!HasReloadedAudio)
                    {
                        LoadAudioClips();
                    }
                    if (playlist.Count == 0)
                    {
                        HandleMenuAllFailed();
                        allFailedFallbackActive = true;
                    }
                    HandBackMenuChannelToGame(Audio.menuMusicAudioSource);
                    return true;
                }
                return TryPlayNextTrack(__instance, ref __result);
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("Error while loading music " + e);
                return true;
            }
        }

        // 读取游戏当前活跃菜单曲目（_activeTracks，为空则 _baseTracks）作为原版回退来源。
        private static List<AudioClip> ReadVanillaTrackClips(GUISounds sounds)
        {
            List<AudioClip> clips = new List<AudioClip>();
            MenuMusicPlaylist menuPlaylist = sounds != null ? sounds._menuPlaylist : null;
            if (menuPlaylist == null)
            {
                return clips;
            }
            Il2CppSystem.Collections.Generic.List<AudioClip> activeTracks = menuPlaylist._activeTracks;
            if (activeTracks != null && activeTracks.Count > 0)
            {
                for (int i = 0; i < activeTracks.Count; i++)
                {
                    AudioClip clip = activeTracks[i];
                    if (clip != null)
                    {
                        clips.Add(clip);
                    }
                }
            }
            if (clips.Count == 0)
            {
                Il2CppReferenceArray<AudioClip> baseTracks = menuPlaylist._baseTracks;
                if (baseTracks != null)
                {
                    for (int i = 0; i < baseTracks.Length; i++)
                    {
                        AudioClip clip = baseTracks[i];
                        if (clip != null)
                        {
                            clips.Add(clip);
                        }
                    }
                }
            }
            return clips;
        }

        // 检测游戏活跃曲目列表相对上次构建原版回退歌单时是否发生变化。
        private static bool VanillaTrackListChanged(List<AudioClip> current)
        {
            if (current.Count != vanillaTrackSource.Count)
            {
                return true;
            }
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i] != vanillaTrackSource[i])
                {
                    return true;
                }
            }
            return false;
        }

        // 按现状重建并随机化原版回退歌单，同时把游标复位到新歌单开头。
        private static void RebuildVanillaTrackArray(List<AudioClip> sourceClips)
        {
            vanillaTrackSource.Clear();
            for (int i = 0; i < sourceClips.Count; i++)
            {
                vanillaTrackSource.Add(sourceClips[i]);
            }
            List<AudioClip> shuffled = new List<AudioClip>(sourceClips);
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int j = Plugin.rand.Next(i + 1);
                AudioClip swap = shuffled[i];
                shuffled[i] = shuffled[j];
                shuffled[j] = swap;
            }
            trackArray.Clear();
            trackNamesArray.Clear();
            foreach (AudioClip clip in shuffled)
            {
                trackArray.Add(clip);
                trackNamesArray.Add(clip.name);
            }
            trackCounter = 0;
        }

        // 从当前歌单播放下一首并登记播完回调。返回 true 表示放行游戏原方法；
        // 返回 false 表示已由模组播放，并将 __result 置为 true（PlayNextMenuTrack 的返回值
        // 被 PlayMenuAudio 用于决定是否重建菜单环境音）。
        private static bool TryPlayNextTrack(GUISounds sounds, ref bool __result)
        {
            if (IsCustomMenuAllowedNow)
            {
                return TryPlayNextCustomTrack(sounds, ref __result);
            }
            if (trackArray.Count == 0)
            {
                return true;
            }
            if (trackArray.Count == 1 || trackCounter < 0 || trackCounter >= trackArray.Count)
            {
                trackCounter = 0;
            }
            AudioClip clip = trackArray[trackCounter];
            if (!Plugin.IsClipUsable(clip))
            {
                HandBackMenuChannelToGame(sounds._backgroundMusicAudioSource);
                return true;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source == null)
            {
                return true;
            }
            // 停止游戏当前菜单音乐；StopMenuBackgroundMusic 会调用 StopAudioCallbackCoroutine，
            // 其 Postfix 同步取消模组上一首的播完计时器。
            sounds.StopMenuBackgroundMusic();
            MenuMusicJukebox.CancelTimer();
            source.clip = clip;
            // 未配置自定义歌单（原版回退）时必须把声道交还游戏原始混音组，
            // 让原版音乐继续受游戏"音乐音量"控制。
            HandBackMenuChannelToGame(source);
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                HandBackMenuChannelToGame(sounds._backgroundMusicAudioSource);
                return true;
            }
            source.Play();
            Plugin.EnsureMenuMusicAudible(source, "播放原版曲目");
            MenuMusicJukebox.ResetUserPause();
            string trackName = (trackCounter < trackNamesArray.Count) ? trackNamesArray[trackCounter] : clip.name;
            Plugin.LogInfo("Playing (vanilla) " + trackName);
            MenuMusicJukebox.menuMusicTimer = Scheduler.Schedule(clip.length, new Action(Plugin.PlayMenuMusic));
            trackCounter++;
            if (trackCounter >= trackArray.Count)
            {
                trackCounter = 0;
            }
            __result = true;
            return false;
        }

        private static bool TryPlayNextCustomTrack(GUISounds sounds, ref bool __result)
        {
            int count = playlist.Count;
            if (count == 0)
            {
                HandleMenuAllFailed();
                allFailedFallbackActive = true;
                HandBackMenuChannelToGame(sounds._backgroundMusicAudioSource);
                return true;
            }
            AudioClip clip;
            int effective = ResolveCustomTarget(count, out clip);
            if (effective < 0)
            {
                HandleMenuAllFailed();
                allFailedFallbackActive = true;
                HandBackMenuChannelToGame(sounds._backgroundMusicAudioSource);
                return true;
            }
            bool wasPrewarmed = playlist.IsPrewarmed(effective);
            if (clip == null)
            {
                if (!customPlaybackStarted && !Plugin.InHideout)
                {
                    // 首次进入菜单时当前曲仍在探测/创建：放行原版音乐直到就绪。
                    HandBackMenuChannelToGame(sounds._backgroundMusicAudioSource);
                    return true;
                }
                // 真正停止原版声道尝试自定义曲目前，原版回退即失效，后续全失败可再次回退。
                allFailedFallbackActive = false;
                sounds.StopMenuBackgroundMusic();
                MenuMusicJukebox.CancelTimer();
                __result = false;
                return false;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source == null)
            {
                return true;
            }
            // 停止原版声道尝试自定义曲目前，原版回退即失效，后续全失败可再次回退。
            allFailedFallbackActive = false;
            // 停止游戏当前菜单音乐；StopMenuBackgroundMusic 会调用 StopAudioCallbackCoroutine，
            // 其 Postfix 同步取消模组上一首的播完计时器。
            sounds.StopMenuBackgroundMusic();
            MenuMusicJukebox.CancelTimer();
            source.clip = clip;
            // 自定义主菜单音乐与藏身处/出生等模组声道一样直达输出，不经过游戏 Music 混音组，
            // 避免混音链衰减导致自定义菜单音乐明显偏小。
            CaptureMenuMixerGroup(source);
            string previousGroupName = source.outputAudioMixerGroup != null ? source.outputAudioMixerGroup.name : "none";
            source.outputAudioMixerGroup = null;
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                playlist.ClearPrewarmFlag(effective);
                Plugin.LogWarning("主菜单歌单曲目流式播放启动失败，跳过: " + playlist.GetName(effective));
                playlist.MarkFailed(effective);
                pendingCustomIndex = -1;
                currentCustomIndex = -1;
                trackCounter = count > 1 ? (effective + 1) % count : 0;
                sounds.StopMenuBackgroundMusic();
                MenuMusicJukebox.CancelTimer();
                __result = false;
                return false;
            }
            playlist.ClearPrewarmFlag(effective);
            source.Play();
            retryTracker.NotifyPlaybackStarted();
            Plugin.EnsureMenuMusicAudible(source, "播放曲目");
            customPlaybackStarted = true;
            allFailedFallbackActive = false;
            // 新曲目开始播放，清除旧曲目的用户暂停状态。
            MenuMusicJukebox.ResetUserPause();
            string trackName = playlist.GetName(effective);
            float musicVolumeDb = 0f;
            bool hasMusicVolume = false;
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds != null && guiSounds.MasterMixer != null)
            {
                hasMusicVolume = guiSounds.MasterMixer.GetFloat("MusicVolume", out musicVolumeDb);
            }
            Plugin.LogInfo("Playing " + trackName + " (volume=" + source.volume.ToString("F2")
                + ", previousMixerGroup=" + previousGroupName
                + ", mixerMusicVolume=" + (hasMusicVolume ? musicVolumeDb.ToString("F1") : "n/a")
                + ", prewarmed=" + (wasPrewarmed ? "true" : "false") + ")");
            MenuMusicJukebox.menuMusicTimer = Scheduler.Schedule(clip.length, new Action(Plugin.PlayMenuMusic));
            pendingCustomIndex = -1;
            currentCustomIndex = effective;
            trackCounter = count > 1 ? (effective + 1) % count : 0;
            int next = FindNextPlayableAfter(effective, count);
            playlist.SetWindow(effective, next);
            if (next >= 0 && next != effective)
            {
                playlist.GetOrStartLoad(next, prewarm: true);
            }
            __result = true;
            return false;
        }
    }

    // 游戏的菜单音乐停止流程调用 StopAudioCallbackCoroutine 取消自身播完回调时，
    // 同步取消模组自有的播完计时器。
    public class MenuMusicStopCoroutinePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(GUISounds), nameof(GUISounds.StopAudioCallbackCoroutine));
            if (method == null)
            {
                Plugin.LogSource.LogError("MenuMusicStopCoroutinePatch: 找不到 GUISounds.StopAudioCallbackCoroutine，菜单音乐计时取消补丁未生效");
            }
            return method;
        }

        [PatchPostfix]
        static void Postfix()
        {
            MenuMusicJukebox.CancelTimer();
        }
    }
}
