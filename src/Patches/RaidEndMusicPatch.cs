using SPTushonka.Reflection.Patching;
using EFT.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using UnityEngine;
using HarmonyLib;

namespace FavoriteMusicPlayer.Patches
{
    // 拦截 GUISounds.PlayEndGameSound：用 DeathMusic / ExtractMusic 文件夹中的
    // 自定义曲目替换结算音乐并登记时长上限。曲目在 raid 开始时后台探测元数据，
    // 回主线程创建并预热流式 clip 后缓存；触发时复用已预热 clip，只经 PrepareForPlay
    // 与 TryPlaySound 启动，不再重建或重新解码。预热尚未填满时 PrepareForPlay 仍可能
    // 有有限的等待，尚未就绪、缓存失效或启动失败时放行原版音乐。
    public class RaidEndMusicPatch : ModulePatch
    {
        internal static List<string> deathMusicList = new List<string>();
        internal static List<string> extractMusicList = new List<string>();
        private static Dictionary<EEndGameSoundType, List<string>> raidEndDictionary;

        // Per-raid prewarmed cache: one ready streaming clip for a death track and one for an
        // extract track. PrepareForRaid probes in the background, then creates and prewarms the
        // clips on the main thread; a trigger consumes its cached clip and retires it after play.
        private static int cacheGeneration = 0;
        private static AudioClip cachedDeathClip;
        private static AudioClip cachedExtractClip;
        private static string cachedDeathTrack;
        private static string cachedExtractTrack;

        // Pending duration limit for the one-shot end-game music. PlayEndGameSound runs several
        // seconds before the death/extract results screen is shown, so the limit countdown must
        // start when SessionResultExitStatus.Show actually displays the screen.
        private static AudioSource pendingLimitSource;
        private static AudioClip pendingLimitClip;
        private static float pendingLimitMaxSeconds;
        private static float pendingLimitClipLength;
        private static float pendingLimitPlayStartTime;
        private static long pendingLimitPlaybackToken;
        private static bool hasPendingLimit;

        protected override MethodBase GetTargetMethod()
        {
            raidEndDictionary = new Dictionary<EEndGameSoundType, List<string>>
            {
                [EEndGameSoundType.ArenaLose] = deathMusicList,
                [EEndGameSoundType.ArenaWin] = extractMusicList
            };
            var method = AccessTools.Method(typeof(GUISounds), nameof(GUISounds.PlayEndGameSound));
            if (method == null)
            {
                Plugin.LogSource.LogError("RaidEndMusicPatch: 找不到 GUISounds.PlayEndGameSound，死亡/撤离音乐补丁未生效");
            }
            return method;
        }

        // Starts background probing of one random death and extract track for this raid, then
        // creates and prewarms their streaming clips on the main thread (the async continuation
        // resumes on the Unity main thread). A new raid invalidates/replaces the previous cache.
        internal static async void PrepareForRaid(CancellationToken token)
        {
            ResetCache();
            int generation = cacheGeneration;
            if (!Plugin.IsNullOrEmpty(deathMusicList))
            {
                string track = deathMusicList[Plugin.rand.Next(deathMusicList.Count)];
                string trackName = Path.GetFileName(track);
                AudioStreamInfo info = await Plugin.AsyncProbeAudioInfo(track, token);
                if (!IsCurrent(generation, token))
                {
                    return;
                }
                AudioClip clip = info != null ? CreatePrewarmedClip(info) : null;
                if (!IsCurrent(generation, token))
                {
                    DiscardClip(clip);
                    return;
                }
                cachedDeathClip = clip;
                cachedDeathTrack = trackName;
                LogPreloadResult("死亡", trackName, clip);
            }
            if (!Plugin.IsNullOrEmpty(extractMusicList))
            {
                string track = extractMusicList[Plugin.rand.Next(extractMusicList.Count)];
                string trackName = Path.GetFileName(track);
                AudioStreamInfo info = await Plugin.AsyncProbeAudioInfo(track, token);
                if (!IsCurrent(generation, token))
                {
                    return;
                }
                AudioClip clip = info != null ? CreatePrewarmedClip(info) : null;
                if (!IsCurrent(generation, token))
                {
                    DiscardClip(clip);
                    return;
                }
                cachedExtractClip = clip;
                cachedExtractTrack = trackName;
                LogPreloadResult("撤离", trackName, clip);
            }
        }

        // Main thread: creates the streaming clip and starts filling it in the background so a
        // later trigger normally finds it ready. Any failure discards the clip and caches null
        // so the trigger falls back to the vanilla sound.
        private static AudioClip CreatePrewarmedClip(AudioStreamInfo info)
        {
            AudioClip clip = null;
            try
            {
                clip = StreamingAudio.CreateStreamingClip(info.Path, info);
                if (clip == null || !Plugin.IsClipUsable(clip))
                {
                    DiscardClip(clip);
                    return null;
                }
                if (!StreamingAudio.PrewarmClip(clip))
                {
                    DiscardClip(clip);
                    return null;
                }
                return clip;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("RaidEndMusicPatch: 创建或预热结算音乐失败 " + e);
                DiscardClip(clip);
                return null;
            }
        }

        private static void LogPreloadResult(string label, string trackName, AudioClip clip)
        {
            if (clip != null)
            {
                Plugin.LogInfo("结算音乐预加载完成（" + label + "）: " + trackName);
            }
            else
            {
                Plugin.LogWarning("结算音乐预加载失败（" + label + "）: " + trackName + "，触发时将回退原版音乐");
            }
        }

        private static bool IsCurrent(int generation, CancellationToken token)
        {
            return generation == cacheGeneration && !token.IsCancellationRequested;
        }

        // Releases cached clips that were never consumed by a trigger, plus any stale clip from
        // an in-flight preparation. A clip that already started playing was removed from the
        // cache by PlayEndGameSound and is retired through the one-shot path instead.
        internal static void ResetCache()
        {
            cacheGeneration++;
            AudioClip deathClip = cachedDeathClip;
            AudioClip extractClip = cachedExtractClip;
            cachedDeathClip = null;
            cachedExtractClip = null;
            cachedDeathTrack = null;
            cachedExtractTrack = null;
            if (deathClip != null)
            {
                Plugin.RetireAudioClip(deathClip);
            }
            if (extractClip != null)
            {
                Plugin.RetireAudioClip(extractClip);
            }
        }

        // Takes the cached clip out of the cache. Ownership transfers to the caller, which must
        // either start playback and retire it, or discard it on failure.
        private static AudioClip TakeCachedClip(EEndGameSoundType soundType, out string trackName)
        {
            trackName = null;
            AudioClip clip = null;
            if (soundType == EEndGameSoundType.ArenaLose)
            {
                clip = cachedDeathClip;
                trackName = cachedDeathTrack;
                cachedDeathClip = null;
                cachedDeathTrack = null;
            }
            else if (soundType == EEndGameSoundType.ArenaWin)
            {
                clip = cachedExtractClip;
                trackName = cachedExtractTrack;
                cachedExtractClip = null;
                cachedExtractTrack = null;
            }
            return clip;
        }

        private static void DiscardClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            StreamingAudio.ForgetClip(clip);
            try
            {
                UnityEngine.Object.Destroy(clip);
            }
            catch (Exception)
            {
            }
        }

        private static void ClearPendingLimit()
        {
            hasPendingLimit = false;
            pendingLimitSource = null;
            pendingLimitClip = null;
            pendingLimitMaxSeconds = 0f;
            pendingLimitClipLength = 0f;
            pendingLimitPlayStartTime = 0f;
            pendingLimitPlaybackToken = 0;
        }

        // A new raid really starting clears any pending limit left over from the previous raid
        // (for example when the results screen was skipped on a transit). Raid audio recovery
        // reuses PrepareForRaid and must not discard the death/extract limit pending for this raid.
        internal static void OnNewRaidStarted()
        {
            ClearPendingLimit();
        }

        private static void SetPendingLimit(AudioSource source, float maxSeconds, AudioClip clip, float clipLength, float playStartTime, long playbackToken)
        {
            pendingLimitSource = source;
            pendingLimitClip = clip;
            pendingLimitMaxSeconds = maxSeconds;
            pendingLimitClipLength = clipLength;
            pendingLimitPlayStartTime = playStartTime;
            pendingLimitPlaybackToken = playbackToken;
            hasPendingLimit = true;
        }

        // Called when the death/extract results screen is actually displayed. If the custom
        // end-game music is still playing and the remaining length exceeds the configured limit,
        // start the timed duck now so the countdown is measured from the visible results screen.
        internal static void OnResultsScreenShown()
        {
            if (!hasPendingLimit)
            {
                return;
            }
            AudioSource source = pendingLimitSource;
            AudioClip clip = pendingLimitClip;
            float maxSeconds = pendingLimitMaxSeconds;
            float clipLength = pendingLimitClipLength;
            float playStartTime = pendingLimitPlayStartTime;
            long playbackToken = pendingLimitPlaybackToken;
            ClearPendingLimit();
            // The one-shot clip already finished naturally; nothing to limit or stop.
            if (Time.unscaledTime - playStartTime >= clipLength)
            {
                return;
            }
            if (source == null || maxSeconds <= 0f)
            {
                return;
            }
            bool playing;
            try
            {
                playing = source.isPlaying;
            }
            catch (Exception)
            {
                return;
            }
            if (!playing)
            {
                return;
            }
            // 该声道已开始新的单次播放时，不再为旧播放安排限时任务。
            if (playbackToken != 0 && Plugin.GetSourcePlaybackToken(source) != playbackToken)
            {
                return;
            }
            float remaining = clipLength - (Time.unscaledTime - playStartTime);
            if (remaining > maxSeconds)
            {
                Plugin.LogInfo("结算界面已显示，开始结算音乐时长限制（剩余 " + remaining.ToString("F0") + "s，上限 " + maxSeconds.ToString("F0") + "s）");
                Plugin.ScheduleDuck(source, maxSeconds, clip, playbackToken);
            }
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, EEndGameSoundType soundType)
        {
            // A new end-game sound supersedes any limit still pending from a previous invocation.
            ClearPendingLimit();
            bool isDeath = soundType == EEndGameSoundType.ArenaLose;
            bool isExtract = soundType == EEndGameSoundType.ArenaWin;
            if (!isDeath && !isExtract)
            {
                return true;
            }
            if (isDeath && !Plugin.DeathMusicEnabled.Value)
            {
                DiscardClip(TakeCachedClip(soundType, out _));
                return true;
            }
            if (isExtract && !Plugin.ExtractMusicEnabled.Value)
            {
                DiscardClip(TakeCachedClip(soundType, out _));
                return true;
            }
            if (raidEndDictionary == null || !raidEndDictionary.TryGetValue(soundType, out List<string> tracks)
                || tracks == null || tracks.Count == 0)
            {
                DiscardClip(TakeCachedClip(soundType, out _));
                return true;
            }
            AudioClip clip = TakeCachedClip(soundType, out string trackName);
            if (clip == null)
            {
                Plugin.LogInfo("结算音乐尚未预加载就绪，回退原版: " + soundType);
                return true;
            }
            if (!Plugin.IsClipUsable(clip))
            {
                DiscardClip(clip);
                Plugin.LogInfo("结算音乐缓存已失效，回退原版: " + soundType);
                return true;
            }
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                DiscardClip(clip);
                return true;
            }
            float volume = isDeath
                ? Plugin.DeathMusicVolume.Value
                : Plugin.ExtractMusicVolume.Value;
            bool customStarted = false;
            try
            {
                float clipLength = clip.length;
                if (!__instance.TryPlaySound(clip, out AudioSource source, false, false, volume))
                {
                    DiscardClip(clip);
                    return true;
                }
                customStarted = true;
                Plugin.TrackSource(source);
                // Register before retiring so the deferred-retirement path keeps the clip alive
                // until playback ends, then destroys it through ForgetClip + Destroy.
                long playbackToken = Plugin.RegisterOneShotPlayback(clip, source, clipLength);
                Plugin.RetireAudioClip(clip);
                Plugin.LogInfo(trackName + " assigned to " + soundType);
                // Defer the duration limit until the results screen is shown.
                SetPendingLimit(source, isDeath ? Plugin.DeathMusicMaxLength.Value : Plugin.ExtractMusicMaxLength.Value,
                    clip, clipLength, Time.unscaledTime, playbackToken);
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("RaidEndMusicPatch: 播放结算音乐失败 " + e);
                if (!customStarted)
                {
                    DiscardClip(clip);
                }
                // 自定义音乐未开始播放时放行原版；已开始播放则不再叠加原版音乐。
                return !customStarted;
            }
        }
    }
}
