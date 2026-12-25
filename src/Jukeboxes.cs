using FavoriteMusicPlayer.Patches;
using System;
using UnityEngine;

namespace FavoriteMusicPlayer
{
    // Jukebox controls and track-end scheduling for the game's main menu music channel.
    public static class MenuMusicJukebox
    {
        internal static Scheduler.ScheduledTimer menuMusicTimer;
        private static bool paused = false;
        private static float pausedTime = 0f;

        // Pause state driven by hideout enter/exit, independent of the user jukebox pause.
        // Manually restarting, going to the previous or skipping a track clears it.
        private static bool hideoutPaused = false;
        private static float hideoutPausedRemaining = 0f;

        // Cancels the pending track-end callback (if any) and clears the stored timer.
        internal static void CancelTimer()
        {
            if (menuMusicTimer != null)
            {
                Scheduler.Cancel(menuMusicTimer);
                menuMusicTimer = null;
            }
        }

        // Clears the user jukebox pause state when a fresh track starts.
        internal static void ResetUserPause()
        {
            paused = false;
            pausedTime = 0f;
        }

        // True while the menu playlist is paused by the user jukebox or the hideout pause.
        internal static bool IsAnyPaused
        {
            get { return paused || hideoutPaused; }
        }

        internal static bool IsUserPaused
        {
            get { return paused; }
        }

        internal static bool IsHideoutPaused
        {
            get { return hideoutPaused; }
        }

        // Clears all menu jukebox pause state and cancels a pending track timer when the
        // menu/raid session changes; hideout pause state is kept only within a hideout visit.
        internal static void ResetState()
        {
            CancelTimer();
            ResetUserPause();
            ClearHideoutPause();
        }

        // Clears the hideout-driven pause marker and its stored remaining time.
        internal static void ClearHideoutPause()
        {
            hideoutPaused = false;
            hideoutPausedRemaining = 0f;
        }

        // Entering the hideout pauses the main menu playlist; no-op when not playing or already user-paused.
        internal static void PauseForHideout()
        {
            if (hideoutPaused || Audio.menuMusicAudioSource == null
                || !Audio.menuMusicAudioSource.isPlaying || paused)
            {
                return;
            }
            Audio.menuMusicAudioSource.Pause();
            CancelTimer();
            hideoutPausedRemaining = Audio.menuMusicAudioSource.clip.length - Audio.menuMusicAudioSource.time;
            hideoutPaused = true;
        }

        // Marks the menu playlist as paused by the hideout, recording the remaining time when the
        // source is still playing so the exit path can resume from that point. Keeps an existing
        // hideout pause position intact.
        internal static void MarkHideoutPaused(float remainingSeconds = 0f)
        {
            CancelTimer();
            if (!hideoutPaused)
            {
                hideoutPaused = true;
                hideoutPausedRemaining = remainingSeconds > 0f ? remainingSeconds : 0f;
            }
        }

        // Resumes the paused main menu playlist from the pause point and re-arms the track-end timer.
        internal static void ResumeForHideout()
        {
            if (!hideoutPaused)
            {
                return;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source == null)
            {
                // Without a source the pause position cannot be restored; clear the stale marker
                // so recovery and mundane menu logic are not blocked for the rest of the visit.
                ClearHideoutPause();
                CancelTimer();
                Plugin.LogInfo("主菜单音乐声道不可用，已清除藏身处暂停状态");
                // 离开藏身处返回主菜单且不再允许自定义歌单时，恢复原版主菜单音乐；
                // 藏身处内（每帧调用）与 raid 内不启动，自定义允许时交给 TickMenuMusicRecovery。
                if (!Plugin.InHideout && !Plugin.InRaid && !MenuMusicPatch.IsCustomMenuAllowedNow)
                {
                    MenuMusicPatch.ResetCustomPlaybackState(true);
                    Plugin.PlayMenuMusic();
                    if (Audio.menuMusicAudioSource != null)
                    {
                        Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "离开藏身处恢复原版音乐");
                    }
                }
                return;
            }
            AudioClip clip = source.clip;
            bool customActive = MenuMusicPatch.IsCustomMenuAllowedNow;
            bool usable = Plugin.IsClipUsable(clip);
            bool customClip = MenuMusicPatch.IsCustomPlaylistClip(clip);
            if (!usable || (!customActive && customClip) || (customActive && !customClip))
            {
                hideoutPaused = false;
                hideoutPausedRemaining = 0f;
                CancelTimer();
                source.Stop();
                source.clip = null;
                if (clip == null)
                {
                    Plugin.LogInfo("主菜单歌单曲目已清理，等待按需加载后继续播放");
                }
                else if (!customClip)
                {
                    Plugin.LogInfo("停用尚未切换的原版菜单音乐，等待自定义曲目就绪");
                }
                else
                {
                    Plugin.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
                }
                if (!customActive)
                {
                    MenuMusicPatch.ResetCustomPlaybackState(true);
                    Plugin.PlayMenuMusic();
                    if (Audio.menuMusicAudioSource != null)
                    {
                        Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "离开藏身处恢复原版音乐");
                    }
                }
                return;
            }
            float remaining = hideoutPausedRemaining;
            if (remaining <= 0f)
            {
                // A user-paused or stale pause can leave the stored remaining at 0 while the
                // source still holds a valid position; derive it from the source instead of
                // scheduling a 0-second switch to the next track.
                float fromPosition = clip.length - source.time;
                remaining = fromPosition > 0f ? fromPosition : clip.length;
            }
            source.UnPause();
            Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "离开藏身处");
            // Cancel any timer left over from a track restart inside the hideout before re-arming.
            CancelTimer();
            menuMusicTimer = Scheduler.Schedule(remaining, new Action(Plugin.PlayMenuMusic));
            Plugin.LogInfo("主菜单歌单从暂停处继续（剩余 " + remaining.ToString("F0") + "s）");
            hideoutPaused = false;
            hideoutPausedRemaining = 0f;
        }

        private static int NormalizeTrackIndex(int index, int count)
        {
            if (count <= 0)
            {
                return 0;
            }
            int value = index % count;
            return value < 0 ? value + count : value;
        }

        // Handles the "Jukebox" controls of the main menu: pause/resume, restart, previous, skip.
        public static void MenuMusicControls()
        {
            if (Plugin.InRaid)
            {
                return;
            }
            // Inside the hideout with the hideout playlist source the keys belong to HideoutMusicJukebox.
            if (Plugin.HideoutMusicActive)
            {
                return;
            }
            // Hideout music disabled keeps the menu playlist paused inside the hideout.
            if (Plugin.InHideout && !Plugin.HideoutMusicEnabled.Value)
            {
                return;
            }
            if (!SoundtrackJukebox.soundtrackCalled && Audio.menuMusicAudioSource != null)
            {
                if (Plugin.PauseTrack.Value.IsDown() && Audio.menuMusicAudioSource.isPlaying)
                {
                    Audio.menuMusicAudioSource.Pause();
                    CancelTimer();
                    pausedTime = Audio.menuMusicAudioSource.clip.length - Audio.menuMusicAudioSource.time;
                    paused = true;
                }
                else if (Plugin.PauseTrack.Value.IsDown() && paused)
                {
                    if (!Plugin.IsClipUsable(Audio.menuMusicAudioSource.clip))
                    {
                        AudioSource source = Audio.menuMusicAudioSource;
                        AudioClip invalidClip = source.clip;
                        bool customAllowed = MenuMusicPatch.IsCustomMenuAllowedNow;
                        int customTarget = customAllowed ? MenuMusicPatch.ActiveCustomTrackIndex : -1;
                        int vanillaTarget = -1;
                        if (!customAllowed)
                        {
                            int count = MenuMusicPatch.PlaylistCount;
                            if (count > 0)
                            {
                                int index = invalidClip != null
                                    ? MenuMusicPatch.trackArray.IndexOf(invalidClip)
                                    : -1;
                                vanillaTarget = index >= 0
                                    ? index
                                    : NormalizeTrackIndex(MenuMusicPatch.trackCounter - 1, count);
                            }
                        }
                        paused = false;
                        pausedTime = 0f;
                        CancelTimer();
                        source.Stop();
                        if (customAllowed)
                        {
                            if (customTarget >= 0)
                            {
                                MenuMusicPatch.RequestCustomTrack(customTarget);
                            }
                        }
                        else if (vanillaTarget >= 0)
                        {
                            MenuMusicPatch.trackCounter = vanillaTarget;
                        }
                        Plugin.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
                        Plugin.PlayMenuMusic();
                    }
                    else
                    {
                        Audio.menuMusicAudioSource.UnPause();
                        Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "取消暂停");
                        menuMusicTimer = Scheduler.Schedule(pausedTime, new Action(Plugin.PlayMenuMusic));
                        paused = false;
                    }
                }
                if (Plugin.RestartTrack.Value.IsDown())
                {
                    Audio.menuMusicAudioSource.Stop();
                    int count = MenuMusicPatch.PlaylistCount;
                    if (MenuMusicPatch.IsCustomMenuAllowedNow && count > 0)
                    {
                        int active = MenuMusicPatch.ActiveCustomTrackIndex;
                        int target;
                        if (active >= 0)
                        {
                            target = active;
                        }
                        else
                        {
                            int cursor = NormalizeTrackIndex(MenuMusicPatch.trackCounter, count);
                            target = (cursor - 1 + count) % count;
                        }
                        MenuMusicPatch.RequestCustomTrack(target);
                    }
                    else if (MenuMusicPatch.trackCounter != 0)
                    {
                        MenuMusicPatch.trackCounter--;
                    }
                    else if (count > 0)
                    {
                        MenuMusicPatch.trackCounter = count - 1;
                    }
                    CancelTimer();
                    paused = false;
                    hideoutPaused = false;
                    Plugin.PlayMenuMusic();
                }
                if (Plugin.PreviousTrack.Value.IsDown())
                {
                    Audio.menuMusicAudioSource.Stop();
                    int count = MenuMusicPatch.PlaylistCount;
                    if (MenuMusicPatch.IsCustomMenuAllowedNow && count > 0)
                    {
                        int active = MenuMusicPatch.ActiveCustomTrackIndex;
                        int target;
                        if (active >= 0)
                        {
                            target = (active - 1 + count) % count;
                        }
                        else
                        {
                            int cursor = NormalizeTrackIndex(MenuMusicPatch.trackCounter, count);
                            target = NormalizeTrackIndex(cursor - 2, count);
                        }
                        MenuMusicPatch.RequestCustomTrack(target);
                    }
                    else
                    {
                        MenuMusicPatch.trackCounter -= 2;
                        if (MenuMusicPatch.trackCounter < 0)
                        {
                            MenuMusicPatch.trackCounter = count > 0
                                ? NormalizeTrackIndex(MenuMusicPatch.trackCounter, count)
                                : 0;
                        }
                    }
                    CancelTimer();
                    paused = false;
                    hideoutPaused = false;
                    Plugin.PlayMenuMusic();
                }
                if (Plugin.SkipTrack.Value.IsDown())
                {
                    Audio.menuMusicAudioSource.Stop();
                    int count = MenuMusicPatch.PlaylistCount;
                    if (MenuMusicPatch.IsCustomMenuAllowedNow && count > 0)
                    {
                        int active = MenuMusicPatch.ActiveCustomTrackIndex;
                        int target = active >= 0
                            ? (active + 1) % count
                            : NormalizeTrackIndex(MenuMusicPatch.trackCounter, count);
                        MenuMusicPatch.RequestCustomTrack(target);
                    }
                    CancelTimer();
                    paused = false;
                    hideoutPaused = false;
                    Plugin.PlayMenuMusic();
                }
            }
        }
    }

    // Jukebox controls and track-end scheduling for the in-raid ambient soundtrack channel.
    public static class SoundtrackJukebox
    {
        internal static bool soundtrackCalled = false;
        internal static bool inRaid = false;
        internal static readonly LazyClipPlaylist Playlist = new LazyClipPlaylist("环境音乐");
        // trackCounter is the next-track cursor. pendingIndex is the target being loaded/awaited,
        // currentIndex is the playing (or paused) track; both are -1 when no active target exists.
        private static int trackCounter = 0;
        private static int pendingIndex = -1;
        private static int currentIndex = -1;
        internal static Scheduler.ScheduledTimer soundtrackTimer;
        private static bool paused = false;
        private static float pausedTime = 0f;
        private static float nextPlayAttemptTime = 0f;
        // Shared per-channel retry state: at most 3 automatic retries, 5 seconds apart.
        private static readonly AllFailedRetryTracker retryTracker = new AllFailedRetryTracker();

        internal static void CancelTimer()
        {
            if (soundtrackTimer != null)
            {
                Scheduler.Cancel(soundtrackTimer);
                soundtrackTimer = null;
            }
        }

        private static int NormalizeTrackCounter(int count)
        {
            if (count <= 0)
            {
                return 0;
            }
            int value = trackCounter % count;
            return value < 0 ? value + count : value;
        }

        // 当前活动曲目索引：加载/待播目标优先，其次是正在播放/暂停的曲目。
        private static int ActiveTrackIndex(int count)
        {
            if (count <= 0)
            {
                return -1;
            }
            if (pendingIndex >= 0 && pendingIndex < count)
            {
                return pendingIndex;
            }
            if (currentIndex >= 0 && currentIndex < count)
            {
                return currentIndex;
            }
            return -1;
        }

        // Clears all ambient soundtrack jukebox state for a new raid or after leaving a raid.
        internal static void ResetState()
        {
            CancelTimer();
            paused = false;
            pausedTime = 0f;
            nextPlayAttemptTime = 0f;
            soundtrackCalled = false;
            trackCounter = 0;
            pendingIndex = -1;
            currentIndex = -1;
            inRaid = false;
        }

        // Called when a new ambient playlist is generated normally; cancels pending retry waits
        // while keeping the retry budget.
        internal static void BeginNewPlaylistGeneration()
        {
            retryTracker.BeginNewGeneration();
        }

        // Handles the all-failed state of the ambient soundtrack. RetryNow clears the failed
        // markers synchronously; WaitStarted/ExhaustedNow only log; None is silent.
        private static void HandleAllFailed()
        {
            RetryAction action = retryTracker.OnAllFailed(Time.unscaledTime);
            if (action == RetryAction.WaitStarted)
            {
                Plugin.LogWarning("环境音乐歌单所有曲目均无法加载，5 秒后重试（第 "
                    + (retryTracker.RetriesUsed + 1) + "/" + AllFailedRetryTracker.MaxRetries + " 次）");
            }
            else if (action == RetryAction.RetryNow)
            {
                Plugin.LogWarning("环境音乐歌单所有曲目均无法加载，开始第 "
                    + retryTracker.RetriesUsed + "/" + AllFailedRetryTracker.MaxRetries + " 次重试");
                Playlist.ClearFailed();
            }
            else if (action == RetryAction.ExhaustedNow)
            {
                Plugin.LogWarning("环境音乐歌单所有曲目均无法加载，已重试 3 次，本次游戏期间不再重试");
            }
        }

        // Starts the selected ambient track once it is loaded; PrepareForPlay failure marks it
        // failed and retries the next selection after 2 seconds.
        private static void PlayLoadedSoundtrack(int index, AudioClip clip, int count)
        {
            Audio.soundtrackAudioSource.clip = clip;
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                Playlist.ClearPrewarmFlag(index);
                Plugin.LogWarning("环境音乐流式播放启动失败，跳过: " + Playlist.GetName(index));
                Playlist.MarkFailed(index);
                pendingIndex = -1;
                currentIndex = -1;
                nextPlayAttemptTime = Time.unscaledTime + 2f;
                trackCounter = count > 1 ? (index + 1) % count : 0;
                soundtrackTimer = Scheduler.Schedule(2f, new Action(PlaySoundtrack));
                return;
            }
            Playlist.ClearPrewarmFlag(index);
            nextPlayAttemptTime = 0f;
            Audio.soundtrackAudioSource.Play();
            retryTracker.NotifyPlaybackStarted();
            pendingIndex = -1;
            currentIndex = index;
            Plugin.LogInfo("Playing " + Playlist.GetName(index));
            trackCounter = count > 1 ? (index + 1) % count : 0;
            int next = count > 1 ? Playlist.FindNextPlayable(trackCounter) : index;
            Playlist.SetWindow(index, next);
            if (next >= 0 && next != index)
            {
                Playlist.GetOrStartLoad(next, prewarm: true);
            }
            soundtrackTimer = Scheduler.Schedule(clip.length, new Action(PlaySoundtrack));
        }

        public static void PlaySoundtrack()
        {
            if (!Plugin.AmbientMusicEnabled.Value)
            {
                if (Audio.soundtrackAudioSource != null && Audio.soundtrackAudioSource.isPlaying)
                {
                    Audio.soundtrackAudioSource.Stop();
                }
                CancelTimer();
                paused = false;
                pausedTime = 0f;
                pendingIndex = -1;
                currentIndex = -1;
                return;
            }
            if (Time.unscaledTime < nextPlayAttemptTime)
            {
                return;
            }
            if (!soundtrackCalled || Audio.soundtrackAudioSource == null || Audio.soundtrackAudioSource.isPlaying
                || paused || Audio.spawnAudioSource.isPlaying
                || Playlist.Count == 0 || !Plugin.HasFinishedLoadingAudio)
            {
                return;
            }
            int count = Playlist.Count;
            if (pendingIndex >= 0)
            {
                int pending = pendingIndex;
                if (pending < count && !Playlist.IsFailed(pending))
                {
                    currentIndex = pending;
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                    int next = count > 1 ? Playlist.FindNextPlayable(trackCounter) : pending;
                    Playlist.SetWindow(pending, next);
                    AudioClip clip = Playlist.GetOrStartLoad(pending, prewarm: true);
                    if (next >= 0 && next != pending)
                    {
                        Playlist.GetOrStartLoad(next, prewarm: true);
                    }
                    if (clip == null)
                    {
                        // Still loading lazily; this method is called every frame in raid until ready.
                        return;
                    }
                    PlayLoadedSoundtrack(pending, clip, count);
                    return;
                }
                pendingIndex = -1;
                currentIndex = -1;
                if (pending < count)
                {
                    Playlist.MarkFailed(pending);
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                }
                else
                {
                    trackCounter = NormalizeTrackCounter(count);
                }
            }
            trackCounter = NormalizeTrackCounter(count);
            int index = Playlist.FindNextPlayable(trackCounter);
            if (index < 0)
            {
                pendingIndex = -1;
                currentIndex = -1;
                HandleAllFailed();
                return;
            }
            pendingIndex = index;
            currentIndex = index;
            trackCounter = count > 1 ? (index + 1) % count : 0;
            int nextIndex = count > 1 ? Playlist.FindNextPlayable(trackCounter) : index;
            Playlist.SetWindow(index, nextIndex);
            AudioClip loadedClip = Playlist.GetOrStartLoad(index, prewarm: true);
            if (nextIndex >= 0 && nextIndex != index)
            {
                Playlist.GetOrStartLoad(nextIndex, prewarm: true);
            }
            if (loadedClip == null)
            {
                // Still loading lazily; this method is called every frame in raid until ready.
                return;
            }
            PlayLoadedSoundtrack(index, loadedClip, count);
        }

        // Handles the "Jukebox" controls of the ambient soundtrack: pause/resume, restart, previous, skip.
        public static void SoundtrackControls()
        {
            if (!Plugin.AmbientMusicEnabled.Value)
            {
                return;
            }
            if (Audio.spawnAudioSource.isPlaying)
            {
                return;
            }
            if (Plugin.PauseTrack.Value.IsDown() && Audio.soundtrackAudioSource.isPlaying)
            {
                Audio.soundtrackAudioSource.Pause();
                CancelTimer();
                pausedTime = Audio.soundtrackAudioSource.clip.length - Audio.soundtrackAudioSource.time;
                paused = true;
            }
            else if (Plugin.PauseTrack.Value.IsDown() && paused)
            {
                Audio.soundtrackAudioSource.UnPause();
                soundtrackTimer = Scheduler.Schedule(pausedTime, new Action(PlaySoundtrack));
                paused = false;
            }
            if (Plugin.RestartTrack.Value.IsDown())
            {
                Audio.soundtrackAudioSource.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                int target;
                if (active >= 0)
                {
                    target = active;
                }
                else
                {
                    int cursor = NormalizeTrackCounter(count);
                    target = count > 0 ? (cursor - 1 + count) % count : 0;
                }
                pendingIndex = count > 0 ? target : -1;
                currentIndex = pendingIndex;
                trackCounter = count > 1 && pendingIndex >= 0 ? (pendingIndex + 1) % count : 0;
                CancelTimer();
                paused = false;
                pausedTime = 0f;
                nextPlayAttemptTime = 0f;
                PlaySoundtrack();
            }
            if (Plugin.PreviousTrack.Value.IsDown())
            {
                Audio.soundtrackAudioSource.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                int target;
                if (active >= 0)
                {
                    target = (active - 1 + count) % count;
                }
                else
                {
                    int cursor = NormalizeTrackCounter(count);
                    int wrapped = cursor - 2;
                    if (count > 0)
                    {
                        wrapped = wrapped % count;
                        if (wrapped < 0)
                        {
                            wrapped += count;
                        }
                    }
                    target = count > 0 ? wrapped : 0;
                }
                pendingIndex = count > 0 ? target : -1;
                currentIndex = pendingIndex;
                trackCounter = count > 1 && pendingIndex >= 0 ? (pendingIndex + 1) % count : 0;
                CancelTimer();
                paused = false;
                pausedTime = 0f;
                nextPlayAttemptTime = 0f;
                PlaySoundtrack();
            }
            if (Plugin.SkipTrack.Value.IsDown())
            {
                Audio.soundtrackAudioSource.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                int target;
                if (active >= 0)
                {
                    target = count > 1 ? (active + 1) % count : 0;
                }
                else
                {
                    target = NormalizeTrackCounter(count);
                }
                pendingIndex = count > 0 ? target : -1;
                currentIndex = pendingIndex;
                trackCounter = count > 1 && pendingIndex >= 0 ? (pendingIndex + 1) % count : 0;
                CancelTimer();
                paused = false;
                pausedTime = 0f;
                nextPlayAttemptTime = 0f;
                PlaySoundtrack();
            }
        }
    }

    // Jukebox controls and track-end scheduling for the dedicated hideout playlist channel.
    // Parked represents a playlist paused by leaving the hideout: the clip list, cursor and
    // AudioSource are kept, and ResumeIfParked continues from the pause point on the next visit.
    public static class HideoutMusicJukebox
    {
        internal static bool hideoutCalled = false;
        internal static readonly LazyClipPlaylist Playlist = new LazyClipPlaylist("藏身处歌单");
        private static int trackCounter = 0;
        internal static Scheduler.ScheduledTimer hideoutTimer;
        // Pause state set by the user pressing the pause key while the hideout playlist is playing.
        internal static bool UserPaused = false;
        internal static float UserPausedRemaining = 0f;
        // Parked state set by ParkHideoutPlaylist on hideout exit and consumed by ResumeIfParked.
        internal static bool Parked = false;
        internal static float ParkedRemaining = 0f;
        // Real-time playback state: currentIndex is the active track being played, user-paused,
        // parked, loading or pending reset recovery; pendingPlayIndex marks the loading/awaited
        // target; trackCounter is the next-track candidate cursor.
        internal static int currentIndex = -1;
        internal static int pendingPlayIndex = -1;
        internal static bool activePlaying = false;
        internal static bool pausedPositionLost = false;
        internal static bool parkedPositionLost = false;
        private static float nextPlayAttemptTime = 0f;
        // Shared per-channel retry state: at most 3 automatic retries, 5 seconds apart.
        private static readonly AllFailedRetryTracker retryTracker = new AllFailedRetryTracker();

        internal static void CancelTimer()
        {
            if (hideoutTimer != null)
            {
                Scheduler.Cancel(hideoutTimer);
                hideoutTimer = null;
            }
        }

        // Returns -1 when the playlist is empty or the index is negative; otherwise clamps to the
        // last valid track index.
        internal static int ClampIndex(int index, int count)
        {
            if (count <= 0 || index < 0)
            {
                return -1;
            }
            return index < count ? index : count - 1;
        }

        // Normalizes the next-track cursor into [0, Count - 1] (0 for an empty playlist).
        private static int NormalizeTrackCounter(int count)
        {
            if (count <= 0)
            {
                return 0;
            }
            int value = trackCounter % count;
            return value < 0 ? value + count : value;
        }

        // 当前活动目标索引：加载/待播目标优先，其次是正在播放/暂停/停靠的曲目索引。
        private static int ActiveTrackIndex(int count)
        {
            if (count <= 0)
            {
                return -1;
            }
            if (pendingPlayIndex >= 0 && pendingPlayIndex < count)
            {
                return pendingPlayIndex;
            }
            if (currentIndex >= 0 && currentIndex < count)
            {
                return currentIndex;
            }
            return -1;
        }

        // Starts playing the loaded clip from the beginning (no seek/position restore), marks the
        // index as current and schedules the full-length track-end timer. A PrepareForPlay failure
        // marks the track failed and retries the next selection after 2 seconds.
        private static void PlayLoadedClip(int index, AudioClip clip)
        {
            AudioSource source = Audio.hideoutAudioSource;
            if (source == null)
            {
                return;
            }
            source.clip = clip;
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                Playlist.ClearPrewarmFlag(index);
                Plugin.LogWarning("藏身处音乐流式播放启动失败，跳过: " + Playlist.GetName(index));
                Playlist.MarkFailed(index);
                int count = Playlist.Count;
                nextPlayAttemptTime = Time.unscaledTime + 2f;
                trackCounter = count > 0 ? (index + 1) % count : 0;
                pendingPlayIndex = -1;
                currentIndex = -1;
                activePlaying = false;
                hideoutTimer = Scheduler.Schedule(2f, new Action(PlayHideoutMusic));
                return;
            }
            Playlist.ClearPrewarmFlag(index);
            nextPlayAttemptTime = 0f;
            source.Play();
            int playCount = Playlist.Count;
            if (index >= 0 && index < playCount)
            {
                currentIndex = index;
                trackCounter = (index + 1) % playCount;
            }
            pendingPlayIndex = -1;
            activePlaying = true;
            pausedPositionLost = false;
            parkedPositionLost = false;
            retryTracker.NotifyPlaybackStarted();
            Plugin.LogInfo("Playing (hideout) " + Playlist.GetName(index));
            int next = playCount > 1 ? Playlist.FindNextPlayable((index + 1) % playCount) : index;
            Playlist.SetWindow(index, next);
            if (next >= 0 && next != index)
            {
                Playlist.GetOrStartLoad(next, prewarm: true);
            }
            hideoutTimer = Scheduler.Schedule(clip.length, new Action(PlayHideoutMusic));
        }

        public static void PlayHideoutMusic()
        {
            if (Time.unscaledTime < nextPlayAttemptTime)
            {
                return;
            }
            if (!hideoutCalled || Audio.hideoutAudioSource == null || Audio.hideoutAudioSource.isPlaying || UserPaused || Parked
                || Playlist.Count == 0 || !Plugin.HasFinishedLoadingHideoutAudio)
            {
                return;
            }
            // Between tracks or while the next track is still loading nothing is playing.
            activePlaying = false;
            int count = Playlist.Count;
            if (pendingPlayIndex >= 0)
            {
                int pending = pendingPlayIndex;
                if (pending < count && !Playlist.IsFailed(pending))
                {
                    currentIndex = pending;
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                    int next = count > 1 ? Playlist.FindNextPlayable(trackCounter) : pending;
                    Playlist.SetWindow(pending, next);
                    AudioClip clip = Playlist.GetOrStartLoad(pending, prewarm: true);
                    if (next >= 0 && next != pending)
                    {
                        Playlist.GetOrStartLoad(next, prewarm: true);
                    }
                    if (clip == null)
                    {
                        return;
                    }
                    PlayLoadedClip(pending, clip);
                    return;
                }
                // Drop an out-of-range or failed pending target. A failed in-range target advances
                // past it so a later retry does not resurrect the old track; an out-of-range pending
                // keeps the existing normalized cursor instead of wrapping to 0.
                pendingPlayIndex = -1;
                currentIndex = -1;
                if (pending < count)
                {
                    Playlist.MarkFailed(pending);
                    trackCounter = count > 1 ? (pending + 1) % count : 0;
                }
                else
                {
                    trackCounter = NormalizeTrackCounter(count);
                }
            }
            trackCounter = NormalizeTrackCounter(count);
            int index = Playlist.FindNextPlayable(trackCounter);
            if (index < 0)
            {
                pendingPlayIndex = -1;
                currentIndex = -1;
                HandleAllFailed();
                return;
            }
            pendingPlayIndex = index;
            currentIndex = index;
            trackCounter = count > 1 ? (index + 1) % count : 0;
            int nextIndex = count > 1 ? Playlist.FindNextPlayable(trackCounter) : index;
            Playlist.SetWindow(index, nextIndex);
            AudioClip loadedClip = Playlist.GetOrStartLoad(index, prewarm: true);
            if (nextIndex >= 0 && nextIndex != index)
            {
                Playlist.GetOrStartLoad(nextIndex, prewarm: true);
            }
            if (loadedClip == null)
            {
                // Still loading lazily; UpdateHideoutMusic calls this every frame until ready.
                return;
            }
            PlayLoadedClip(index, loadedClip);
        }

        // Clears every pause/park/pending marker before a manual restart/previous/skip.
        private static void ResetManualControlState()
        {
            pendingPlayIndex = -1;
            UserPaused = false;
            UserPausedRemaining = 0f;
            Parked = false;
            ParkedRemaining = 0f;
            pausedPositionLost = false;
            parkedPositionLost = false;
            activePlaying = false;
            nextPlayAttemptTime = 0f;
        }

        // Handles the "Jukebox" controls of the hideout playlist: pause/resume, restart, previous, skip.
        public static void HideoutControls()
        {
            AudioSource source = Audio.hideoutAudioSource;
            if (source == null)
            {
                return;
            }
            if (Plugin.PauseTrack.Value.IsDown() && source.isPlaying)
            {
                source.Pause();
                CancelTimer();
                UserPausedRemaining = source.clip.length - source.time;
                UserPaused = true;
                activePlaying = false;
                pausedPositionLost = false;
            }
            else if (Plugin.PauseTrack.Value.IsDown() && UserPaused)
            {
                int count = Playlist.Count;
                bool reloadNeeded = pausedPositionLost || pendingPlayIndex >= 0 || !Plugin.IsClipUsable(source.clip);
                if (reloadNeeded)
                {
                    // The pause position is no longer valid: reload the current track and play from 0.
                    UserPaused = false;
                    UserPausedRemaining = 0f;
                    pausedPositionLost = false;
                    int reloadIndex = ClampIndex(currentIndex, count);
                    pendingPlayIndex = reloadIndex;
                    currentIndex = reloadIndex;
                    if (reloadIndex >= 0)
                    {
                        trackCounter = count > 1 ? (reloadIndex + 1) % count : 0;
                    }
                    source.Stop();
                    source.clip = null;
                    CancelTimer();
                    activePlaying = false;
                    Plugin.LogInfo("藏身处歌单暂停位置已失效，取消暂停后从曲首重新加载当前曲目");
                }
                else
                {
                    source.UnPause();
                    hideoutTimer = Scheduler.Schedule(UserPausedRemaining, new Action(PlayHideoutMusic));
                    UserPaused = false;
                    UserPausedRemaining = 0f;
                    activePlaying = true;
                }
            }
            if (Plugin.RestartTrack.Value.IsDown())
            {
                source.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                ResetManualControlState();
                CancelTimer();
                int target;
                if (active >= 0)
                {
                    target = active;
                }
                else
                {
                    int cursor = NormalizeTrackCounter(count);
                    target = count > 0 ? (cursor - 1 + count) % count : 0;
                }
                if (count > 0)
                {
                    pendingPlayIndex = target;
                    currentIndex = target;
                    trackCounter = count > 1 ? (target + 1) % count : 0;
                }
                PlayHideoutMusic();
            }
            if (Plugin.PreviousTrack.Value.IsDown())
            {
                source.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                ResetManualControlState();
                CancelTimer();
                int target;
                if (active >= 0)
                {
                    target = (active - 1 + count) % count;
                }
                else
                {
                    int cursor = NormalizeTrackCounter(count);
                    int wrapped = cursor - 2;
                    if (count > 0)
                    {
                        wrapped = wrapped % count;
                        if (wrapped < 0)
                        {
                            wrapped += count;
                        }
                    }
                    target = count > 0 ? wrapped : 0;
                }
                if (count > 0)
                {
                    pendingPlayIndex = target;
                    currentIndex = target;
                    trackCounter = count > 1 ? (target + 1) % count : 0;
                }
                PlayHideoutMusic();
            }
            if (Plugin.SkipTrack.Value.IsDown())
            {
                source.Stop();
                int count = Playlist.Count;
                int active = ActiveTrackIndex(count);
                ResetManualControlState();
                CancelTimer();
                if (count > 0)
                {
                    int target = active >= 0
                        ? (active + 1) % count
                        : NormalizeTrackCounter(count);
                    pendingPlayIndex = target;
                    currentIndex = target;
                    trackCounter = count > 1 ? (target + 1) % count : 0;
                }
                PlayHideoutMusic();
            }
        }

        // Resumes the parked hideout playlist on re-entry; no-op when nothing is parked.
        // A parked position invalidated by an audio reset (or an unusable clip) reloads the
        // current track lazily and plays it from the beginning instead of the parked remaining time.
        internal static void ResumeIfParked()
        {
            if (!Parked || Audio.hideoutAudioSource == null)
            {
                return;
            }
            AudioSource source = Audio.hideoutAudioSource;
            int count = Playlist.Count;
            bool reloadNeeded = parkedPositionLost || pendingPlayIndex >= 0 || !Plugin.IsClipUsable(source.clip);
            if (reloadNeeded)
            {
                CancelTimer();
                source.Stop();
                source.clip = null;
                activePlaying = false;
                Parked = false;
                ParkedRemaining = 0f;
                parkedPositionLost = false;
                int reloadIndex = ClampIndex(currentIndex, count);
                pendingPlayIndex = reloadIndex;
                currentIndex = reloadIndex;
                if (reloadIndex >= 0)
                {
                    trackCounter = count > 1 ? (reloadIndex + 1) % count : 0;
                }
                Plugin.LogInfo("藏身处歌单停靠位置已失效，重新加载当前曲目并从曲首播放");
                return;
            }
            source.UnPause();
            // Cancel any timer left over from a track restart inside the hideout before re-arming.
            CancelTimer();
            hideoutTimer = Scheduler.Schedule(ParkedRemaining, new Action(PlayHideoutMusic));
            Plugin.LogInfo("藏身处歌单从停靠处恢复（剩余 " + ParkedRemaining.ToString("F0") + "s）");
            Parked = false;
            ParkedRemaining = 0f;
            parkedPositionLost = false;
            activePlaying = true;
        }

        // Clears the user pause state when parking (its position is absorbed into ParkedRemaining).
        // Keeps pending/current index and parked position state.
        internal static void ClearUserPauseState()
        {
            UserPaused = false;
            UserPausedRemaining = 0f;
            pausedPositionLost = false;
        }

        // Clears pause/park state, pending/current index and the track cursor (used when the hideout
        // playlist is discarded or rebuilt). Does not touch the retry tracker.
        internal static void ResetPauseState()
        {
            UserPaused = false;
            UserPausedRemaining = 0f;
            Parked = false;
            ParkedRemaining = 0f;
            pausedPositionLost = false;
            parkedPositionLost = false;
            activePlaying = false;
            currentIndex = -1;
            pendingPlayIndex = -1;
            nextPlayAttemptTime = 0f;
            trackCounter = 0;
        }

        // Called when a new hideout playlist is generated normally; cancels pending retry waits
        // while keeping the retry budget.
        internal static void BeginNewPlaylistGeneration()
        {
            retryTracker.BeginNewGeneration();
        }

        // Handles the all-failed state of the hideout playlist. RetryNow clears the failed
        // markers synchronously; WaitStarted/ExhaustedNow only log; None is silent.
        private static void HandleAllFailed()
        {
            RetryAction action = retryTracker.OnAllFailed(Time.unscaledTime);
            if (action == RetryAction.WaitStarted)
            {
                Plugin.LogWarning("藏身处歌单所有曲目均无法加载，5 秒后重试（第 "
                    + (retryTracker.RetriesUsed + 1) + "/" + AllFailedRetryTracker.MaxRetries + " 次）");
            }
            else if (action == RetryAction.RetryNow)
            {
                Plugin.LogWarning("藏身处歌单所有曲目均无法加载，开始第 "
                    + retryTracker.RetriesUsed + "/" + AllFailedRetryTracker.MaxRetries + " 次重试");
                Playlist.ClearFailed();
            }
            else if (action == RetryAction.ExhaustedNow)
            {
                Plugin.LogWarning("藏身处歌单所有曲目均无法加载，已重试 3 次，本次游戏期间不再重试");
            }
        }

        // Drops all loaded clips and preserves the current index, cursor, pause/park state and
        // retry budget; when the retry budget is exhausted failed markers are kept so no automatic
        // retry loop restarts. Playback resumes lazily from the beginning of the preserved track.
        private static void RecoverPlaybackState()
        {
            int count = Playlist.Count;
            AudioSource source = Audio.hideoutAudioSource;
            int idx = ClampIndex(currentIndex, count);
            bool pendingRestore = idx >= 0 && pendingPlayIndex == idx;
            bool wasPlaying = idx >= 0 && !UserPaused && !Parked
                && (activePlaying || pendingRestore
                    || (source != null && source.isPlaying && Plugin.IsClipUsable(source.clip)));
            bool restoreIndex = idx >= 0 && (Parked || UserPaused || pendingRestore || wasPlaying);
            if (source != null)
            {
                CancelTimer();
                source.Stop();
                source.clip = null;
            }
            nextPlayAttemptTime = 0f;
            bool exhausted = retryTracker.IsExhausted;
            Playlist.DropLoadedClips(preserveFailures: exhausted);
            retryTracker.BeginNewGeneration();

            currentIndex = idx;
            if (restoreIndex)
            {
                trackCounter = (idx + 1) % count;
            }
            else
            {
                trackCounter = NormalizeTrackCounter(count);
            }

            activePlaying = false;
            if (Parked)
            {
                Parked = true;
                ParkedRemaining = 0f;
                parkedPositionLost = true;
                pendingPlayIndex = idx;
            }
            else if (UserPaused)
            {
                UserPaused = true;
                UserPausedRemaining = 0f;
                pausedPositionLost = true;
                pendingPlayIndex = idx;
            }
            else if (wasPlaying && idx >= 0)
            {
                pendingPlayIndex = idx;
            }
            else
            {
                if (idx < 0 || pendingPlayIndex != idx)
                {
                    pendingPlayIndex = -1;
                }
            }
        }

        // Main thread: audio system reset handler for the dedicated hideout playlist. Only the
        // loaded clips are dropped; current index, cursor and pause/park flags are preserved and
        // playback restarts from 0:00 of the preserved track. Works in raid as well because a
        // parked hideout playlist can be invalidated there.
        internal static void HandleAudioSystemReset()
        {
            try
            {
                if (!MusicPlayerBehaviour.HasStartedLoadingHideoutAudio || Playlist.Count == 0)
                {
                    return;
                }
                int count = Playlist.Count;
                int idx = ClampIndex(currentIndex, count);
                bool pendingRestore = idx >= 0 && pendingPlayIndex == idx;
                AudioSource source = Audio.hideoutAudioSource;
                bool wasPlaying = idx >= 0 && !UserPaused && !Parked
                    && (activePlaying || pendingRestore
                        || (source != null && source.isPlaying && Plugin.IsClipUsable(source.clip)));
                bool restoreIndex = idx >= 0 && (Parked || UserPaused || pendingRestore || wasPlaying);
                RecoverPlaybackState();
                string summary = "音频系统重置：已清理藏身处歌单缓存（" + count + " 首，保留游标"
                    + (restoreIndex ? "，当前曲目索引=" + idx : "") + "）";
                if (Parked)
                {
                    summary += "，停靠状态保留（下次进入从曲首恢复）";
                }
                else if (UserPaused)
                {
                    summary += "，用户暂停保留（取消暂停后从曲首恢复）";
                }
                else if (wasPlaying && idx >= 0)
                {
                    summary += "，将从曲首重新播放当前曲目";
                }
                Plugin.LogInfo(summary);
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogError("处理藏身处音频系统重置时出错: " + e);
            }
        }

        // Main thread: generic recovery when a loaded hideout clip became unusable without an
        // audio reset event. If the current playing clip is still usable, only invalid cached
        // clips are retired. Otherwise the current index, cursor and pause/park state are kept
        // and the current track is reloaded to play from 0:00.
        internal static void RecoverInvalidClips()
        {
            try
            {
                if (!MusicPlayerBehaviour.HasStartedLoadingHideoutAudio || Playlist.Count == 0)
                {
                    return;
                }
                AudioSource source = Audio.hideoutAudioSource;
                if (source != null && source.clip != null && Plugin.IsClipUsable(source.clip))
                {
                    Playlist.DropUnusableClips();
                    return;
                }
                if (source == null || source.clip == null)
                {
                    bool playbackContext = UserPaused || Parked || pendingPlayIndex >= 0 || activePlaying;
                    if (!playbackContext)
                    {
                        Playlist.DropUnusableClips();
                        return;
                    }
                }
                Plugin.LogWarning("藏身处歌单当前曲目音频数据已失效，保留索引重新加载当前曲目");
                RecoverPlaybackState();
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogError("处理藏身处歌单失效恢复时出错: " + e);
            }
        }
    }
}
