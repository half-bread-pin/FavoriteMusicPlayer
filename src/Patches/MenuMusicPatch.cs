using Comfort.Common;
using SPTushonka.Reflection.Patching;
using EFT.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEngine;
using HarmonyLib;

namespace FavoriteMusicPlayer.Patches
{
    // 接管 GUISounds.PlayNextMenuTrack：用模组的曲目队列替换游戏的菜单音乐播放链，
    // 未配置自定义主菜单音乐时优先使用 _activeTracks（已含 base/overlay 合成），
    // 为空时回退 _baseTracks，并打乱播放顺序。
    public class MenuMusicPatch : ModulePatch
    {
        internal static int trackCounter;
        internal static List<string> menuTrackList = new List<string>();
        internal static List<AudioClip> trackArray = new List<AudioClip>();
        private static List<string> trackNamesArray = new List<string>();
        internal static bool HasReloadedAudio = false;

        // Each reload gets a new generation; results from an older generation are discarded so
        // stale decoding tasks cannot overwrite a newer menu playlist.
        private static int loadGeneration = 0;
        private static CancellationTokenSource loadCts;
        // Set when a selected track clip became unusable and the playlist must be rebuilt.
        private static bool recoveryPending = false;
        // Cooldown after a failed or empty reload; avoids retrying every frame while the
        // playlist has no playable clips.
        private static float nextReloadAllowedTime = 0f;

        // Original game mixer group of the menu music source; captured once so that vanilla
        // menu music (no custom playlist configured / fallback) keeps the game's own routing.
        private static UnityEngine.Audio.AudioMixerGroup originalMenuMixerGroup;
        private static bool hasOriginalMenuMixerGroup = false;

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(GUISounds), "PlayNextMenuTrack");
            if (method == null)
            {
                Plugin.LogSource.LogError("MenuMusicPatch: 找不到 GUISounds.PlayNextMenuTrack，主菜单音乐补丁未生效");
            }
            return method;
        }

        internal static void CancelLoading()
        {
            loadGeneration++;
            CancellationTokenSource cts = loadCts;
            loadCts = null;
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

        // Marks the playlist stale and starts one reload. No-op when no custom tracks are
        // configured (vanilla fallback only) or a reload is already in progress.
        internal static void MarkPlaylistStaleForRecovery()
        {
            if (Plugin.IsNullOrEmpty(menuTrackList) || loadCts != null)
            {
                return;
            }
            recoveryPending = true;
            HasReloadedAudio = false;
            LoadAudioClips();
        }

        private static void MarkReloadCooldown()
        {
            if (!Plugin.IsNullOrEmpty(menuTrackList))
            {
                nextReloadAllowedTime = Time.unscaledTime + 5f;
            }
        }

        // 按 CustomMenuMusicLength 随机装载自定义主菜单曲目到 trackArray。
        // menuTrackList 为空时直接返回，保留 trackArray 中已有的歌单（原版回退用）。
        internal static async void LoadAudioClips()
        {
            CancelLoading();
            int generation = loadGeneration;
            if (menuTrackList == null || menuTrackList.Count == 0)
            {
                HasReloadedAudio = true;
                return;
            }
            CancellationTokenSource cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            loadCts = cts;
            List<AudioClip> loadedClips = null;
            List<string> loadedNames = null;
            try
            {
                HasReloadedAudio = true;
                float totalLength = 0f;
                float targetLength = Plugin.CustomMenuMusicLength.Value * 60f;
                List<string> tracksToPlay = new List<string>(menuTrackList);
                loadedClips = new List<AudioClip>();
                loadedNames = new List<string>();
                do
                {
                    if (generation != loadGeneration || token.IsCancellationRequested)
                    {
                        MarkReloadCooldown();
                        DestroyLoaded(loadedClips, loadedNames);
                        return;
                    }
                    int nextRandom = Plugin.rand.Next(tracksToPlay.Count);
                    string track = tracksToPlay[nextRandom];
                    string trackName = Path.GetFileName(track);
                    AudioClip unityAudioClip = await Plugin.AsyncRequestAudioClip(track, token);
                    if (generation != loadGeneration || token.IsCancellationRequested)
                    {
                        if (unityAudioClip != null)
                        {
                            UnityEngine.Object.Destroy(unityAudioClip);
                        }
                        MarkReloadCooldown();
                        DestroyLoaded(loadedClips, loadedNames);
                        return;
                    }
                    if (unityAudioClip == null || !Plugin.IsClipUsable(unityAudioClip))
                    {
                        if (unityAudioClip != null)
                        {
                            UnityEngine.Object.Destroy(unityAudioClip);
                        }
                        tracksToPlay.Remove(track);
                        continue;
                    }
                    loadedClips.Add(unityAudioClip);
                    loadedNames.Add(trackName);
                    tracksToPlay.Remove(track);
                    totalLength += unityAudioClip.length;
                    Plugin.LogSource.LogInfo(trackName + " has been loaded and added to playlist");
                } while ((totalLength < targetLength) && (tracksToPlay.Count > 0));
                if (generation != loadGeneration || token.IsCancellationRequested)
                {
                    MarkReloadCooldown();
                    DestroyLoaded(loadedClips, loadedNames);
                    return;
                }
                Plugin.RetireAndClearAudioClips(trackArray);
                trackArray.AddRange(loadedClips);
                trackNamesArray.Clear();
                trackNamesArray.AddRange(loadedNames);
                loadedClips = null;
                loadedNames = null;
                if (trackArray.Count == 0)
                {
                    MarkReloadCooldown();
                }
                else
                {
                    nextReloadAllowedTime = 0f;
                }
            }
            catch (Exception e)
            {
                MarkReloadCooldown();
                Plugin.LogSource.LogError("MenuMusicPatch: 加载主菜单音乐失败 " + e);
                DestroyLoaded(loadedClips, loadedNames);
            }
            finally
            {
                if (ReferenceEquals(loadCts, cts))
                {
                    loadCts = null;
                }
                cts.Dispose();
            }
            // Called after loadCts is cleared so the recovery check sees the reload as finished
            // and can start another recovery reload immediately if a new clip is already invalid.
            TickMenuMusicRecovery();
        }

        // Returns true when the given clip is one of the current custom playlist clips.
        private static bool IsPlaylistClip(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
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

        // Keeps the custom menu playlist in control of the game's menu music channel while the
        // game reports background music as active (BackgroundMusicActive is false in raid,
        // hideout, results and full-screen screens). Handles:
        // - switching back to the custom playlist after a recovery reload finishes;
        // - starting the playlist when the channel is silent (e.g. the game never triggered
        //   PlayNextMenuTrack after its menu clip was cleared);
        // - replacing a non-playlist (vanilla) track once custom clips are ready;
        // - reloading when the playlist is empty or its selected clip is unusable.
        internal static void TickMenuMusicRecovery()
        {
            if (loadCts != null || Plugin.InRaid || Plugin.InHideout)
            {
                return;
            }
            if (Plugin.IsNullOrEmpty(menuTrackList))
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
            int index = (trackArray.Count == 1 || trackCounter < 0 || trackCounter >= trackArray.Count) ? 0 : trackCounter;
            if (trackArray.Count == 0 || !Plugin.IsClipUsable(trackArray[index]))
            {
                if (Time.unscaledTime >= nextReloadAllowedTime)
                {
                    if (trackArray.Count > 0)
                    {
                        Plugin.LogSource.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
                    }
                    MarkPlaylistStaleForRecovery();
                    if (loadCts != null)
                    {
                        guiSounds.StopMenuBackgroundMusic();
                        MenuMusicJukebox.CancelTimer();
                    }
                }
                return;
            }
            if (source.isPlaying && IsPlaylistClip(source.clip))
            {
                recoveryPending = false;
                float targetVolume = Plugin.GetMenuMusicTargetVolume();
                if (Mathf.Abs(source.volume - targetVolume) > 0.001f)
                {
                    DG.Tweening.DOTween.Kill(source);
                    source.volume = targetVolume;
                }
                return;
            }
            if (source.isPlaying && !recoveryPending)
            {
                // A non-playlist (vanilla) track is playing while background music is active;
                // switch to the custom playlist now that usable clips are available.
                Plugin.LogSource.LogInfo("主菜单正在播放非自定义曲目，切换为自定义主菜单音乐");
                Plugin.PlayMenuMusic();
                return;
            }
            if (recoveryPending)
            {
                recoveryPending = false;
                Plugin.LogSource.LogInfo("主菜单歌单已重新加载，切回自定义主菜单音乐");
                Plugin.PlayMenuMusic();
                return;
            }
            if (!source.isPlaying)
            {
                Plugin.LogSource.LogInfo("主菜单音乐声道未播放，开始播放自定义主菜单音乐");
                Plugin.PlayMenuMusic();
            }
        }

        private static void DestroyLoaded(List<AudioClip> clips, List<string> names)
        {
            Plugin.DestroyAudioClips(clips);
            if (names != null)
            {
                names.Clear();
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

        // 交还游戏原始混音组与基准音量（仅用于未配置自定义歌单或回退到原版菜单音乐时）。
        private static void HandBackMenuChannelToGame(AudioSource source)
        {
            if (source == null || !hasOriginalMenuMixerGroup)
            {
                return;
            }
            if (source.outputAudioMixerGroup == originalMenuMixerGroup)
            {
                return;
            }
            source.outputAudioMixerGroup = originalMenuMixerGroup;
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds != null && guiSounds.BackgroundMusicActive)
            {
                source.volume = 1f;
            }
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, ref bool __result)
        {
            try
            {
                Audio.menuMusicAudioSource = __instance._backgroundMusicAudioSource;
                CaptureMenuMixerGroup(Audio.menuMusicAudioSource);

                if (menuTrackList == null || menuTrackList.Count == 0)
                {
                    if (trackArray.Count == 0)
                    {
                        // 未配置自定义主菜单音乐：读取游戏当前活跃歌单（_activeTracks，已含 5.0 的
                        // base/overlay 合成结果）的曲目；若活跃列表为空则回退 _baseTracks。
                        // 洗牌后放入 trackArray，使点唱机控制同样覆盖默认菜单音乐。
                        MenuMusicPlaylist playlist = __instance._menuPlaylist;
                        List<AudioClip> fallbackClips = new List<AudioClip>();
                        if (playlist != null)
                        {
                            Il2CppSystem.Collections.Generic.List<AudioClip> activeTracks = playlist._activeTracks;
                            if (activeTracks != null && activeTracks.Count > 0)
                            {
                                for (int i = 0; i < activeTracks.Count; i++)
                                {
                                    AudioClip clip = activeTracks[i];
                                    if (clip != null)
                                    {
                                        fallbackClips.Add(clip);
                                    }
                                }
                            }
                            if (fallbackClips.Count == 0)
                            {
                                Il2CppReferenceArray<AudioClip> baseTracks = playlist._baseTracks;
                                if (baseTracks != null)
                                {
                                    for (int i = 0; i < baseTracks.Length; i++)
                                    {
                                        AudioClip clip = baseTracks[i];
                                        if (clip != null)
                                        {
                                            fallbackClips.Add(clip);
                                        }
                                    }
                                }
                            }
                        }
                        if (fallbackClips.Count == 0)
                        {
                            return true;
                        }
                        for (int i = fallbackClips.Count - 1; i > 0; i--)
                        {
                            int j = Plugin.rand.Next(i + 1);
                            AudioClip swap = fallbackClips[i];
                            fallbackClips[i] = fallbackClips[j];
                            fallbackClips[j] = swap;
                        }
                        trackArray.Clear();
                        trackNamesArray.Clear();
                        foreach (AudioClip clip in fallbackClips)
                        {
                            trackArray.Add(clip);
                            trackNamesArray.Add(clip.name);
                        }
                    }
                    return TryPlayNextTrack(__instance, ref __result);
                }

                // 自定义歌单异步加载期间 trackArray 为空：放行原方法播放原版音乐，
                // 加载完成后下一次触发即接管；加载失败/为空时按冷却间隔重试重载。
                if (trackArray.Count == 0)
                {
                    if (loadCts == null && Time.unscaledTime >= nextReloadAllowedTime)
                    {
                        MarkPlaylistStaleForRecovery();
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

        // 从 trackArray 播放下一首并登记播完回调。返回 true 表示放行游戏原方法；
        // 返回 false 表示已由模组播放，并将 __result 置为 true（PlayNextMenuTrack 的返回值
        // 被 PlayMenuAudio 用于决定是否重建菜单环境音）。
        private static bool TryPlayNextTrack(GUISounds sounds, ref bool __result)
        {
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
                // AudioClip data created at runtime can become invalid after a scene switch or
                // audio engine reset. Start one playlist reload; while that reload is running keep
                // the channel silent instead of falling back to vanilla menu music. Vanilla music
                // is only allowed when a reload is impossible or still cooling down after failure.
                if (loadCts == null && !Plugin.IsNullOrEmpty(menuTrackList)
                    && Time.unscaledTime >= nextReloadAllowedTime)
                {
                    Plugin.LogSource.LogWarning("主菜单歌单曲目音频数据已失效，重新加载歌单");
                    MarkPlaylistStaleForRecovery();
                }
                if (loadCts != null)
                {
                    sounds.StopMenuBackgroundMusic();
                    MenuMusicJukebox.CancelTimer();
                    __result = false;
                    return false;
                }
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
            // 自定义主菜单音乐与藏身处/出生等模组声道一样直达输出，不经过游戏 Music 混音组，
            // 避免混音链衰减导致自定义菜单音乐明显偏小；未配置自定义歌单（原版回退）时
            // 必须把声道交还游戏原始混音组，让原版音乐继续受游戏"音乐音量"控制。
            bool bypassMixer = !Plugin.IsNullOrEmpty(menuTrackList);
            string previousGroupName = source.outputAudioMixerGroup != null ? source.outputAudioMixerGroup.name : "none";
            if (bypassMixer)
            {
                CaptureMenuMixerGroup(source);
                source.outputAudioMixerGroup = null;
            }
            else
            {
                HandBackMenuChannelToGame(source);
            }
            source.Play();
            if (bypassMixer)
            {
                Plugin.EnsureMenuMusicAudible(source, "播放曲目");
            }
            // 新曲目开始播放，清除旧曲目的用户暂停状态。
            MenuMusicJukebox.ResetUserPause();
            string trackName = (trackCounter < trackNamesArray.Count) ? trackNamesArray[trackCounter] : clip.name;
            if (bypassMixer)
            {
                float musicVolumeDb = 0f;
                bool hasMusicVolume = false;
                GUISounds guiSounds = Singleton<GUISounds>.Instance;
                if (guiSounds != null && guiSounds.MasterMixer != null)
                {
                    hasMusicVolume = guiSounds.MasterMixer.GetFloat("MusicVolume", out musicVolumeDb);
                }
                Plugin.LogSource.LogInfo("Playing " + trackName + " (volume=" + source.volume.ToString("F2")
                    + ", previousMixerGroup=" + previousGroupName
                    + ", mixerMusicVolume=" + (hasMusicVolume ? musicVolumeDb.ToString("F1") : "n/a") + ")");
            }
            else
            {
                Plugin.LogSource.LogInfo("Playing (vanilla) " + trackName);
            }
            MenuMusicJukebox.menuMusicTimer = Scheduler.Schedule(clip.length, new Action(Plugin.PlayMenuMusic));
            trackCounter++;
            if (trackCounter >= trackArray.Count)
            {
                trackCounter = 0;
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
