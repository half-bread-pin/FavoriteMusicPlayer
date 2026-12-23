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
    // 自定义曲目替换结算音乐并登记时长上限。曲目在 raid 开始时异步预加载，
    // 触发时只使用已就绪的缓存；尚未就绪或加载失败时放行原版音乐，避免主线程同步解码卡顿。
    public class RaidEndMusicPatch : ModulePatch
    {
        internal static List<string> deathMusicList = new List<string>();
        internal static List<string> extractMusicList = new List<string>();
        private static Dictionary<EEndGameSoundType, List<string>> raidEndDictionary;

        // Per-raid preloaded cache: one ready clip per end-game sound type.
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

        // Starts background decoding of one random death and extract track for this raid.
        // A new raid invalidates/replaces the previous cache; cancelled loads destroy partially created clips.
        internal static async void PrepareForRaid(CancellationToken token)
        {
            ResetCache();
            int generation = cacheGeneration;
            if (!Plugin.IsNullOrEmpty(deathMusicList))
            {
                string track = deathMusicList[Plugin.rand.Next(deathMusicList.Count)];
                AudioClip clip = await Plugin.AsyncRequestAudioClip(track, token);
                if (!IsCurrent(generation, token))
                {
                    if (clip != null)
                    {
                        UnityEngine.Object.Destroy(clip);
                    }
                    return;
                }
                if (clip != null && !Plugin.IsClipUsable(clip))
                {
                    UnityEngine.Object.Destroy(clip);
                    clip = null;
                }
                cachedDeathClip = clip;
                cachedDeathTrack = Path.GetFileName(track);
                LogPreloadResult("死亡", cachedDeathTrack, clip);
            }
            if (!Plugin.IsNullOrEmpty(extractMusicList))
            {
                string track = extractMusicList[Plugin.rand.Next(extractMusicList.Count)];
                AudioClip clip = await Plugin.AsyncRequestAudioClip(track, token);
                if (!IsCurrent(generation, token))
                {
                    if (clip != null)
                    {
                        UnityEngine.Object.Destroy(clip);
                    }
                    return;
                }
                if (clip != null && !Plugin.IsClipUsable(clip))
                {
                    UnityEngine.Object.Destroy(clip);
                    clip = null;
                }
                cachedExtractClip = clip;
                cachedExtractTrack = Path.GetFileName(track);
                LogPreloadResult("撤离", cachedExtractTrack, clip);
            }
        }

        private static void LogPreloadResult(string label, string trackName, AudioClip clip)
        {
            if (clip != null)
            {
                Plugin.LogSource.LogInfo("结算音乐预加载完成（" + label + "）: " + trackName);
            }
            else
            {
                Plugin.LogSource.LogWarning("结算音乐预加载失败（" + label + "）: " + trackName + "，触发时将回退原版音乐");
            }
        }

        private static bool IsCurrent(int generation, CancellationToken token)
        {
            return generation == cacheGeneration && !token.IsCancellationRequested;
        }

        internal static void ResetCache()
        {
            cacheGeneration++;
            AudioClip deathClip = cachedDeathClip;
            AudioClip extractClip = cachedExtractClip;
            cachedDeathClip = null;
            cachedExtractClip = null;
            cachedDeathTrack = null;
            cachedExtractTrack = null;
            Plugin.RetireAudioClip(deathClip);
            Plugin.RetireAudioClip(extractClip);
        }

        private static bool TryGetCachedClip(EEndGameSoundType soundType, out AudioClip clip, out string trackName)
        {
            clip = null;
            trackName = null;
            if (soundType == EEndGameSoundType.ArenaLose)
            {
                clip = cachedDeathClip;
                trackName = cachedDeathTrack;
            }
            else if (soundType == EEndGameSoundType.ArenaWin)
            {
                clip = cachedExtractClip;
                trackName = cachedExtractTrack;
            }
            return clip != null && Plugin.IsClipUsable(clip);
        }

        private static void ClearPendingLimit()
        {
            hasPendingLimit = false;
            pendingLimitSource = null;
            pendingLimitClip = null;
            pendingLimitMaxSeconds = 0f;
            pendingLimitClipLength = 0f;
            pendingLimitPlayStartTime = 0f;
        }

        // A new raid really starting clears any pending limit left over from the previous raid
        // (for example when the results screen was skipped on a transit). Raid audio recovery
        // reuses PrepareForRaid and must not discard the death/extract limit pending for this raid.
        internal static void OnNewRaidStarted()
        {
            ClearPendingLimit();
        }

        private static void SetPendingLimit(AudioSource source, float maxSeconds, AudioClip clip, float clipLength, float playStartTime)
        {
            pendingLimitSource = source;
            pendingLimitClip = clip;
            pendingLimitMaxSeconds = maxSeconds;
            pendingLimitClipLength = clipLength;
            pendingLimitPlayStartTime = playStartTime;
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
            float remaining = clipLength - (Time.unscaledTime - playStartTime);
            if (remaining > maxSeconds)
            {
                Plugin.LogSource.LogInfo("结算界面已显示，开始结算音乐时长限制（剩余 " + remaining.ToString("F0") + "s，上限 " + maxSeconds.ToString("F0") + "s）");
                Plugin.ScheduleDuck(source, maxSeconds, clip);
            }
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, EEndGameSoundType soundType)
        {
            // A new end-game sound supersedes any limit still pending from a previous invocation.
            ClearPendingLimit();
            if (raidEndDictionary == null || !raidEndDictionary.TryGetValue(soundType, out List<string> tracks)
                || tracks == null || tracks.Count == 0)
            {
                return true;
            }
            if (!TryGetCachedClip(soundType, out AudioClip clip, out string trackName))
            {
                bool hasCached = soundType == EEndGameSoundType.ArenaLose ? cachedDeathClip != null
                    : soundType == EEndGameSoundType.ArenaWin ? cachedExtractClip != null : false;
                Plugin.LogSource.LogInfo((hasCached ? "结算音乐缓存已失效，回退原版: " : "结算音乐尚未预加载就绪，回退原版: ") + soundType);
                return true;
            }
            bool customStarted = false;
            try
            {
                float clipLength = clip.length;
                if (!__instance.TryPlaySound(clip, out AudioSource source))
                {
                    return true;
                }
                Plugin.TrackSource(source);
                Plugin.RegisterOneShotPlayback(clip, clipLength);
                customStarted = true;
                Plugin.LogSource.LogInfo(trackName + " assigned to " + soundType);
                // Defer the duration limit until the results screen is shown.
                SetPendingLimit(source, Plugin.RaidEndMusicMaxLength.Value, clip, clipLength, Time.unscaledTime);
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("RaidEndMusicPatch: 播放结算音乐失败 " + e);
                // 自定义音乐未开始播放时放行原版；已开始播放则不再叠加原版音乐。
                return !customStarted;
            }
        }
    }
}
