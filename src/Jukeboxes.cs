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

        // Clears all menu jukebox pause state and cancels a pending track timer when the
        // menu/raid session changes; hideout pause state is kept only within a hideout visit.
        internal static void ResetState()
        {
            CancelTimer();
            ResetUserPause();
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

        // Resumes the paused main menu playlist from the pause point and re-arms the track-end timer.
        internal static void ResumeForHideout()
        {
            if (!hideoutPaused || Audio.menuMusicAudioSource == null)
            {
                return;
            }
            if (!Plugin.IsClipUsable(Audio.menuMusicAudioSource.clip))
            {
                // The paused menu clip lost its audio data; drop the stale pause state and let
                // PlayMenuMusic reload the playlist (its next-track path handles invalid clips).
                hideoutPaused = false;
                hideoutPausedRemaining = 0f;
                CancelTimer();
                Audio.menuMusicAudioSource.Stop();
                Plugin.LogSource.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
                Plugin.PlayMenuMusic();
                return;
            }
            Audio.menuMusicAudioSource.UnPause();
            Plugin.EnsureMenuMusicAudible(Audio.menuMusicAudioSource, "离开藏身处");
            // Cancel any timer left over from a track restart inside the hideout before re-arming.
            CancelTimer();
            menuMusicTimer = Scheduler.Schedule(hideoutPausedRemaining, new Action(Plugin.PlayMenuMusic));
            Plugin.LogSource.LogInfo("主菜单歌单从暂停处继续（剩余 " + hideoutPausedRemaining.ToString("F0") + "s）");
            hideoutPaused = false;
            hideoutPausedRemaining = 0f;
        }

        // Handles the "Jukebox" controls of the main menu: pause/resume, restart, previous, skip.
        public static void MenuMusicControls()
        {
            // Inside the hideout with the hideout playlist source the keys belong to HideoutMusicJukebox.
            if (Plugin.HideoutMusicActive)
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
                        paused = false;
                        pausedTime = 0f;
                        CancelTimer();
                        Audio.menuMusicAudioSource.Stop();
                        Plugin.LogSource.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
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
                    if (MenuMusicPatch.trackCounter != 0)
                    {
                        MenuMusicPatch.trackCounter--;
                    }
                    else
                    {
                        MenuMusicPatch.trackCounter = MenuMusicPatch.trackArray.Count - 1;
                    }
                    CancelTimer();
                    paused = false;
                    hideoutPaused = false;
                    Plugin.PlayMenuMusic();
                }
                if (Plugin.PreviousTrack.Value.IsDown())
                {
                    Audio.menuMusicAudioSource.Stop();
                    MenuMusicPatch.trackCounter -= 2;
                    if (MenuMusicPatch.trackCounter < 0)
                    {
                        MenuMusicPatch.trackCounter = MenuMusicPatch.trackArray.Count + (MenuMusicPatch.trackCounter);
                    }
                    CancelTimer();
                    paused = false;
                    hideoutPaused = false;
                    Plugin.PlayMenuMusic();
                }
                if (Plugin.SkipTrack.Value.IsDown())
                {
                    Audio.menuMusicAudioSource.Stop();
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
        private static int trackCounter = 0;
        internal static Scheduler.ScheduledTimer soundtrackTimer;
        private static bool paused = false;
        private static float pausedTime = 0f;

        internal static void CancelTimer()
        {
            if (soundtrackTimer != null)
            {
                Scheduler.Cancel(soundtrackTimer);
                soundtrackTimer = null;
            }
        }

        // Clears all ambient soundtrack jukebox state for a new raid or after leaving a raid.
        internal static void ResetState()
        {
            CancelTimer();
            paused = false;
            pausedTime = 0f;
            soundtrackCalled = false;
            trackCounter = 0;
            inRaid = false;
        }

        public static void PlaySoundtrack()
        {
            if (!soundtrackCalled || Audio.soundtrackAudioSource.isPlaying || paused || Audio.spawnAudioSource.isPlaying
                || Plugin.IsNullOrEmpty(Plugin.ambientTrackArray) || !Plugin.HasFinishedLoadingAudio)
            {
                return;
            }
            if (Plugin.ambientTrackArray.Count == 1 || trackCounter < 0 || trackCounter >= Plugin.ambientTrackArray.Count)
            {
                trackCounter = 0;
            }
            AudioClip clip = Plugin.ambientTrackArray[trackCounter];
            if (!Plugin.IsClipUsable(clip))
            {
                return;
            }
            Audio.soundtrackAudioSource.clip = clip;
            Audio.soundtrackAudioSource.Play();
            Plugin.LogSource.LogInfo("Playing " + Plugin.ambientTrackNamesArray[trackCounter]);
            trackCounter++;
            soundtrackTimer = Scheduler.Schedule(clip.length, new Action(PlaySoundtrack));
            if (trackCounter >= Plugin.ambientTrackArray.Count)
            {
                trackCounter = 0;
            }
        }

        // Handles the "Jukebox" controls of the ambient soundtrack: pause/resume, restart, previous, skip.
        public static void SoundtrackControls()
        {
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
                if (trackCounter != 0)
                {
                    trackCounter--;
                }
                else
                {
                    trackCounter = Plugin.ambientTrackArray.Count - 1;
                }
                CancelTimer();
                paused = false;
                PlaySoundtrack();
            }
            if (Plugin.PreviousTrack.Value.IsDown())
            {
                Audio.soundtrackAudioSource.Stop();
                trackCounter -= 2;
                if (trackCounter < 0)
                {
                    trackCounter = Plugin.ambientTrackArray.Count + (trackCounter);
                }
                CancelTimer();
                paused = false;
                PlaySoundtrack();
            }
            if (Plugin.SkipTrack.Value.IsDown())
            {
                Audio.soundtrackAudioSource.Stop();
                CancelTimer();
                paused = false;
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
        private static int trackCounter = 0;
        internal static Scheduler.ScheduledTimer hideoutTimer;
        // Pause state set by the user pressing the pause key while the hideout playlist is playing.
        internal static bool UserPaused = false;
        internal static float UserPausedRemaining = 0f;
        // Parked state set by ParkHideoutPlaylist on hideout exit and consumed by ResumeIfParked.
        internal static bool Parked = false;
        internal static float ParkedRemaining = 0f;

        internal static void CancelTimer()
        {
            if (hideoutTimer != null)
            {
                Scheduler.Cancel(hideoutTimer);
                hideoutTimer = null;
            }
        }

        public static void PlayHideoutMusic()
        {
            if (!hideoutCalled || Audio.hideoutAudioSource == null || Audio.hideoutAudioSource.isPlaying || UserPaused || Parked
                || Plugin.IsNullOrEmpty(Plugin.hideoutTrackArray) || !Plugin.HasFinishedLoadingHideoutAudio)
            {
                return;
            }
            if (Plugin.hideoutTrackArray.Count == 1 || trackCounter < 0 || trackCounter >= Plugin.hideoutTrackArray.Count)
            {
                trackCounter = 0;
            }
            AudioClip clip = Plugin.hideoutTrackArray[trackCounter];
            if (!Plugin.IsClipUsable(clip))
            {
                return;
            }
            Audio.hideoutAudioSource.clip = clip;
            Audio.hideoutAudioSource.Play();
            Plugin.LogSource.LogInfo("Playing (hideout) " + Plugin.hideoutTrackNamesArray[trackCounter]);
            trackCounter++;
            hideoutTimer = Scheduler.Schedule(clip.length, new Action(PlayHideoutMusic));
            if (trackCounter >= Plugin.hideoutTrackArray.Count)
            {
                trackCounter = 0;
            }
        }

        // Handles the "Jukebox" controls of the hideout playlist: pause/resume, restart, previous, skip.
        public static void HideoutControls()
        {
            if (Audio.hideoutAudioSource == null)
            {
                return;
            }
            if (Plugin.PauseTrack.Value.IsDown() && Audio.hideoutAudioSource.isPlaying)
            {
                Audio.hideoutAudioSource.Pause();
                CancelTimer();
                UserPausedRemaining = Audio.hideoutAudioSource.clip.length - Audio.hideoutAudioSource.time;
                UserPaused = true;
            }
            else if (Plugin.PauseTrack.Value.IsDown() && UserPaused)
            {
                Audio.hideoutAudioSource.UnPause();
                hideoutTimer = Scheduler.Schedule(UserPausedRemaining, new Action(PlayHideoutMusic));
                UserPaused = false;
            }
            if (Plugin.RestartTrack.Value.IsDown())
            {
                Audio.hideoutAudioSource.Stop();
                if (trackCounter != 0)
                {
                    trackCounter--;
                }
                else
                {
                    trackCounter = Plugin.hideoutTrackArray.Count - 1;
                }
                CancelTimer();
                UserPaused = false;
                Parked = false;
                PlayHideoutMusic();
            }
            if (Plugin.PreviousTrack.Value.IsDown())
            {
                Audio.hideoutAudioSource.Stop();
                trackCounter -= 2;
                if (trackCounter < 0)
                {
                    trackCounter = Plugin.hideoutTrackArray.Count + trackCounter;
                }
                CancelTimer();
                UserPaused = false;
                Parked = false;
                PlayHideoutMusic();
            }
            if (Plugin.SkipTrack.Value.IsDown())
            {
                Audio.hideoutAudioSource.Stop();
                CancelTimer();
                UserPaused = false;
                Parked = false;
                PlayHideoutMusic();
            }
        }

        // Resumes the parked hideout playlist on re-entry; no-op when nothing is parked.
        internal static void ResumeIfParked()
        {
            if (!Parked || Audio.hideoutAudioSource == null)
            {
                return;
            }
            Audio.hideoutAudioSource.UnPause();
            // Cancel any timer left over from a track restart inside the hideout before re-arming.
            CancelTimer();
            hideoutTimer = Scheduler.Schedule(ParkedRemaining, new Action(PlayHideoutMusic));
            Plugin.LogSource.LogInfo("藏身处歌单从停靠处恢复（剩余 " + ParkedRemaining.ToString("F0") + "s）");
            Parked = false;
            ParkedRemaining = 0f;
        }

        // Clears the user pause state when parking (its position is absorbed into ParkedRemaining).
        internal static void ClearUserPauseState()
        {
            UserPaused = false;
            UserPausedRemaining = 0f;
        }

        // Clears pause/park state and the track cursor (used when the hideout playlist length changes).
        internal static void ResetPauseState()
        {
            UserPaused = false;
            UserPausedRemaining = 0f;
            Parked = false;
            ParkedRemaining = 0f;
            trackCounter = 0;
        }
    }
}
