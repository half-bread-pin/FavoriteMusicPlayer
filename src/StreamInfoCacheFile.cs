using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FavoriteMusicPlayer
{
    // One persisted audio probe result. Path is a normalized full path.
    internal sealed class StreamInfoCacheEntry
    {
        public string Path;
        public long FileLength;
        public long LastWriteTimeUtcTicks;
        public int Channels;
        public int SampleRate;
        public long TotalFrames;

        public StreamInfoCacheEntry Clone()
        {
            return new StreamInfoCacheEntry
            {
                Path = Path,
                FileLength = FileLength,
                LastWriteTimeUtcTicks = LastWriteTimeUtcTicks,
                Channels = Channels,
                SampleRate = SampleRate,
                TotalFrames = TotalFrames
            };
        }
    }

    // Little-endian binary cache of probed stream metadata with strict whole-file validation.
    internal static class StreamInfoCacheFile
    {
        public const string Magic = "FMPSCHE1";
        public const int FormatVersion = 1;
        public const int HeaderBytes = 16;
        public const int MaxEntryCount = 10000;
        public const int MaxFileBytes = 8 * 1024 * 1024;
        public const int MaxPathBytes = 4096;
        public const int MinChannels = 1;
        public const int MaxChannels = 64;
        public const int MinSampleRate = 1;
        public const int MaxSampleRate = 1000000;
        public const long MaxTotalFrames = int.MaxValue - 64;
        public const int PruneBatchSize = 200;

        private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes(Magic);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, true);

        // Normalizes a path to a full path; returns null when the input cannot be normalized.
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return null;
            }
            try
            {
                string full = Path.GetFullPath(path);
                return string.IsNullOrEmpty(full) ? null : full;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is System.Security.SecurityException)
            {
                return null;
            }
        }

        // Validates format constraints of a cache entry (path normalization is checked separately).
        public static bool IsValidEntry(StreamInfoCacheEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.Path))
            {
                return false;
            }
            if (entry.FileLength < 0 || entry.LastWriteTimeUtcTicks < 0)
            {
                return false;
            }
            if (entry.Channels < MinChannels || entry.Channels > MaxChannels)
            {
                return false;
            }
            if (entry.SampleRate < MinSampleRate || entry.SampleRate > MaxSampleRate)
            {
                return false;
            }
            if (entry.TotalFrames <= 0 || entry.TotalFrames > MaxTotalFrames)
            {
                return false;
            }
            return true;
        }

        // Parses cache bytes. All-or-nothing: on failure entries is null and error describes the cause.
        public static bool TryReadBytes(byte[] data, out Dictionary<string, StreamInfoCacheEntry> entries, out string error)
        {
            entries = null;
            error = null;
            if (data == null)
            {
                error = "cache data is null";
                return false;
            }
            if (data.Length < HeaderBytes)
            {
                error = "cache file is truncated (missing header)";
                return false;
            }
            if (data.Length > MaxFileBytes)
            {
                error = "cache file exceeds " + MaxFileBytes + " bytes";
                return false;
            }
            for (int i = 0; i < MagicBytes.Length; i++)
            {
                if (data[i] != MagicBytes[i])
                {
                    error = "cache magic mismatch";
                    return false;
                }
            }
            try
            {
                using (MemoryStream stream = new MemoryStream(data, false))
                using (BinaryReader reader = new BinaryReader(stream, Encoding.UTF8, true))
                {
                    stream.Position = MagicBytes.Length;
                    int version = reader.ReadInt32();
                    if (version != FormatVersion)
                    {
                        error = "unsupported cache format version " + version;
                        return false;
                    }
                    int count = reader.ReadInt32();
                    if (count < 0 || count > MaxEntryCount)
                    {
                        error = "invalid cache entry count " + count;
                        return false;
                    }
                    Dictionary<string, StreamInfoCacheEntry> loaded = new Dictionary<string, StreamInfoCacheEntry>(count, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < count; i++)
                    {
                        if (stream.Position >= data.Length)
                        {
                            error = "cache file is truncated at entry " + i;
                            return false;
                        }
                        int pathLength = reader.ReadInt32();
                        if (pathLength < 1 || pathLength > MaxPathBytes)
                        {
                            error = "invalid path length " + pathLength + " at entry " + i;
                            return false;
                        }
                        if (data.Length - stream.Position < pathLength)
                        {
                            error = "cache file is truncated in path at entry " + i;
                            return false;
                        }
                        byte[] pathBytes = reader.ReadBytes(pathLength);
                        if (pathBytes.Length != pathLength)
                        {
                            error = "cache file is truncated in path at entry " + i;
                            return false;
                        }
                        string rawPath;
                        try
                        {
                            rawPath = Utf8NoBom.GetString(pathBytes);
                        }
                        catch (DecoderFallbackException)
                        {
                            error = "invalid UTF-8 path at entry " + i;
                            return false;
                        }
                        string normalizedPath = NormalizePath(rawPath);
                        if (normalizedPath == null)
                        {
                            error = "invalid path at entry " + i;
                            return false;
                        }
                        if (Utf8NoBom.GetByteCount(normalizedPath) > MaxPathBytes)
                        {
                            error = "normalized path too long at entry " + i;
                            return false;
                        }
                        long fileLength = reader.ReadInt64();
                        if (fileLength < 0)
                        {
                            error = "invalid file length at entry " + i;
                            return false;
                        }
                        long lastWriteTicks = reader.ReadInt64();
                        if (lastWriteTicks < 0)
                        {
                            error = "invalid last write time at entry " + i;
                            return false;
                        }
                        int channels = reader.ReadInt32();
                        if (channels < MinChannels || channels > MaxChannels)
                        {
                            error = "invalid channels at entry " + i;
                            return false;
                        }
                        int sampleRate = reader.ReadInt32();
                        if (sampleRate < MinSampleRate || sampleRate > MaxSampleRate)
                        {
                            error = "invalid sample rate at entry " + i;
                            return false;
                        }
                        long totalFrames = reader.ReadInt64();
                        if (totalFrames <= 0 || totalFrames > MaxTotalFrames)
                        {
                            error = "invalid total frames at entry " + i;
                            return false;
                        }
                        // Later entries for the same normalized path replace earlier ones.
                        loaded[normalizedPath] = new StreamInfoCacheEntry
                        {
                            Path = normalizedPath,
                            FileLength = fileLength,
                            LastWriteTimeUtcTicks = lastWriteTicks,
                            Channels = channels,
                            SampleRate = sampleRate,
                            TotalFrames = totalFrames
                        };
                    }
                    if (stream.Position != data.Length)
                    {
                        error = "cache file has trailing bytes";
                        return false;
                    }
                    entries = loaded;
                    return true;
                }
            }
            catch (Exception ex) when (ex is EndOfStreamException || ex is IOException || ex is DecoderFallbackException || ex is ArgumentException)
            {
                error = "cache file is corrupt: " + ex.Message;
                return false;
            }
        }

        // Loads and validates a cache file. A missing file returns false with error == null;
        // a corrupt or unreadable file returns false with a non-null error.
        public static bool TryLoad(string filePath, out Dictionary<string, StreamInfoCacheEntry> entries, out string error)
        {
            entries = null;
            error = null;
            if (string.IsNullOrEmpty(filePath))
            {
                error = "cache path is empty";
                return false;
            }
            try
            {
                string fullPath = Path.GetFullPath(filePath);
                if (!File.Exists(fullPath))
                {
                    return false;
                }
                if (new FileInfo(fullPath).Length > MaxFileBytes)
                {
                    error = "cache file exceeds " + MaxFileBytes + " bytes";
                    return false;
                }
                byte[] data = File.ReadAllBytes(fullPath);
                return TryReadBytes(data, out entries, out error);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                error = "failed to read cache: " + ex.Message;
                return false;
            }
        }

        // Serializes entries into a valid cache image. Entries with invalid fields, invalid or
        // over-long paths, beyond MaxEntryCount, or beyond MaxFileBytes are skipped.
        public static bool TryWriteBytes(IEnumerable<StreamInfoCacheEntry> entries, out byte[] data, out int writtenCount, out int skippedCount, out string error)
        {
            data = null;
            writtenCount = 0;
            skippedCount = 0;
            error = null;
            try
            {
                using (MemoryStream stream = new MemoryStream())
                using (BinaryWriter writer = new BinaryWriter(stream, Utf8NoBom, true))
                {
                    writer.Write(MagicBytes);
                    writer.Write(FormatVersion);
                    writer.Write(0);
                    if (entries != null)
                    {
                        foreach (StreamInfoCacheEntry entry in entries)
                        {
                            if (writtenCount >= MaxEntryCount)
                            {
                                skippedCount++;
                                continue;
                            }
                            byte[] pathBytes = PrepareEntryPath(entry);
                            if (pathBytes == null)
                            {
                                skippedCount++;
                                continue;
                            }
                            long needed = stream.Length + 4L + pathBytes.Length + 8L + 8L + 4L + 4L + 8L;
                            if (needed > MaxFileBytes)
                            {
                                skippedCount++;
                                continue;
                            }
                            writer.Write(pathBytes.Length);
                            writer.Write(pathBytes);
                            writer.Write(entry.FileLength);
                            writer.Write(entry.LastWriteTimeUtcTicks);
                            writer.Write(entry.Channels);
                            writer.Write(entry.SampleRate);
                            writer.Write(entry.TotalFrames);
                            writtenCount++;
                        }
                    }
                    stream.Position = MagicBytes.Length + 4;
                    writer.Write(writtenCount);
                    writer.Flush();
                    data = stream.ToArray();
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is NotSupportedException || ex is EncoderFallbackException)
            {
                data = null;
                writtenCount = 0;
                skippedCount = 0;
                error = "failed to serialize cache: " + ex.Message;
                return false;
            }
        }

        // Atomically writes the cache file through a same-directory temp file and move.
        // On failure the existing file and directory are left untouched and the temp file is removed.
        public static bool TrySave(string filePath, IEnumerable<StreamInfoCacheEntry> entries, out int writtenCount, out int skippedCount, out string error, Action<string> beforeCommit = null)
        {
            writtenCount = 0;
            skippedCount = 0;
            error = null;
            if (string.IsNullOrEmpty(filePath))
            {
                error = "cache path is empty";
                return false;
            }
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(filePath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is System.Security.SecurityException)
            {
                error = "invalid cache path: " + ex.Message;
                return false;
            }
            if (!TryWriteBytes(entries, out byte[] data, out int written, out int skipped, out error))
            {
                return false;
            }
            writtenCount = written;
            skippedCount = skipped;
            string directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(directory))
            {
                directory = ".";
            }
            string tempPath = fullPath + ".tmp-" + Environment.ProcessId;
            try
            {
                Directory.CreateDirectory(directory);
                using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                if (beforeCommit != null)
                {
                    beforeCommit(tempPath);
                }
                CommitTempFile(tempPath, fullPath);
                return true;
            }
            catch (Exception ex)
            {
                writtenCount = 0;
                skippedCount = 0;
                error = "failed to save cache: " + ex.Message;
                return false;
            }
            finally
            {
                TryDeleteFile(tempPath);
            }
        }

        // Copies up to batchSize keys starting at cursor into batch and advances cursor,
        // wrapping to 0 at the end. Returns the number of keys copied.
        public static int TakePruneBatch(IList<string> keys, ref int cursor, int batchSize, List<string> batch)
        {
            if (batch == null)
            {
                return 0;
            }
            batch.Clear();
            if (keys == null || keys.Count == 0 || batchSize <= 0)
            {
                cursor = 0;
                return 0;
            }
            if (cursor < 0 || cursor >= keys.Count)
            {
                cursor = 0;
            }
            int count = Math.Min(batchSize, keys.Count - cursor);
            for (int i = 0; i < count; i++)
            {
                batch.Add(keys[cursor + i]);
            }
            cursor += count;
            if (cursor >= keys.Count)
            {
                cursor = 0;
            }
            return count;
        }

        private static byte[] PrepareEntryPath(StreamInfoCacheEntry entry)
        {
            if (!IsValidEntry(entry))
            {
                return null;
            }
            string normalizedPath = NormalizePath(entry.Path);
            if (normalizedPath == null)
            {
                return null;
            }
            byte[] pathBytes;
            try
            {
                pathBytes = Utf8NoBom.GetBytes(normalizedPath);
            }
            catch (EncoderFallbackException)
            {
                return null;
            }
            if (pathBytes.Length < 1 || pathBytes.Length > MaxPathBytes)
            {
                return null;
            }
            return pathBytes;
        }

        private static void CommitTempFile(string tempPath, string fullPath)
        {
            try
            {
                File.Move(tempPath, fullPath, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (!File.Exists(fullPath))
                {
                    throw;
                }
                File.Replace(tempPath, fullPath, null);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
