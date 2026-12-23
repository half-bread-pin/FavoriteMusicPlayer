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
    // 拦截 GUISounds.PlayUISound：对应文件夹配置了自定义音效时，
    // 用随机选取的自定义音效替换原版 UI 音效并登记时长上限。
    public class UISoundsPatch : ModulePatch
    {
        internal static List<string>[] uiSounds = new List<string>[8];
        // 与 uiSounds 一一对应的 UISounds 子文件夹名；Plugin 按此数组创建文件夹并填充 uiSounds。
        internal static string[] uiSoundsDir = new string[8]
        {
            "QuestCompleted", "QuestFailed", "QuestFinished", "QuestStarted", "QuestSubtaskComplete", "DeathSting", "ErrorSound", "TradeSound"
        };
        private static Dictionary<EUISoundType, int> UISoundDictionary = new Dictionary<EUISoundType, int>
        {
            [EUISoundType.QuestCompleted] = 0,
            [EUISoundType.QuestFailed] = 1,
            [EUISoundType.QuestFinished] = 2,
            [EUISoundType.QuestStarted] = 3,
            [EUISoundType.QuestSubTrackComplete] = 4,
            [EUISoundType.PlayerIsDead] = 5,
            [EUISoundType.ErrorMessage] = 6,
            [EUISoundType.TradeOperationComplete] = 7
        };
        internal static List<AudioClip>[] uiSoundsClips = new List<AudioClip>[8];

        // Each reload gets a new generation; results from an older generation are discarded so
        // stale decoding tasks cannot overwrite a newer UI playlist.
        private static int loadGeneration = 0;
        private static CancellationTokenSource loadCts;

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(GUISounds), nameof(GUISounds.PlayUISound));
            if (method == null)
            {
                Plugin.LogSource.LogError("UISoundsPatch: 找不到 GUISounds.PlayUISound，UI 音效补丁未生效");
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

        // 预加载 8 个 UISounds 子文件夹中的全部自定义音效，加载完成后原子替换列表并重建时长上限登记。
        internal static async void LoadUIClips()
        {
            CancelLoading();
            int generation = loadGeneration;
            CancellationTokenSource cts = new CancellationTokenSource();
            loadCts = cts;
            CancellationToken token = cts.Token;
            List<AudioClip>[] loaded = null;
            try
            {
                loaded = new List<AudioClip>[uiSoundsDir.Length];
                for (int i = 0; i < loaded.Length; i++)
                {
                    loaded[i] = new List<AudioClip>();
                }
                for (int counter = 0; counter < uiSounds.Length; counter++)
                {
                    List<string> list = uiSounds[counter];
                    if (list == null)
                    {
                        continue;
                    }
                    // 每个文件夹可放任意数量的音效，触发时随机选取一首。
                    foreach (string track in list)
                    {
                        AudioClip clip = await Plugin.AsyncRequestAudioClip(track, token);
                        if (generation != loadGeneration || token.IsCancellationRequested)
                        {
                            if (clip != null)
                            {
                                UnityEngine.Object.Destroy(clip);
                            }
                            foreach (List<AudioClip> loadedList in loaded)
                            {
                                Plugin.DestroyAudioClips(loadedList);
                            }
                            return;
                        }
                        if (clip != null)
                        {
                            if (!Plugin.IsClipUsable(clip))
                            {
                                UnityEngine.Object.Destroy(clip);
                                Plugin.LogSource.LogWarning(Path.GetFileName(track) + " 音频数据已失效，跳过");
                                continue;
                            }
                            loaded[counter].Add(clip);
                            Plugin.LogSource.LogInfo(Path.GetFileName(track) + " assigned to " + uiSoundsDir[counter]);
                        }
                    }
                }
                if (generation != loadGeneration || token.IsCancellationRequested)
                {
                    foreach (List<AudioClip> loadedList in loaded)
                    {
                        Plugin.DestroyAudioClips(loadedList);
                    }
                    return;
                }
                List<AudioClip>[] previous = uiSoundsClips;
                uiSoundsClips = loaded;
                loaded = null;
                Plugin.RebuildLimitedClips();
                if (previous != null)
                {
                    List<AudioClip> retired = new List<AudioClip>();
                    foreach (List<AudioClip> previousList in previous)
                    {
                        if (previousList != null)
                        {
                            retired.AddRange(previousList);
                            previousList.Clear();
                        }
                    }
                    Plugin.RetireAudioClips(retired);
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("UISoundsPatch: 加载 UI 音效失败 " + e);
                if (loaded != null)
                {
                    foreach (List<AudioClip> loadedList in loaded)
                    {
                        Plugin.DestroyAudioClips(loadedList);
                    }
                }
            }
            finally
            {
                if (ReferenceEquals(loadCts, cts))
                {
                    loadCts = null;
                }
                cts.Dispose();
            }
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, EUISoundType soundType)
        {
            if (!UISoundDictionary.TryGetValue(soundType, out int index))
            {
                return true;
            }
            List<AudioClip> clips = uiSoundsClips[index];
            if (clips == null || clips.Count == 0)
            {
                return true;
            }
            AudioClip clip = clips[Plugin.rand.Next(clips.Count)];
            if (!Plugin.IsClipUsable(clip))
            {
                // Audio data of a runtime-created clip can be invalidated by a scene switch.
                // Fall back to the vanilla sound and reload the UI sound set for later triggers.
                if (loadCts == null)
                {
                    Plugin.LogSource.LogWarning("UI 音效音频数据已失效，重新加载: " + uiSoundsDir[index]);
                    LoadUIClips();
                }
                return true;
            }
            bool customStarted = false;
            try
            {
                if (!__instance.TryPlaySound(clip, out AudioSource source))
                {
                    return true;
                }
                Plugin.TrackSource(source);
                Plugin.RegisterOneShotPlayback(clip, clip.length);
                customStarted = true;
                if (Plugin.TryGetClipLimit(clip, out float maxSeconds) && maxSeconds > 0f && clip.length > maxSeconds)
                {
                    Plugin.ScheduleDuck(source, maxSeconds, clip);
                }
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("UISoundsPatch: 播放自定义 UI 音效失败 " + e);
                // 自定义音效未开始播放时放行原版；已开始播放则不再叠加原版音效。
                return !customStarted;
            }
        }
    }
}
