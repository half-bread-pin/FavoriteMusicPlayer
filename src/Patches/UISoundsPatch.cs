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
        internal static List<string>[] uiSounds = new List<string>[UiSoundRouting.SlotCount];
        // 与 uiSounds 一一对应的 UISounds 子文件夹名；Plugin 按此数组创建文件夹并填充 uiSounds。
        internal static string[] uiSoundsDir = UiSoundRouting.FolderNames;
        private static Dictionary<EUISoundType, int> UISoundDictionary = new Dictionary<EUISoundType, int>
        {
            [EUISoundType.QuestCompleted] = (int)UiSoundSlot.QuestCompleted,
            [EUISoundType.QuestFailed] = (int)UiSoundSlot.QuestFailed,
            [EUISoundType.QuestFinished] = (int)UiSoundSlot.QuestFinished,
            [EUISoundType.QuestStarted] = (int)UiSoundSlot.QuestStarted,
            [EUISoundType.QuestSubTrackComplete] = (int)UiSoundSlot.QuestSubtaskComplete,
            [EUISoundType.PlayerIsDead] = (int)UiSoundSlot.DeathSting,
            [EUISoundType.ErrorMessage] = (int)UiSoundSlot.ErrorSound,
            [EUISoundType.TradeOperationComplete] = (int)UiSoundSlot.TradeSound,
            [EUISoundType.MainQuestChapterStarted] = (int)UiSoundSlot.MainQuestChapterStarted,
            [EUISoundType.MainQuestChapterFinished] = (int)UiSoundSlot.MainQuestChapterFinished,
            [EUISoundType.MainQuestChapterFailed] = (int)UiSoundSlot.MainQuestChapterFailed,
            [EUISoundType.MainQuestTaskFinished] = (int)UiSoundSlot.MainQuestTaskFinished,
            [EUISoundType.MainQuestTaskFailed] = (int)UiSoundSlot.MainQuestTaskFailed
        };

        // Stream metadata plus a small pool of reusable streaming clips per sound file. Pooled
        // clips keep their decoder session alive and rewind in place; overlapping triggers beyond
        // the pool cap use a temporary clip that is retired after playback.
        internal sealed class UiSoundEntry
        {
            internal AudioStreamInfo Info;
            internal List<AudioClip> Pool = new List<AudioClip>();
            internal float LastUsedTime;
        }

        internal static List<UiSoundEntry>[] uiSoundEntries = new List<UiSoundEntry>[UiSoundRouting.SlotCount];
        private const int MaxPooledInstancesPerSound = 2;
        // Global cap across all UI sound files so long sessions cannot accumulate decoder threads,
        // ring buffers and open file handles. Busy one-shot clips are never evicted; if all
        // remaining clips are active the pool may exceed the cap until a later trigger evicts.
        private const int MaxPooledClipsTotal = 16;

        // Each reload gets a new generation; results from an older generation are discarded so
        // stale probing tasks cannot overwrite a newer UI playlist.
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

        // 预加载全部 UISounds 子文件夹中的自定义音效元数据，完成后原子替换列表。
        internal static async void LoadUIClips()
        {
            CancelLoading();
            int generation = loadGeneration;
            CancellationTokenSource cts = new CancellationTokenSource();
            loadCts = cts;
            CancellationToken token = cts.Token;
            List<UiSoundEntry>[] loaded = null;
            try
            {
                loaded = new List<UiSoundEntry>[uiSoundsDir.Length];
                for (int i = 0; i < loaded.Length; i++)
                {
                    loaded[i] = new List<UiSoundEntry>();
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
                        AudioStreamInfo info = await Plugin.AsyncProbeAudioInfo(track, token);
                        if (generation != loadGeneration || token.IsCancellationRequested)
                        {
                            return;
                        }
                        if (info == null)
                        {
                            Plugin.LogWarning(Path.GetFileName(track) + " 加载失败，跳过");
                            continue;
                        }
                        loaded[counter].Add(new UiSoundEntry { Info = info });
                        Plugin.LogInfo(Path.GetFileName(track) + " assigned to " + uiSoundsDir[counter]);
                    }
                }
                if (generation != loadGeneration || token.IsCancellationRequested)
                {
                    return;
                }
                List<AudioClip> retired = CollectPooledClips(uiSoundEntries);
                uiSoundEntries = loaded;
                loaded = null;
                if (retired.Count > 0)
                {
                    Plugin.RetireAudioClips(retired);
                }
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("UISoundsPatch: 加载 UI 音效失败 " + e);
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

        // Detaches and returns all clips from the previous pools so they can be retired.
        private static List<AudioClip> CollectPooledClips(List<UiSoundEntry>[] entriesArray)
        {
            List<AudioClip> clips = new List<AudioClip>();
            if (entriesArray == null)
            {
                return clips;
            }
            for (int i = 0; i < entriesArray.Length; i++)
            {
                List<UiSoundEntry> entries = entriesArray[i];
                if (entries == null)
                {
                    continue;
                }
                for (int e = 0; e < entries.Count; e++)
                {
                    UiSoundEntry entry = entries[e];
                    if (entry == null || entry.Pool == null)
                    {
                        continue;
                    }
                    clips.AddRange(entry.Pool);
                    entry.Pool.Clear();
                }
            }
            return clips;
        }

        // Drops invalid pooled clips across all files. Invalid clips cannot be reused by later
        // triggers and their streaming sessions must be released.
        private static void RemoveUnusablePooledClips(AudioClip protectedClip)
        {
            if (uiSoundEntries == null)
            {
                return;
            }
            for (int i = 0; i < uiSoundEntries.Length; i++)
            {
                List<UiSoundEntry> entries = uiSoundEntries[i];
                if (entries == null)
                {
                    continue;
                }
                for (int e = 0; e < entries.Count; e++)
                {
                    UiSoundEntry entry = entries[e];
                    if (entry == null || entry.Pool == null)
                    {
                        continue;
                    }
                    for (int p = entry.Pool.Count - 1; p >= 0; p--)
                    {
                        AudioClip clip = entry.Pool[p];
                        if (clip == protectedClip || Plugin.IsClipPendingRetirement(clip))
                        {
                            continue;
                        }
                        if (Plugin.IsClipUsable(clip))
                        {
                            continue;
                        }
                        entry.Pool.RemoveAt(p);
                        ReleasePooledClip(clip);
                    }
                }
            }
        }

        private static int CountPooledClips()
        {
            int total = 0;
            if (uiSoundEntries == null)
            {
                return total;
            }
            for (int i = 0; i < uiSoundEntries.Length; i++)
            {
                List<UiSoundEntry> entries = uiSoundEntries[i];
                if (entries == null)
                {
                    continue;
                }
                for (int e = 0; e < entries.Count; e++)
                {
                    UiSoundEntry entry = entries[e];
                    if (entry != null && entry.Pool != null)
                    {
                        total += entry.Pool.Count;
                    }
                }
            }
            return total;
        }

        // Enforces the global pool cap by evicting idle clips from the least recently used file
        // pools. Clips currently playing, pending retirement or selected for this trigger are
        // never evicted; if every remaining clip is busy the pool may stay above the cap until a
        // later trigger retries.
        private static void TrimPooledClips(AudioClip protectedClip)
        {
            RemoveUnusablePooledClips(protectedClip);
            int total = CountPooledClips();
            while (total > MaxPooledClipsTotal)
            {
                if (!EvictIdlePooledClip(protectedClip))
                {
                    break;
                }
                total--;
            }
        }

        private static bool EvictIdlePooledClip(AudioClip protectedClip)
        {
            if (uiSoundEntries == null)
            {
                return false;
            }
            UiSoundEntry oldestEntry = null;
            int oldestSlot = -1;
            float oldestTime = float.MaxValue;
            for (int i = 0; i < uiSoundEntries.Length; i++)
            {
                List<UiSoundEntry> entries = uiSoundEntries[i];
                if (entries == null)
                {
                    continue;
                }
                for (int e = 0; e < entries.Count; e++)
                {
                    UiSoundEntry entry = entries[e];
                    if (entry == null || entry.Pool == null || entry.Pool.Count == 0)
                    {
                        continue;
                    }
                    if (oldestEntry != null && entry.LastUsedTime >= oldestTime)
                    {
                        continue;
                    }
                    int slot = FindEvictableSlot(entry.Pool, protectedClip);
                    if (slot >= 0)
                    {
                        oldestEntry = entry;
                        oldestSlot = slot;
                        oldestTime = entry.LastUsedTime;
                    }
                }
            }
            if (oldestEntry == null || oldestSlot < 0)
            {
                return false;
            }
            AudioClip clip = oldestEntry.Pool[oldestSlot];
            oldestEntry.Pool.RemoveAt(oldestSlot);
            ReleasePooledClip(clip);
            return true;
        }

        private static int FindEvictableSlot(List<AudioClip> pool, AudioClip protectedClip)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                AudioClip clip = pool[i];
                if (clip == protectedClip)
                {
                    continue;
                }
                if (Plugin.IsClipOneShotActive(clip) || Plugin.IsClipPendingRetirement(clip))
                {
                    continue;
                }
                return i;
            }
            return -1;
        }

        private static void ReleasePooledClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            StreamingAudio.SetRetained(clip, false);
            DestroyClip(clip);
        }

        [PatchPrefix]
        static bool Prefix(GUISounds __instance, EUISoundType soundType)
        {
            if (!UISoundDictionary.TryGetValue(soundType, out int baseIndex))
            {
                return true;
            }
            UiSoundSlot resolved = UiSoundRouting.ResolveSlot((UiSoundSlot)baseIndex, Plugin.MainQuestUseCommonQuestSounds.Value);
            if (!Plugin.IsUiSoundEnabled((int)resolved))
            {
                // 关闭该槽位时跳过自定义音效，使用游戏原版音效。
                return true;
            }
            if (TryPlayCustomSound(__instance, resolved))
            {
                return false;
            }
            return true;
        }

        // 播放指定槽位的自定义 UI 音效；自定义音效已开始播放或已处理时返回 true（抑制原版），
        // 文件夹为空或创建/启动失败时返回 false（回退原版）。
        internal static bool TryPlayCustomSound(GUISounds sounds, UiSoundSlot slot)
        {
            int index = (int)slot;
            if (sounds == null || uiSoundEntries == null || index < 0 || index >= uiSoundEntries.Length)
            {
                return false;
            }
            List<UiSoundEntry> entries = uiSoundEntries[index];
            if (entries == null || entries.Count == 0)
            {
                return false;
            }
            UiSoundEntry entry = entries[Plugin.rand.Next(entries.Count)];
            if (entry == null || entry.Info == null)
            {
                return false;
            }
            entry.LastUsedTime = Time.unscaledTime;
            AudioClip clip = null;
            bool fromPool = false;
            for (int i = entry.Pool.Count - 1; i >= 0; i--)
            {
                AudioClip pooled = entry.Pool[i];
                if (pooled == null || !Plugin.IsClipUsable(pooled))
                {
                    entry.Pool.RemoveAt(i);
                    ReleasePooledClip(pooled);
                    continue;
                }
                if (clip == null && !Plugin.IsClipOneShotActive(pooled) && !Plugin.IsClipPendingRetirement(pooled))
                {
                    clip = pooled;
                    fromPool = true;
                }
            }
            if (clip == null && entry.Pool.Count < MaxPooledInstancesPerSound)
            {
                AudioClip created = CreateClip(entry, index);
                if (created == null)
                {
                    return false;
                }
                StreamingAudio.SetRetained(created, true);
                entry.Pool.Add(created);
                clip = created;
                fromPool = true;
            }
            if (clip == null)
            {
                // Pool cap reached while every pooled clip is still playing: use a temporary
                // per-trigger clip that is retired once playback ends.
                clip = CreateClip(entry, index);
                if (clip == null)
                {
                    return false;
                }
                fromPool = false;
            }
            TrimPooledClips(clip);
            if (!StreamingAudio.PrepareForPlay(clip))
            {
                if (fromPool)
                {
                    entry.Pool.Remove(clip);
                    StreamingAudio.SetRetained(clip, false);
                }
                DestroyClip(clip);
                return false;
            }
            bool customStarted = false;
            try
            {
                float volume = Plugin.GetUiSoundVolume(index);
                if (!sounds.TryPlaySound(clip, out AudioSource source, false, false, volume))
                {
                    // A pooled clip keeps its prefilled session and stays in the pool for a later
                    // trigger; an overflow clip is released immediately.
                    if (!fromPool)
                    {
                        DestroyClip(clip);
                    }
                    return false;
                }
                customStarted = true;
                Plugin.TrackSource(source);
                // Only temporary overflow clips are retired after playback; pooled clips stay
                // retained in the pool and are rewound on the next trigger.
                long playbackToken = Plugin.RegisterOneShotPlayback(clip, source, clip.length);
                if (!fromPool)
                {
                    Plugin.RetireAudioClip(clip);
                }
                float maxSeconds = Plugin.GetUiSoundMaxLength(index);
                if (maxSeconds > 0f && clip.length > maxSeconds)
                {
                    Plugin.ScheduleDuck(source, maxSeconds, clip, playbackToken);
                }
                return true;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError("UISoundsPatch: 播放自定义 UI 音效失败 " + e);
                if (!customStarted && !fromPool)
                {
                    DestroyClip(clip);
                }
                // 自定义音效未开始播放时放行原版；已开始播放则不再叠加原版音效。
                return customStarted;
            }
        }

        private static AudioClip CreateClip(UiSoundEntry entry, int index)
        {
            AudioClip clip = StreamingAudio.CreateStreamingClip(entry.Info.Path, entry.Info);
            if (clip == null || !Plugin.IsClipUsable(clip))
            {
                DestroyClip(clip);
                Plugin.LogWarning("UI 音效创建流式播放失败: " + uiSoundsDir[index]);
                return null;
            }
            return clip;
        }

        private static void DestroyClip(AudioClip clip)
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
    }
}
