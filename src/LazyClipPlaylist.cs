using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace FavoriteMusicPlayer
{
    // Main-thread ordered playlist of audio file paths. Streaming clips are created lazily for
    // the indices a channel actually needs (current + prefetched next). Only the background Probe
    // inside Plugin.AsyncRequestStreamingClip runs off the main thread; continuations resume on
    // the main thread like the other async loaders in this mod.
    internal sealed class LazyClipPlaylist
    {
        private readonly string label;
        private readonly List<string> paths = new List<string>();
        private readonly Dictionary<int, AudioClip> clips = new Dictionary<int, AudioClip>();
        private readonly HashSet<int> loading = new HashSet<int>();
        private readonly HashSet<int> failed = new HashSet<int>();
        private readonly HashSet<int> prewarmed = new HashSet<int>();
        private readonly HashSet<int> prewarmAttempted = new HashSet<int>();
        private readonly HashSet<int> prewarmOnLoad = new HashSet<int>();
        private readonly HashSet<int> wanted = new HashSet<int>();
        private int generation;

        internal LazyClipPlaylist(string label)
        {
            this.label = label;
        }

        internal int Count
        {
            get { return paths.Count; }
        }

        internal string GetPath(int index)
        {
            return (index >= 0 && index < paths.Count) ? paths[index] : null;
        }

        internal string GetName(int index)
        {
            string path = GetPath(index);
            return string.IsNullOrEmpty(path) ? "track" : Path.GetFileName(path);
        }

        // Ordered playlist order as file names for diagnostics, e.g. "[0]=01.mp3, [1]=02.mp3".
        internal string GetOrderDescription()
        {
            if (paths.Count == 0)
            {
                return "（空）";
            }
            StringBuilder builder = new StringBuilder();
            for (int i = 0; i < paths.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(", ");
                }
                builder.Append('[').Append(i).Append("]=").Append(GetName(i));
            }
            return builder.ToString();
        }

        // Replaces the playlist with all candidate paths in the requested order and releases old
        // clips. Sequential sorts by file name, then full path, then ordinal (pure lexicographic,
        // so 10 comes before 2) and does not consume Plugin.rand; Random runs one Fisher-Yates
        // pass over Plugin.rand.
        internal void Reset(IEnumerable<string> candidates, Plugin.EPlaylistOrder order)
        {
            generation++;
            ReleaseLoadedClips();
            paths.Clear();
            loading.Clear();
            failed.Clear();
            prewarmed.Clear();
            prewarmAttempted.Clear();
            prewarmOnLoad.Clear();
            wanted.Clear();
            if (candidates != null)
            {
                paths.AddRange(candidates);
            }
            if (order == Plugin.EPlaylistOrder.Sequential)
            {
                paths.Sort(CompareSequential);
            }
            else
            {
                for (int i = paths.Count - 1; i > 0; i--)
                {
                    int j = Plugin.rand.Next(i + 1);
                    string swap = paths[i];
                    paths[i] = paths[j];
                    paths[j] = swap;
                }
            }
        }

        private static int CompareSequential(string a, string b)
        {
            int compare = string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
            if (compare != 0)
            {
                return compare;
            }
            compare = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            if (compare != 0)
            {
                return compare;
            }
            return string.CompareOrdinal(a, b);
        }

        internal void Clear()
        {
            Reset(null, Plugin.EPlaylistOrder.Random);
        }

        // Returns the next index at or after the given index that has not failed to load, or -1
        // when every track failed.
        internal int FindNextPlayable(int index)
        {
            int count = paths.Count;
            if (count == 0)
            {
                return -1;
            }
            index = ((index % count) + count) % count;
            for (int step = 0; step < count; step++)
            {
                int candidate = (index + step) % count;
                if (!failed.Contains(candidate))
                {
                    return candidate;
                }
            }
            return -1;
        }

        internal bool IsFailed(int index)
        {
            return failed.Contains(index);
        }

        // Clears failure marks so failed tracks are retried on the next load attempt.
        internal void ClearFailed()
        {
            failed.Clear();
        }

        internal bool IsPrewarmed(int index)
        {
            return prewarmed.Contains(index);
        }

        internal void ClearPrewarmFlag(int index)
        {
            prewarmed.Remove(index);
            prewarmAttempted.Remove(index);
        }

        // Restricts the loaded-clip cache to the given indices (current + next) and retires any
        // clips outside that window.
        internal void SetWindow(int first, int second)
        {
            wanted.Clear();
            if (first >= 0 && first < paths.Count)
            {
                wanted.Add(first);
            }
            if (second >= 0 && second < paths.Count)
            {
                wanted.Add(second);
            }
            List<int> drop = null;
            foreach (KeyValuePair<int, AudioClip> pair in clips)
            {
                if (!wanted.Contains(pair.Key))
                {
                    if (drop == null)
                    {
                        drop = new List<int>();
                    }
                    drop.Add(pair.Key);
                }
            }
            if (drop == null)
            {
                return;
            }
            for (int i = 0; i < drop.Count; i++)
            {
                int key = drop[i];
                AudioClip clip = clips[key];
                clips.Remove(key);
                prewarmed.Remove(key);
                prewarmAttempted.Remove(key);
                prewarmOnLoad.Remove(key);
                if (clip != null)
                {
                    Plugin.RetireAudioClip(clip);
                }
            }
        }

        // Returns the clip for the index when it is already loaded and usable; otherwise starts a
        // background load and returns null. prewarm=true also starts filling the decoder buffer.
        internal AudioClip GetOrStartLoad(int index, bool prewarm = false)
        {
            if (index < 0 || index >= paths.Count || failed.Contains(index))
            {
                return null;
            }
            AudioClip clip;
            if (clips.TryGetValue(index, out clip))
            {
                if (clip != null && Plugin.IsClipUsable(clip))
                {
                    if (prewarm)
                    {
                        Prewarm(index, clip);
                    }
                    return clip;
                }
                clips.Remove(index);
                prewarmed.Remove(index);
                prewarmAttempted.Remove(index);
                if (clip != null)
                {
                    Plugin.RetireAudioClip(clip);
                }
            }
            if (prewarm)
            {
                prewarmOnLoad.Add(index);
            }
            if (!loading.Contains(index))
            {
                loading.Add(index);
                int gen = generation;
                string path = paths[index];
                LoadAsync(index, path, gen);
            }
            return null;
        }

        // Marks a clip as failed (for example when PrepareForPlay fails) so selection skips it.
        internal void MarkFailed(int index)
        {
            if (index < 0 || index >= paths.Count)
            {
                return;
            }
            failed.Add(index);
            prewarmed.Remove(index);
            prewarmAttempted.Remove(index);
            prewarmOnLoad.Remove(index);
            AudioClip clip;
            if (clips.TryGetValue(index, out clip))
            {
                clips.Remove(index);
                if (clip != null)
                {
                    Plugin.RetireAudioClip(clip);
                }
            }
        }

        internal bool AnyLoadedClipUnusable()
        {
            foreach (KeyValuePair<int, AudioClip> pair in clips)
            {
                if (!Plugin.IsClipUsable(pair.Value))
                {
                    return true;
                }
            }
            return false;
        }

        internal int IndexOfClip(AudioClip clip)
        {
            if (clip == null)
            {
                return -1;
            }
            foreach (KeyValuePair<int, AudioClip> pair in clips)
            {
                if (pair.Value == clip)
                {
                    return pair.Key;
                }
            }
            return -1;
        }

        // Retires cached clips whose audio data is no longer usable and clears only their
        // prewarm flags; usable clips, failed/loading markers, paths and the window stay intact.
        internal void DropUnusableClips()
        {
            List<int> drop = null;
            foreach (KeyValuePair<int, AudioClip> pair in clips)
            {
                if (!Plugin.IsClipUsable(pair.Value))
                {
                    if (drop == null)
                    {
                        drop = new List<int>();
                    }
                    drop.Add(pair.Key);
                }
            }
            if (drop == null)
            {
                return;
            }
            for (int i = 0; i < drop.Count; i++)
            {
                int key = drop[i];
                AudioClip clip = clips[key];
                clips.Remove(key);
                prewarmed.Remove(key);
                prewarmAttempted.Remove(key);
                prewarmOnLoad.Remove(key);
                if (clip != null)
                {
                    Plugin.RetireAudioClip(clip);
                }
            }
        }

        // Drops every loaded clip (and invalidates in-flight loads) while preserving the path
        // order and cursor semantics; used after an audio-system reset before rebuilding lazily.
        // Failed markers are cleared unless preserveFailures is set (retry budget exhausted),
        // in which case failed tracks stay marked and the retry loops remain silent.
        internal void DropLoadedClips(bool preserveFailures = false)
        {
            generation++;
            ReleaseLoadedClips();
            loading.Clear();
            if (!preserveFailures)
            {
                failed.Clear();
            }
            prewarmed.Clear();
            prewarmAttempted.Clear();
            prewarmOnLoad.Clear();
        }

        private void ReleaseLoadedClips()
        {
            if (clips.Count == 0)
            {
                return;
            }
            List<AudioClip> oldClips = new List<AudioClip>(clips.Values);
            clips.Clear();
            prewarmed.Clear();
            prewarmAttempted.Clear();
            prewarmOnLoad.Clear();
            Plugin.RetireAudioClips(oldClips);
        }

        private void Prewarm(int index, AudioClip clip)
        {
            if (prewarmed.Contains(index) || prewarmAttempted.Contains(index))
            {
                return;
            }
            prewarmAttempted.Add(index);
            if (StreamingAudio.PrewarmClip(clip))
            {
                prewarmed.Add(index);
                Plugin.LogInfo(label + "待播曲目已开始预热: " + GetName(index));
            }
        }

        private async void LoadAsync(int index, string path, int gen)
        {
            AudioClip clip = null;
            bool committed = false;
            try
            {
                clip = await Plugin.AsyncRequestStreamingClip(path);
                if (gen != generation)
                {
                    if (clip != null)
                    {
                        AudioClip oldClip = clip;
                        clip = null;
                        StreamingAudio.ForgetClip(oldClip);
                        UnityEngine.Object.Destroy(oldClip);
                    }
                    return;
                }
                loading.Remove(index);
                if (clip == null || !Plugin.IsClipUsable(clip))
                {
                    if (clip != null)
                    {
                        AudioClip oldClip = clip;
                        clip = null;
                        StreamingAudio.ForgetClip(oldClip);
                        UnityEngine.Object.Destroy(oldClip);
                    }
                    failed.Add(index);
                    prewarmed.Remove(index);
                    prewarmAttempted.Remove(index);
                    prewarmOnLoad.Remove(index);
                    Plugin.LogWarning(label + "曲目加载失败，已跳过: " + Path.GetFileName(path));
                    return;
                }
                if (!wanted.Contains(index))
                {
                    AudioClip oldClip = clip;
                    clip = null;
                    StreamingAudio.ForgetClip(oldClip);
                    UnityEngine.Object.Destroy(oldClip);
                    prewarmed.Remove(index);
                    prewarmAttempted.Remove(index);
                    prewarmOnLoad.Remove(index);
                    return;
                }
                clips[index] = clip;
                committed = true;
                if (prewarmOnLoad.Remove(index))
                {
                    Prewarm(index, clip);
                }
            }
            catch (Exception e)
            {
                if (gen == generation)
                {
                    loading.Remove(index);
                    failed.Add(index);
                    prewarmed.Remove(index);
                    prewarmAttempted.Remove(index);
                    prewarmOnLoad.Remove(index);
                    if (committed)
                    {
                        AudioClip committedClip;
                        if (clips.TryGetValue(index, out committedClip) && ReferenceEquals(committedClip, clip))
                        {
                            clips.Remove(index);
                        }
                    }
                    if (clip != null)
                    {
                        AudioClip oldClip = clip;
                        clip = null;
                        StreamingAudio.ForgetClip(oldClip);
                        UnityEngine.Object.Destroy(oldClip);
                    }
                    Plugin.LogSource?.LogError(label + "曲目加载失败: " + Path.GetFileName(path) + ": " + e.Message);
                }
                else if (clip != null)
                {
                    AudioClip oldClip = clip;
                    clip = null;
                    StreamingAudio.ForgetClip(oldClip);
                    UnityEngine.Object.Destroy(oldClip);
                }
            }
        }
    }
}
