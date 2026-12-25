using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace FavoriteMusicPlayer
{
    // Main-thread registry of streaming AudioClips backed by StreamingPcmPlayer sessions.
    // Managed callbacks are kept strongly referenced for the clip's lifetime because native
    // audio callbacks invoke them from Unity's audio thread.
    internal static class StreamingAudio
    {
        private sealed class ClipState
        {
            internal AudioClip Clip;
            internal StreamingPcmPlayer Player;
            internal AudioClip.PCMReaderCallback ReaderCallback;
            internal AudioClip.PCMSetPositionCallback SetPositionCallback;
            internal System.Action<Il2CppStructArray<float>> ReaderManaged;
            internal System.Action<int> SetPositionManaged;
            internal bool ErrorLogged;
            // True once the first PCM pull by Unity's audio thread has been logged.
            internal bool OutputLogged;
            // Retained sessions stay alive in a pool or prewarmed cache until released.
            internal bool Retained;
            internal string Path;
            internal AudioStreamInfo Info;
            // True while the session has been prewarmed and awaits its first playback.
            internal bool Prewarmed;
        }

        // Stream info cached for each file together with its file stamp (length and last write
        // time); reused when clips are rebuilt after an audio reset so rebuilding does not probe
        // the files again, unless the file has changed on disk.
        private sealed class CachedStreamInfo
        {
            internal AudioStreamInfo Info;
            internal long Length;
            internal long LastWriteTimeUtcTicks;
        }

        // Result of one background persistent cache save; failures and exceptions are reported
        // back to the main thread instead of being thrown from the worker.
        private sealed class PersistentCacheSaveResult
        {
            internal bool Success;
            internal int WrittenCount;
            internal int SkippedCount;
            internal string Error;
            internal Exception Exception;
        }

        // Snapshot of one cache entry for the background prune check.
        private sealed class PruneCandidate
        {
            internal string Path;
            internal long Length;
            internal long LastWriteTimeUtcTicks;
        }

        // Result of one background prune check listing entries whose file stamp no longer matches.
        private sealed class PruneCheckResult
        {
            internal List<PruneCandidate> InvalidEntries = new List<PruneCandidate>();
            internal Exception Exception;
        }

        private static readonly Dictionary<AudioClip, ClipState> states = new Dictionary<AudioClip, ClipState>();
        private static readonly Dictionary<string, CachedStreamInfo> infoCache =
            new Dictionary<string, CachedStreamInfo>(StringComparer.OrdinalIgnoreCase);

        // Persistent probe cache state; all fields are accessed on the main thread only.
        // Background save/prune tasks only receive snapshots and their results are applied here.
        private const float PersistentCacheCheckIntervalSeconds = 3f;
        private const float PersistentCacheSaveIntervalSeconds = 10f;
        private const float PersistentCachePruneIntervalSeconds = 1200f;
        private const string PersistentCacheDirectoryName = "FavoriteMusicPlayer";
        private const string PersistentCacheFileName = "stream-info-cache.dat";
        private static bool cacheLoaded;
        private static bool memoryOnly;
        private static string cachePath;
        private static int cacheVersion;
        private static bool dirty;
        private static float dirtySince;
        private static bool skippedWarningLogged;
        private static float nextCacheCheckTime;
        private static Task<PersistentCacheSaveResult> saveTask;
        private static string saveTaskPath;
        private static int saveSnapshotVersion;
        private static List<string> pruneKeys;
        private static int pruneCursor;
        private static readonly List<string> pruneBatch = new List<string>(StreamInfoCacheFile.PruneBatchSize);
        private static bool pruneCycleActive;
        private static float nextPruneTime;
        private static Task<PruneCheckResult> pruneTask;

        // Creates a streaming AudioClip for the probed stream. Returns null when the stream info
        // is invalid or clip creation fails.
        internal static AudioClip CreateStreamingClip(string path, AudioStreamInfo info)
        {
            return CreateStreamingClipCore(path, info, false, 0, 0);
        }

        // Creates a streaming AudioClip and only writes the probed info to the cache when the
        // file stamp captured before probing still matches the file's current stamp.
        internal static AudioClip CreateStreamingClip(string path, AudioStreamInfo info, long expectedLength, long expectedLastWriteTicks)
        {
            return CreateStreamingClipCore(path, info, true, expectedLength, expectedLastWriteTicks);
        }

        private static AudioClip CreateStreamingClipCore(string path, AudioStreamInfo info, bool hasExpectedStamp, long expectedLength, long expectedLastWriteTicks)
        {
            if (info == null
                || string.IsNullOrEmpty(path)
                || !AudioDecoder.IsValidFormat(info.Channels, info.SampleRate)
                || info.TotalFrames <= 0
                || info.TotalFrames > int.MaxValue - 64)
            {
                Plugin.LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + ")");
                return null;
            }
            if (hasExpectedStamp
                && !MatchesFileStamp(path, expectedLength, expectedLastWriteTicks))
            {
                InvalidateCachedInfo(path, expectedLength, expectedLastWriteTicks);
                return null;
            }
            StreamingPcmPlayer player = null;
            AudioClip clip = null;
            try
            {
                string name = Path.GetFileNameWithoutExtension(path);
                player = new StreamingPcmPlayer(path, info.Channels, info.SampleRate, info.TotalFrames);
                ClipState state = new ClipState();
                state.Player = player;
                state.ReaderManaged = new System.Action<Il2CppStructArray<float>>(data =>
                {
                    try
                    {
                        player.Fill(data.AsSpan());
                    }
                    catch (Exception)
                    {
                        try
                        {
                            data.AsSpan().Clear();
                        }
                        catch (Exception)
                        {
                        }
                    }
                });
                state.SetPositionManaged = new System.Action<int>(position =>
                {
                    try
                    {
                        player.RequestSeek(position);
                    }
                    catch (Exception)
                    {
                    }
                });
                state.ReaderCallback = state.ReaderManaged;
                state.SetPositionCallback = state.SetPositionManaged;
                clip = AudioClip.Create(name, (int)info.TotalFrames, info.Channels, info.SampleRate, true,
                    state.ReaderCallback, state.SetPositionCallback);
                if (clip == null)
                {
                    player.Dispose();
                    Plugin.LogSource?.LogError("Soundtrack: Failed To Create Audio Clip (" + path + ")");
                    return null;
                }
                // Keep runtime-created streaming clips alive across scenes; unloading drops the clip
                // while the mod still holds it in a playlist.
                clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                state.Clip = clip;
                state.Path = path;
                state.Info = info;
                states[clip] = state;
                if (hasExpectedStamp)
                {
                    CacheStreamInfo(path, info, expectedLength, expectedLastWriteTicks);
                }
                else
                {
                    CacheStreamInfo(path, info);
                }
                return clip;
            }
            catch (Exception e)
            {
                Plugin.LogSource?.LogError("Soundtrack: Failed To Create Audio Clip (" + path + "): " + e.Message);
                if (player != null)
                {
                    try
                    {
                        player.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                }
                if (clip != null)
                {
                    states.Remove(clip);
                    try
                    {
                        UnityEngine.Object.Destroy(clip);
                    }
                    catch (Exception)
                    {
                    }
                }
                return null;
            }
        }

        // Main thread: marks a clip's session as retained so ReleaseUnusedSessions keeps its decoder
        // session alive while the clip waits in a pool or prewarmed cache.
        internal static void SetRetained(AudioClip clip, bool retained)
        {
            if (clip == null)
            {
                return;
            }
            ClipState state;
            if (states.TryGetValue(clip, out state) && state != null)
            {
                state.Retained = retained;
            }
        }

        // Main thread: prepares the decoder session of a streaming clip for playback, rewinding an
        // existing session when possible. Returns true for non-streaming clips (nothing to prepare)
        // and false when startup fails. Callers that retry in a loop can pass logFailure: false so
        // repeated attempts do not write the startup error log again.
        internal static bool PrepareForPlay(AudioClip clip, bool logFailure = true)
        {
            if (clip == null)
            {
                return false;
            }
            ClipState state;
            if (!states.TryGetValue(clip, out state))
            {
                return true;
            }
            bool started = false;
            try
            {
                started = state.Player.Restart();
            }
            catch (Exception e)
            {
                if (logFailure)
                {
                    Plugin.LogSource?.LogError("流式播放启动失败: " + SafeClipName(clip) + ": " + e.Message);
                }
                return false;
            }
            if (!started)
            {
                if (logFailure)
                {
                    Plugin.LogSource?.LogError("流式播放启动失败: " + SafeClipName(clip) + ": " + state.Player.LastError);
                }
                return false;
            }
            state.ErrorLogged = false;
            state.OutputLogged = false;
            state.Prewarmed = false;
            return true;
        }

        // Main thread: captures the file stamp before probing so the probe result can be compared
        // against the file's state when the probe finishes.
        internal static bool TryCaptureFileStamp(string path, out long length, out long lastWriteTicks)
        {
            length = 0;
            lastWriteTicks = 0;
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return false;
            }
            return TryGetFileStamp(normalizedPath, out length, out lastWriteTicks);
        }

        internal static bool MatchesFileStamp(string path, long expectedLength, long expectedLastWriteTicks)
        {
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return false;
            }
            long length;
            long lastWriteTicks;
            return TryGetFileStamp(normalizedPath, out length, out lastWriteTicks)
                && length == expectedLength
                && lastWriteTicks == expectedLastWriteTicks;
        }

        // Main thread: true when the stream info of a previously probed path can be reused and
        // the file on disk still matches the cached stamp. A missing or changed file drops the
        // cache entry so the caller probes it again in the background.
        internal static bool TryGetCachedInfo(string path, out AudioStreamInfo info)
        {
            long length;
            long lastWriteTicks;
            return TryGetCachedInfo(path, out info, out length, out lastWriteTicks);
        }

        // Same as TryGetCachedInfo, also returning the stamp validated for the cached entry so
        // callers can recheck it before writing the cache again.
        internal static bool TryGetCachedInfo(string path, out AudioStreamInfo info, out long length, out long lastWriteTicks)
        {
            info = null;
            length = 0;
            lastWriteTicks = 0;
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return false;
            }
            CachedStreamInfo cached;
            if (!infoCache.TryGetValue(normalizedPath, out cached))
            {
                return false;
            }
            if (cached == null || cached.Info == null)
            {
                RemoveCachedEntryIfSame(normalizedPath, cached);
                return false;
            }
            if (!TryGetFileStamp(normalizedPath, out length, out lastWriteTicks)
                || length != cached.Length
                || lastWriteTicks != cached.LastWriteTimeUtcTicks)
            {
                RemoveCachedEntryIfStampMatches(normalizedPath, cached.Length, cached.LastWriteTimeUtcTicks);
                length = 0;
                lastWriteTicks = 0;
                return false;
            }
            cached.Info.Path = normalizedPath;
            info = cached.Info;
            length = cached.Length;
            lastWriteTicks = cached.LastWriteTimeUtcTicks;
            return true;
        }

        // Main thread: invalidates any cached metadata for the path and marks the persistent
        // cache dirty when an entry was removed.
        internal static void InvalidateCachedInfo(string path)
        {
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            RemoveCachedEntry(normalizedPath);
        }

        // Main thread: invalidates cached metadata for the path only when the entry still
        // carries the given file stamp, so a newer valid entry is left untouched.
        internal static void InvalidateCachedInfo(string path, long expectedLength, long expectedLastWriteTicks)
        {
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            RemoveCachedEntryIfStampMatches(normalizedPath, expectedLength, expectedLastWriteTicks);
        }

        // Main thread: stores a successfully probed stream info only when the file stamp captured
        // before probing still matches; a changed file drops only a cache entry bound to that
        // stale stamp.
        internal static void CacheProbedInfo(string path, AudioStreamInfo info, long expectedLength, long expectedLastWriteTicks)
        {
            if (info == null)
            {
                return;
            }
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            long length;
            long lastWriteTicks;
            if (!TryGetFileStamp(normalizedPath, out length, out lastWriteTicks)
                || length != expectedLength
                || lastWriteTicks != expectedLastWriteTicks)
            {
                RemoveCachedEntryIfStampMatches(normalizedPath, expectedLength, expectedLastWriteTicks);
                return;
            }
            if (!IsValidCacheInfo(normalizedPath, info, length, lastWriteTicks))
            {
                return;
            }
            info.Path = normalizedPath;
            StoreCachedInfo(normalizedPath, info, length, lastWriteTicks);
        }

        // Main thread: stores probed info without a pre-probe stamp. Only refreshes an entry that
        // already matches the current file stamp; never binds unverified metadata to a new stamp.
        internal static void CacheProbedInfo(string path, AudioStreamInfo info)
        {
            if (info == null)
            {
                return;
            }
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            CachedStreamInfo cached;
            infoCache.TryGetValue(normalizedPath, out cached);
            long length;
            long lastWriteTicks;
            if (!TryGetFileStamp(normalizedPath, out length, out lastWriteTicks))
            {
                RemoveCachedEntryIfSame(normalizedPath, cached);
                return;
            }
            if (cached == null || cached.Info == null
                || cached.Length != length
                || cached.LastWriteTimeUtcTicks != lastWriteTicks
                || cached.Info.Channels != info.Channels
                || cached.Info.SampleRate != info.SampleRate
                || cached.Info.TotalFrames != info.TotalFrames)
            {
                if (cached != null && (cached.Length != length || cached.LastWriteTimeUtcTicks != lastWriteTicks))
                {
                    RemoveCachedEntryIfSame(normalizedPath, cached);
                }
                return;
            }
            if (!IsValidCacheInfo(normalizedPath, info, length, lastWriteTicks))
            {
                return;
            }
            info.Path = normalizedPath;
            StoreCachedInfo(normalizedPath, info, length, lastWriteTicks);
        }

        private static void CacheStreamInfo(string path, AudioStreamInfo info, long expectedLength, long expectedLastWriteTicks)
        {
            if (info == null)
            {
                return;
            }
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            long length;
            long lastWriteTicks;
            if (!TryGetFileStamp(normalizedPath, out length, out lastWriteTicks)
                || length != expectedLength
                || lastWriteTicks != expectedLastWriteTicks)
            {
                RemoveCachedEntryIfStampMatches(normalizedPath, expectedLength, expectedLastWriteTicks);
                return;
            }
            if (!IsValidCacheInfo(normalizedPath, info, length, lastWriteTicks))
            {
                return;
            }
            info.Path = normalizedPath;
            StoreCachedInfo(normalizedPath, info, length, lastWriteTicks);
        }

        private static void CacheStreamInfo(string path, AudioStreamInfo info)
        {
            if (info == null)
            {
                return;
            }
            string normalizedPath = StreamInfoCacheFile.NormalizePath(path);
            if (normalizedPath == null)
            {
                return;
            }
            CachedStreamInfo cached;
            infoCache.TryGetValue(normalizedPath, out cached);
            long length;
            long lastWriteTicks;
            if (!TryGetFileStamp(normalizedPath, out length, out lastWriteTicks))
            {
                RemoveCachedEntryIfSame(normalizedPath, cached);
                return;
            }
            if (cached == null || cached.Info == null
                || cached.Length != length
                || cached.LastWriteTimeUtcTicks != lastWriteTicks
                || cached.Info.Channels != info.Channels
                || cached.Info.SampleRate != info.SampleRate
                || cached.Info.TotalFrames != info.TotalFrames)
            {
                if (cached != null && (cached.Length != length || cached.LastWriteTimeUtcTicks != lastWriteTicks))
                {
                    RemoveCachedEntryIfSame(normalizedPath, cached);
                }
                return;
            }
            if (!IsValidCacheInfo(normalizedPath, info, length, lastWriteTicks))
            {
                return;
            }
            info.Path = normalizedPath;
            StoreCachedInfo(normalizedPath, info, length, lastWriteTicks);
        }

        private static void RemoveCachedEntryIfSame(string normalizedPath, CachedStreamInfo expected)
        {
            if (normalizedPath == null)
            {
                return;
            }
            CachedStreamInfo cached;
            if (!infoCache.TryGetValue(normalizedPath, out cached) || !ReferenceEquals(cached, expected))
            {
                return;
            }
            infoCache.Remove(normalizedPath);
            MarkDirty();
        }

        private static void RemoveCachedEntryIfStampMatches(string normalizedPath, long expectedLength, long expectedLastWriteTicks)
        {
            if (normalizedPath == null)
            {
                return;
            }
            CachedStreamInfo cached;
            if (!infoCache.TryGetValue(normalizedPath, out cached)
                || cached == null
                || cached.Length != expectedLength
                || cached.LastWriteTimeUtcTicks != expectedLastWriteTicks)
            {
                return;
            }
            infoCache.Remove(normalizedPath);
            MarkDirty();
        }

        private static void RemoveCachedEntry(string normalizedPath)
        {
            if (normalizedPath != null && infoCache.Remove(normalizedPath))
            {
                MarkDirty();
            }
        }

        private static bool IsValidCacheInfo(string normalizedPath, AudioStreamInfo info, long length, long lastWriteTicks)
        {
            StreamInfoCacheEntry entry = new StreamInfoCacheEntry
            {
                Path = normalizedPath,
                FileLength = length,
                LastWriteTimeUtcTicks = lastWriteTicks,
                Channels = info.Channels,
                SampleRate = info.SampleRate,
                TotalFrames = info.TotalFrames
            };
            return StreamInfoCacheFile.IsValidEntry(entry);
        }

        private static void StoreCachedInfo(string normalizedPath, AudioStreamInfo info, long length, long lastWriteTicks)
        {
            CachedStreamInfo cached;
            // Repeated triggers recreate clips for the same unchanged file; keep the existing entry
            // (and its persisted snapshot) without marking the cache dirty when nothing changed.
            if (info != null
                && infoCache.TryGetValue(normalizedPath, out cached)
                && cached != null && cached.Info != null
                && cached.Length == length
                && cached.LastWriteTimeUtcTicks == lastWriteTicks
                && cached.Info.Channels == info.Channels
                && cached.Info.SampleRate == info.SampleRate
                && cached.Info.TotalFrames == info.TotalFrames)
            {
                cached.Info = info;
                info.Path = normalizedPath;
                return;
            }
            cached = new CachedStreamInfo();
            cached.Info = info;
            cached.Length = length;
            cached.LastWriteTimeUtcTicks = lastWriteTicks;
            infoCache[normalizedPath] = cached;
            MarkDirty();
        }

        // Marks the cache changed; the first change after a save starts the 10 second save window.
        // Every change bumps the cache version so a save started earlier can detect newer edits.
        private static void MarkDirty()
        {
            cacheVersion++;
            if (dirty)
            {
                return;
            }
            dirty = true;
            dirtySince = Time.unscaledTime;
        }

        // Main thread: loads the persisted probe cache once. A missing file starts with an empty
        // cache; a corrupt file is ignored as a whole and overwritten after the next save. An
        // unusable cache directory or read failure falls back to memory-only mode with one warning.
        internal static void LoadPersistentCache()
        {
            if (cacheLoaded)
            {
                return;
            }
            cacheLoaded = true;
            if (memoryOnly)
            {
                return;
            }
            string resolvedPath;
            if (!TryResolveCachePath(out resolvedPath))
            {
                DisablePersistentCache("元数据缓存目录不可用，已切换为纯内存模式");
                return;
            }
            cachePath = resolvedPath;
            Dictionary<string, StreamInfoCacheEntry> entries;
            string error;
            if (!StreamInfoCacheFile.TryLoad(resolvedPath, out entries, out error))
            {
                if (error == null)
                {
                    Plugin.LogInfo("元数据缓存文件不存在，将在首次成功探测后创建: " + resolvedPath);
                    return;
                }
                if (IsCacheReadAccessError(error))
                {
                    DisablePersistentCache("读取元数据缓存失败，已切换为纯内存模式: " + resolvedPath + ": " + error);
                    return;
                }
                Plugin.LogWarning("元数据缓存文件损坏，已忽略整份文件: " + resolvedPath + ": " + error);
                return;
            }
            int loadedCount = 0;
            if (entries != null)
            {
                foreach (KeyValuePair<string, StreamInfoCacheEntry> pair in entries)
                {
                    StreamInfoCacheEntry entry = pair.Value;
                    if (entry == null || string.IsNullOrEmpty(pair.Key) || infoCache.ContainsKey(pair.Key))
                    {
                        continue;
                    }
                    infoCache[pair.Key] = new CachedStreamInfo
                    {
                        Info = new AudioStreamInfo
                        {
                            Path = entry.Path,
                            Channels = entry.Channels,
                            SampleRate = entry.SampleRate,
                            TotalFrames = entry.TotalFrames
                        },
                        Length = entry.FileLength,
                        LastWriteTimeUtcTicks = entry.LastWriteTimeUtcTicks
                    };
                    loadedCount++;
                }
            }
            Plugin.LogInfo("已加载元数据缓存: " + loadedCount + " 条 -> " + resolvedPath);
        }

        // Main thread: called every frame before any other behaviour update work. Loads the cache
        // lazily, checks at most once every 3 seconds, applies completed background save/prune
        // results, schedules a background save after the cache has been dirty for 10 seconds and
        // schedules a background prune batch (at most 200 entries) every 20 minutes while the cache
        // is non-empty.
        internal static void TickPersistentCache()
        {
            if (!cacheLoaded)
            {
                LoadPersistentCache();
            }
            if (memoryOnly)
            {
                return;
            }
            float now = Time.unscaledTime;
            if (now < nextCacheCheckTime)
            {
                return;
            }
            nextCacheCheckTime = now + PersistentCacheCheckIntervalSeconds;
            if (saveTask != null && saveTask.IsCompleted)
            {
                ProcessSaveTask(now);
            }
            if (memoryOnly)
            {
                return;
            }
            if (pruneTask != null && pruneTask.IsCompleted)
            {
                ProcessPruneTask();
            }
            if (memoryOnly)
            {
                return;
            }
            if (!pruneCycleActive && infoCache.Count > 0)
            {
                pruneCycleActive = true;
                nextPruneTime = now + PersistentCachePruneIntervalSeconds;
            }
            if (dirty && now - dirtySince >= PersistentCacheSaveIntervalSeconds
                && saveTask == null)
            {
                StartSaveTask();
            }
            if (memoryOnly)
            {
                return;
            }
            if (pruneCycleActive && now >= nextPruneTime && pruneTask == null)
            {
                nextPruneTime = now + PersistentCachePruneIntervalSeconds;
                SchedulePruneBatch();
                if (!memoryOnly)
                {
                    pruneCycleActive = infoCache.Count > 0;
                }
            }
        }

        private static void StartSaveTask()
        {
            if (string.IsNullOrEmpty(cachePath))
            {
                DisablePersistentCache("元数据缓存路径不可用，已切换为纯内存模式");
                return;
            }
            List<StreamInfoCacheEntry> entries = new List<StreamInfoCacheEntry>(infoCache.Count);
            foreach (KeyValuePair<string, CachedStreamInfo> pair in infoCache)
            {
                CachedStreamInfo cached = pair.Value;
                if (cached == null || cached.Info == null)
                {
                    continue;
                }
                entries.Add(new StreamInfoCacheEntry
                {
                    Path = pair.Key,
                    FileLength = cached.Length,
                    LastWriteTimeUtcTicks = cached.LastWriteTimeUtcTicks,
                    Channels = cached.Info.Channels,
                    SampleRate = cached.Info.SampleRate,
                    TotalFrames = cached.Info.TotalFrames
                });
            }
            string path = cachePath;
            saveSnapshotVersion = cacheVersion;
            dirty = false;
            try
            {
                saveTaskPath = path;
                saveTask = Task.Run(() => SaveCacheInBackground(path, entries));
            }
            catch (Exception e)
            {
                saveTask = null;
                saveTaskPath = null;
                DisablePersistentCache("保存元数据缓存异常，已切换为纯内存模式: " + e.GetBaseException().Message);
            }
        }

        // Background thread: serializes and atomically writes the snapshot without touching Unity
        // APIs or logging. All failures are returned to the main thread for handling.
        private static PersistentCacheSaveResult SaveCacheInBackground(string path, List<StreamInfoCacheEntry> entries)
        {
            PersistentCacheSaveResult result = new PersistentCacheSaveResult();
            try
            {
                int writtenCount;
                int skippedCount;
                string error;
                if (!StreamInfoCacheFile.TrySave(path, entries, out writtenCount, out skippedCount, out error))
                {
                    result.Error = error;
                    return result;
                }
                result.Success = true;
                result.WrittenCount = writtenCount;
                result.SkippedCount = skippedCount;
                return result;
            }
            catch (Exception e)
            {
                result.Exception = e;
                return result;
            }
        }

        // Main thread: applies the completed background save result.
        private static void ProcessSaveTask(float now)
        {
            Task<PersistentCacheSaveResult> task = saveTask;
            saveTask = null;
            string path = saveTaskPath;
            saveTaskPath = null;
            PersistentCacheSaveResult result;
            try
            {
                result = task.Result;
            }
            catch (Exception e)
            {
                DisablePersistentCache("保存元数据缓存异常，已切换为纯内存模式: " + e.GetBaseException().Message);
                return;
            }
            if (memoryOnly)
            {
                return;
            }
            if (result == null)
            {
                DisablePersistentCache("保存元数据缓存异常，已切换为纯内存模式: 保存任务未返回结果");
                return;
            }
            if (result.Exception != null)
            {
                DisablePersistentCache("保存元数据缓存异常，已切换为纯内存模式: " + result.Exception.Message);
                return;
            }
            if (!result.Success)
            {
                DisablePersistentCache("保存元数据缓存失败，已切换为纯内存模式: " + path + ": " + result.Error);
                return;
            }
            if (saveSnapshotVersion != cacheVersion && !dirty)
            {
                dirty = true;
                dirtySince = now;
            }
            Plugin.LogInfo("已保存元数据缓存: " + result.WrittenCount + " 条（跳过 " + result.SkippedCount + " 条） -> " + path);
            if (result.SkippedCount > 0 && !skippedWarningLogged)
            {
                skippedWarningLogged = true;
                Plugin.LogWarning("元数据缓存有 " + result.SkippedCount + " 条未写入（路径超过 "
                    + StreamInfoCacheFile.MaxPathBytes + " 字节、超过 " + StreamInfoCacheFile.MaxEntryCount
                    + " 条上限或文件大小上限），其余 " + result.WrittenCount + " 条已保存；进程内仍保留全部内存缓存: " + path);
            }
        }

        // Main thread: consumes one prune batch from the rotating key snapshot, removes entries with
        // missing metadata immediately and hands the remaining expected file stamps to a background
        // check so the main thread never stats cached files.
        private static void SchedulePruneBatch()
        {
            if (pruneKeys == null)
            {
                if (infoCache.Count == 0)
                {
                    pruneCursor = 0;
                    return;
                }
                pruneKeys = new List<string>(infoCache.Keys);
                pruneCursor = 0;
            }
            if (pruneKeys.Count == 0)
            {
                pruneKeys = null;
                pruneCursor = 0;
                return;
            }
            pruneBatch.Clear();
            int count = StreamInfoCacheFile.TakePruneBatch(pruneKeys, ref pruneCursor,
                StreamInfoCacheFile.PruneBatchSize, pruneBatch);
            List<PruneCandidate> candidates = new List<PruneCandidate>(count);
            for (int i = 0; i < count; i++)
            {
                string key = pruneBatch[i];
                CachedStreamInfo cached;
                if (!infoCache.TryGetValue(key, out cached))
                {
                    continue;
                }
                if (cached == null || cached.Info == null)
                {
                    RemoveCachedEntryIfSame(key, cached);
                    continue;
                }
                candidates.Add(new PruneCandidate
                {
                    Path = key,
                    Length = cached.Length,
                    LastWriteTimeUtcTicks = cached.LastWriteTimeUtcTicks
                });
            }
            if (pruneCursor == 0)
            {
                pruneKeys = null;
            }
            if (candidates.Count == 0)
            {
                return;
            }
            try
            {
                pruneTask = Task.Run(() => CheckPruneEntriesInBackground(candidates));
            }
            catch (Exception e)
            {
                pruneTask = null;
                DisablePersistentCache("清理元数据缓存异常，已切换为纯内存模式: " + e.GetBaseException().Message);
            }
        }

        // Background thread: stats each snapshotted path and returns entries that are missing or
        // whose size/mtime no longer match the expected stamp.
        private static PruneCheckResult CheckPruneEntriesInBackground(List<PruneCandidate> candidates)
        {
            PruneCheckResult result = new PruneCheckResult();
            try
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    PruneCandidate candidate = candidates[i];
                    long length;
                    long lastWriteTicks;
                    if (!TryGetFileStamp(candidate.Path, out length, out lastWriteTicks)
                        || length != candidate.Length
                        || lastWriteTicks != candidate.LastWriteTimeUtcTicks)
                    {
                        result.InvalidEntries.Add(candidate);
                    }
                }
                return result;
            }
            catch (Exception e)
            {
                result.Exception = e;
                return result;
            }
        }

        // Main thread: removes entries invalidated by the completed background prune, relying on the
        // expected stamp so an entry refreshed meanwhile is kept.
        private static void ProcessPruneTask()
        {
            Task<PruneCheckResult> task = pruneTask;
            pruneTask = null;
            PruneCheckResult result;
            try
            {
                result = task.Result;
            }
            catch (Exception e)
            {
                DisablePersistentCache("清理元数据缓存异常，已切换为纯内存模式: " + e.GetBaseException().Message);
                return;
            }
            if (memoryOnly)
            {
                return;
            }
            if (result == null)
            {
                DisablePersistentCache("清理元数据缓存异常，已切换为纯内存模式: 裁剪任务未返回结果");
                return;
            }
            if (result.Exception != null)
            {
                DisablePersistentCache("清理元数据缓存异常，已切换为纯内存模式: " + result.Exception.Message);
                return;
            }
            if (result.InvalidEntries != null)
            {
                for (int i = 0; i < result.InvalidEntries.Count; i++)
                {
                    PruneCandidate candidate = result.InvalidEntries[i];
                    if (candidate != null)
                    {
                        RemoveCachedEntryIfStampMatches(candidate.Path, candidate.Length, candidate.LastWriteTimeUtcTicks);
                    }
                }
            }
            if (infoCache.Count == 0)
            {
                pruneCycleActive = false;
            }
        }

        // Switches to memory-only mode for the rest of the process and warns once.
        private static void DisablePersistentCache(string message)
        {
            if (memoryOnly)
            {
                return;
            }
            memoryOnly = true;
            dirty = false;
            saveTask = null;
            saveTaskPath = null;
            pruneTask = null;
            pruneKeys = null;
            pruneCursor = 0;
            pruneCycleActive = false;
            nextPruneTime = 0f;
            Plugin.LogWarning(message);
        }

        private static bool TryResolveCachePath(out string path)
        {
            path = null;
            string preferredRoot;
            try
            {
                preferredRoot = BepInEx.Paths.CachePath;
            }
            catch (Exception)
            {
                preferredRoot = null;
            }
            if (TryCreateCachePath(preferredRoot, out path))
            {
                return true;
            }
            string fallbackRoot;
            try
            {
                fallbackRoot = BepInEx.Paths.ConfigPath;
            }
            catch (Exception)
            {
                fallbackRoot = null;
            }
            return TryCreateCachePath(fallbackRoot, out path);
        }

        private static bool TryCreateCachePath(string root, out string path)
        {
            path = null;
            if (string.IsNullOrEmpty(root))
            {
                return false;
            }
            try
            {
                string directory = Path.Combine(root, PersistentCacheDirectoryName);
                Directory.CreateDirectory(directory);
                path = Path.Combine(directory, PersistentCacheFileName);
                return true;
            }
            catch (Exception)
            {
                path = null;
                return false;
            }
        }

        private static bool IsCacheReadAccessError(string error)
        {
            return error != null && error.StartsWith("failed to read cache:", StringComparison.Ordinal);
        }

        private static bool TryGetFileStamp(string path, out long length, out long lastWriteTicks)
        {
            length = 0;
            lastWriteTicks = 0;
            try
            {
                FileInfo fileInfo = new FileInfo(path);
                if (!fileInfo.Exists)
                {
                    return false;
                }
                length = fileInfo.Length;
                lastWriteTicks = fileInfo.LastWriteTimeUtc.Ticks;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Main thread: returns the source file path and stream info of a streaming clip.
        internal static bool TryGetClipInfo(AudioClip clip, out string path, out AudioStreamInfo info)
        {
            path = null;
            info = null;
            if (clip == null)
            {
                return false;
            }
            ClipState state;
            if (!states.TryGetValue(clip, out state) || state == null)
            {
                return false;
            }
            path = state.Path;
            info = state.Info;
            return !string.IsNullOrEmpty(path) && info != null;
        }

        // Main thread: creates a new streaming clip for the same file as the given clip. Returns
        // null for non-streaming clips, clips without state or when creation fails. The old clip
        // is left untouched for the caller to destroy.
        internal static AudioClip RecreateClip(AudioClip clip)
        {
            string path;
            AudioStreamInfo info;
            if (!TryGetClipInfo(clip, out path, out info))
            {
                return null;
            }
            return CreateStreamingClip(path, info);
        }

        // Main thread: forgets and destroys a streaming clip (used when replacing clips after an
        // audio reset).
        internal static void DestroyClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            ForgetClip(clip);
            try
            {
                UnityEngine.Object.Destroy(clip);
            }
            catch (Exception)
            {
            }
        }

        // Main thread: starts filling the clip's session in the background so the next playback
        // does not wait for the initial prefill. Returns false when the session cannot start.
        internal static bool PrewarmClip(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            ClipState state;
            if (!states.TryGetValue(clip, out state) || state == null || state.Player == null)
            {
                return false;
            }
            try
            {
                if (!state.Player.Prewarm())
                {
                    state.Prewarmed = false;
                    Plugin.LogSource?.LogError("流式播放预热失败: " + SafeClipName(clip) + ": " + state.Player.LastError);
                    return false;
                }
            }
            catch (Exception e)
            {
                state.Prewarmed = false;
                Plugin.LogSource?.LogError("流式播放预热失败: " + SafeClipName(clip) + ": " + e.Message);
                return false;
            }
            state.Prewarmed = true;
            state.ErrorLogged = false;
            return true;
        }

        // Main thread: clears the prewarmed flag of a clip without stopping its session.
        internal static void ClearPrewarm(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            ClipState state;
            if (states.TryGetValue(clip, out state) && state != null)
            {
                state.Prewarmed = false;
            }
        }

        // Main thread: called every frame. Stops sessions whose clip is no longer assigned to any
        // of the mod's long-form channels and logs the first playback error of each active session.
        internal static void ReleaseUnusedSessions()
        {
            if (states.Count == 0)
            {
                return;
            }
            foreach (KeyValuePair<AudioClip, ClipState> pair in states)
            {
                ClipState state = pair.Value;
                if (state == null || state.Player == null)
                {
                    continue;
                }
                if (!state.OutputLogged && state.Player.HasOutput)
                {
                    state.OutputLogged = true;
                    Plugin.LogInfo("流式播放已输出: " + SafeClipName(state.Clip));
                }
                if (!state.Player.IsActive)
                {
                    continue;
                }
                if (!state.ErrorLogged)
                {
                    string error = state.Player.LastError;
                    if (!string.IsNullOrEmpty(error))
                    {
                        state.ErrorLogged = true;
                        Plugin.LogSource?.LogError("流式播放错误: " + SafeClipName(state.Clip) + ": " + error);
                    }
                }
                if (state.Retained || state.Prewarmed)
                {
                    continue;
                }
                if (!IsAssignedToModSource(state.Clip) && !Plugin.IsClipPendingRetirement(state.Clip))
                {
                    state.Player.Stop();
                }
            }
        }

        // Main thread: stops the decoder session and drops the clip from the registry. Must be
        // called before destroying a streaming clip so no native callback outlives its delegates.
        internal static void ForgetClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            ClipState state;
            if (!states.TryGetValue(clip, out state))
            {
                return;
            }
            states.Remove(clip);
            if (state != null && state.Player != null)
            {
                try
                {
                    state.Player.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        internal static bool IsStreamingClip(AudioClip clip)
        {
            return clip != null && states.ContainsKey(clip);
        }

        private static bool IsAssignedToModSource(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            AudioSource source = Audio.menuMusicAudioSource;
            if (source != null && source.clip == clip)
            {
                return true;
            }
            source = Audio.soundtrackAudioSource;
            if (source != null && source.clip == clip)
            {
                return true;
            }
            source = Audio.spawnAudioSource;
            if (source != null && source.clip == clip)
            {
                return true;
            }
            source = Audio.combatAudioSource;
            if (source != null && source.clip == clip)
            {
                return true;
            }
            source = Audio.hideoutAudioSource;
            if (source != null && source.clip == clip)
            {
                return true;
            }
            return false;
        }

        private static string SafeClipName(AudioClip clip)
        {
            if (clip == null)
            {
                return "null";
            }
            try
            {
                return clip.name;
            }
            catch (Exception)
            {
                return "?";
            }
        }
    }
}
