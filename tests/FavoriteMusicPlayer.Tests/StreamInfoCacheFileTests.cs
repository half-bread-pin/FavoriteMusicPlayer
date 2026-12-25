using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FavoriteMusicPlayer.Tests
{
    internal static class StreamInfoCacheFileTests
    {
        public static void RunAll()
        {
            Run("empty cache roundtrip", EmptyRoundtrip);
            Run("single entry roundtrip and byte layout", SingleRoundtrip);
            Run("boundary field values roundtrip", BoundaryValues);
            Run("many entries roundtrip", ManyRoundtrip);
            Run("UTF-8 Chinese paths roundtrip", Utf8Paths);
            Run("path normalization rules", Normalization);
            Run("duplicate path last valid entry wins", DuplicateLastWins);
            Run("magic mismatch rejected", MagicMismatch);
            Run("version mismatch rejected", VersionMismatch);
            Run("invalid entry count rejected", InvalidEntryCount);
            Run("empty, truncated and trailing data rejected", TruncatedAndTrailing);
            Run("invalid entry fields rejected", InvalidFields);
            Run("over-long path skipped on save while others persist", OverlongPathSkipped);
            Run("normalized over-long path rejected on load", NormalizedOverlongPathRejectedOnLoad);
            Run("normalized over-long path skipped on save while others persist", NormalizedOverlongPathSkippedOnSave);
            Run("invalid field entries skipped on save while others persist", InvalidFieldEntriesSkippedOnSave);
            Run("normalized 4096-byte path accepted on save, 4097-byte skipped", NormalizedMaxPathLengthAcceptedOnSave);
            Run("entry limit 10000 on save and load", EntryLimit);
            Run("8 MiB file size cap", FileSizeCap);
            Run("save overwrites, creates directories and cleans temp files", SaveOverwriteAndCleanup);
            Run("failed atomic save preserves old file and removes temp", AtomicFailurePreservesOld);
            Run("save target directory fails cleanly", SaveTargetIsDirectory);
            Run("missing and corrupt files on disk", LoadFromDisk);
            Run("locked cache file reports read failure on load", LoadLockedFileReportsReadFailure);
            Run("null inputs handled", NullInputs);
            Run("incremental prune batch cursor covers all keys", PruneBatchCursor);
        }

        private static void Run(string name, Action test)
        {
            Program.Run("cache: " + name, test);
        }

        private static StreamInfoCacheEntry Entry(string path, long fileLength = 1000, long ticks = 638000000000000000L, int channels = 2, int sampleRate = 48000, long totalFrames = 48000)
        {
            return new StreamInfoCacheEntry
            {
                Path = path,
                FileLength = fileLength,
                LastWriteTimeUtcTicks = ticks,
                Channels = channels,
                SampleRate = sampleRate,
                TotalFrames = totalFrames
            };
        }

        private static string NewTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fmp-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void DeleteTempDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch (Exception)
            {
            }
        }

        private static byte[] BuildRaw(int version, int count, Action<BinaryWriter> writeEntries)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream, new UTF8Encoding(false, true), true))
            {
                writer.Write(Encoding.ASCII.GetBytes("FMPSCHE1"));
                writer.Write(version);
                writer.Write(count);
                if (writeEntries != null)
                {
                    writeEntries(writer);
                }
                writer.Flush();
                return stream.ToArray();
            }
        }

        private static void WriteRawEntry(BinaryWriter writer, byte[] pathBytes, long fileLength, long ticks, int channels, int sampleRate, long totalFrames)
        {
            writer.Write(pathBytes.Length);
            writer.Write(pathBytes);
            writer.Write(fileLength);
            writer.Write(ticks);
            writer.Write(channels);
            writer.Write(sampleRate);
            writer.Write(totalFrames);
        }

        private static void WriteRawEntry(BinaryWriter writer, string path, long fileLength = 1000, long ticks = 100, int channels = 2, int sampleRate = 44100, long totalFrames = 1000)
        {
            WriteRawEntry(writer, Encoding.UTF8.GetBytes(path), fileLength, ticks, channels, sampleRate, totalFrames);
        }

        private static byte[] BuildSingleRaw(string path, long fileLength = 1000, long ticks = 100, int channels = 2, int sampleRate = 44100, long totalFrames = 1000)
        {
            return BuildRaw(1, 1, writer => WriteRawEntry(writer, path, fileLength, ticks, channels, sampleRate, totalFrames));
        }

        private static byte[] BuildRawWithDeclaredPathLength(int declaredLength, byte[] pathBytes, long fileLength = 1000, long ticks = 100, int channels = 2, int sampleRate = 44100, long totalFrames = 1000)
        {
            return BuildRaw(1, 1, writer =>
            {
                writer.Write(declaredLength);
                if (pathBytes != null)
                {
                    writer.Write(pathBytes);
                }
                writer.Write(fileLength);
                writer.Write(ticks);
                writer.Write(channels);
                writer.Write(sampleRate);
                writer.Write(totalFrames);
            });
        }

        private static byte[] Concat(byte[] first, byte[] second)
        {
            byte[] result = new byte[first.Length + second.Length];
            Buffer.BlockCopy(first, 0, result, 0, first.Length);
            Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
            return result;
        }

        private static bool ContainsSequence(byte[] haystack, byte[] needle)
        {
            if (needle.Length == 0)
            {
                return true;
            }
            for (int i = 0; i <= haystack.Length - needle.Length; i++)
            {
                bool match = true;
                for (int j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    return true;
                }
            }
            return false;
        }

        private static void AssertFails(byte[] data, string name)
        {
            bool ok = StreamInfoCacheFile.TryReadBytes(data, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
            Assert.False(ok, name + " should be rejected");
            Assert.Null(entries, name + " must not return partial entries");
            Assert.NotNull(error, name + " should report an error");
        }

        private static void EmptyRoundtrip()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                bool saved = StreamInfoCacheFile.TrySave(file, new List<StreamInfoCacheEntry>(), out int written, out int skipped, out string error);
                Assert.True(saved, "save empty failed: " + error);
                Assert.Equal(0, written, "empty written count");
                Assert.Equal(0, skipped, "empty skipped count");
                Assert.Null(error, "empty save error");

                byte[] bytes = File.ReadAllBytes(file);
                Assert.Equal(16, bytes.Length, "empty cache is header only");
                Assert.Equal("FMPSCHE1", Encoding.ASCII.GetString(bytes, 0, 8), "magic");
                Assert.Equal(1, BitConverter.ToInt32(bytes, 8), "format version");
                Assert.Equal(0, BitConverter.ToInt32(bytes, 12), "entry count");

                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load empty failed: " + error);
                Assert.NotNull(entries, "empty load dictionary");
                Assert.Equal(0, entries.Count, "empty load count");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void SingleRoundtrip()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string path = Path.Combine(dir, "track.wav");
                string normalized = Path.GetFullPath(path);
                StreamInfoCacheEntry entry = Entry(normalized, 123456789L, 638123456789012345L, 2, 48000, 987654321L);
                bool saved = StreamInfoCacheFile.TrySave(file, new[] { entry }, out int written, out int skipped, out string error);
                Assert.True(saved, "save single failed: " + error);
                Assert.Equal(1, written, "single written");
                Assert.Equal(0, skipped, "single skipped");

                byte[] bytes = File.ReadAllBytes(file);
                Assert.Equal("FMPSCHE1", Encoding.ASCII.GetString(bytes, 0, 8), "magic");
                Assert.Equal(1, BitConverter.ToInt32(bytes, 8), "version little-endian");
                Assert.Equal(1, BitConverter.ToInt32(bytes, 12), "count little-endian");
                byte[] pathBytes = Encoding.UTF8.GetBytes(normalized);
                Assert.Equal(pathBytes.Length, BitConverter.ToInt32(bytes, 16), "path byte length little-endian");
                byte[] storedPath = new byte[pathBytes.Length];
                Buffer.BlockCopy(bytes, 20, storedPath, 0, pathBytes.Length);
                Assert.Equal(normalized, Encoding.UTF8.GetString(storedPath), "stored path bytes");
                int offset = 20 + pathBytes.Length;
                Assert.Equal(entry.FileLength, BitConverter.ToInt64(bytes, offset), "file length");
                Assert.Equal(entry.LastWriteTimeUtcTicks, BitConverter.ToInt64(bytes, offset + 8), "last write ticks");
                Assert.Equal(entry.Channels, BitConverter.ToInt32(bytes, offset + 16), "channels");
                Assert.Equal(entry.SampleRate, BitConverter.ToInt32(bytes, offset + 20), "sample rate");
                Assert.Equal(entry.TotalFrames, BitConverter.ToInt64(bytes, offset + 24), "total frames");
                Assert.Equal(offset + 32, bytes.Length, "single entry exact file size");

                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load single failed: " + error);
                Assert.Equal(1, entries.Count, "single loaded count");
                Assert.True(entries.TryGetValue(normalized, out StreamInfoCacheEntry got), "normalized path key");
                Assert.Equal(normalized, got.Path, "loaded path");
                Assert.Equal(entry.FileLength, got.FileLength, "loaded file length");
                Assert.Equal(entry.LastWriteTimeUtcTicks, got.LastWriteTimeUtcTicks, "loaded ticks");
                Assert.Equal(entry.Channels, got.Channels, "loaded channels");
                Assert.Equal(entry.SampleRate, got.SampleRate, "loaded sample rate");
                Assert.Equal(entry.TotalFrames, got.TotalFrames, "loaded total frames");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void BoundaryValues()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string minPath = Path.Combine(dir, "min.wav");
                string maxPath = Path.Combine(dir, "max.wav");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(minPath, 0, 0, 1, 1, 1),
                    Entry(maxPath, long.MaxValue / 4, 1, 64, 1000000, (long)int.MaxValue - 64)
                };
                Assert.True(StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error), "save boundary failed: " + error);
                Assert.Equal(2, written, "boundary written");
                Assert.Equal(0, skipped, "boundary skipped");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load boundary failed: " + error);
                Assert.Equal(2, entries.Count, "boundary loaded count");
                StreamInfoCacheEntry min = entries[Path.GetFullPath(minPath)];
                Assert.Equal(0L, min.FileLength, "min file length");
                Assert.Equal(0L, min.LastWriteTimeUtcTicks, "min ticks");
                Assert.Equal(1, min.Channels, "min channels");
                Assert.Equal(1, min.SampleRate, "min sample rate");
                Assert.Equal(1L, min.TotalFrames, "min total frames");
                StreamInfoCacheEntry max = entries[Path.GetFullPath(maxPath)];
                Assert.Equal(64, max.Channels, "max channels");
                Assert.Equal(1000000, max.SampleRate, "max sample rate");
                Assert.Equal((long)int.MaxValue - 64, max.TotalFrames, "max total frames");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void ManyRoundtrip()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>();
                for (int i = 0; i < 500; i++)
                {
                    list.Add(Entry(Path.Combine(dir, "track_" + i.ToString("D4") + ".wav"), 1000 + i, 100 + i, 1 + (i % 8), 8000 + i * 10, 100 + i));
                }
                Assert.True(StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error), "save many failed: " + error);
                Assert.Equal(500, written, "many written");
                Assert.Equal(0, skipped, "many skipped");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load many failed: " + error);
                Assert.Equal(500, entries.Count, "many loaded count");
                for (int i = 0; i < 500; i++)
                {
                    string key = Path.GetFullPath(list[i].Path);
                    Assert.True(entries.TryGetValue(key, out StreamInfoCacheEntry got), "missing entry " + i);
                    Assert.Equal(list[i].FileLength, got.FileLength, "file length " + i);
                    Assert.Equal(list[i].Channels, got.Channels, "channels " + i);
                    Assert.Equal(list[i].SampleRate, got.SampleRate, "sample rate " + i);
                    Assert.Equal(list[i].TotalFrames, got.TotalFrames, "total frames " + i);
                }
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void Utf8Paths()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string chinese = Path.Combine(dir, "音乐目录", "歌曲-测试.wav");
                string emoji = Path.Combine(dir, "音乐目录", "😀.flac");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(chinese, 111, 222, 2, 44100, 333),
                    Entry(emoji, 444, 555, 1, 48000, 666)
                };
                Assert.True(StreamInfoCacheFile.TrySave(file, list, out int written, out _, out string error), "save utf8 failed: " + error);
                Assert.Equal(2, written, "utf8 written");
                byte[] fileBytes = File.ReadAllBytes(file);
                string normalizedChinese = Path.GetFullPath(chinese);
                string normalizedEmoji = Path.GetFullPath(emoji);
                Assert.True(ContainsSequence(fileBytes, Encoding.UTF8.GetBytes(normalizedChinese)), "file must store UTF-8 Chinese path");
                Assert.True(ContainsSequence(fileBytes, Encoding.UTF8.GetBytes(normalizedEmoji)), "file must store UTF-8 emoji path");
                Assert.True(Encoding.UTF8.GetByteCount(normalizedChinese) > normalizedChinese.Length, "Chinese path uses multi-byte UTF-8");

                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load utf8 failed: " + error);
                Assert.Equal(2, entries.Count, "utf8 loaded count");
                Assert.True(entries.ContainsKey(normalizedChinese), "Chinese path key");
                Assert.True(entries.ContainsKey(normalizedEmoji), "emoji path key");
                Assert.Equal(normalizedChinese, entries[normalizedChinese].Path, "Chinese path preserved");
                Assert.Equal(444L, entries[normalizedEmoji].FileLength, "emoji entry fields");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void Normalization()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string rawPath = Path.Combine(dir, "sub", "..", "normalized.wav");
                string expected = Path.GetFullPath(Path.Combine(dir, "normalized.wav"));
                string slashPath = Path.Combine(dir, "slash.wav").Replace('\\', '/');
                string expectedSlash = Path.GetFullPath(slashPath);

                Assert.Null(StreamInfoCacheFile.NormalizePath(null), "null path normalizes to null");
                Assert.Null(StreamInfoCacheFile.NormalizePath(""), "empty path normalizes to null");
                Assert.Null(StreamInfoCacheFile.NormalizePath("bad\0path.wav"), "NUL path normalizes to null");
                Assert.Equal(expected, StreamInfoCacheFile.NormalizePath(rawPath), "relative segments normalized");

                Assert.True(StreamInfoCacheFile.TrySave(file, new[] { Entry(rawPath, 10, 20, 2, 44100, 30), Entry(slashPath, 11, 21, 2, 44100, 31) }, out int written, out _, out string error), "save normalization failed: " + error);
                Assert.Equal(2, written, "normalization written");
                byte[] fileBytes = File.ReadAllBytes(file);
                Assert.False(ContainsSequence(fileBytes, Encoding.UTF8.GetBytes("sub" + Path.DirectorySeparatorChar + "..")), "saved path must not contain relative segments");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load normalization failed: " + error);
                Assert.Equal(2, entries.Count, "normalization loaded count");
                Assert.True(entries.ContainsKey(expected), "relative path stored under normalized key");
                Assert.Equal(expected, entries[expected].Path, "relative path normalized on load");
                Assert.False(entries.ContainsKey(rawPath), "raw relative key must not exist");
                Assert.True(entries.ContainsKey(expectedSlash), "slash path stored under normalized key");
                Assert.Equal(expectedSlash, entries[expectedSlash].Path, "slash path normalized on load");

                Assert.True(StreamInfoCacheFile.IsValidEntry(Entry(expected)), "valid entry accepted");
                Assert.False(StreamInfoCacheFile.IsValidEntry(null), "null entry invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry("")), "empty path entry invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, fileLength: -1)), "negative file length invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, ticks: -1)), "negative ticks invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, channels: 0)), "channels 0 invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, channels: 65)), "channels 65 invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, sampleRate: 0)), "sampleRate 0 invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, sampleRate: 1000001)), "sampleRate over max invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, totalFrames: 0)), "totalFrames 0 invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, totalFrames: -5)), "negative totalFrames invalid");
                Assert.False(StreamInfoCacheFile.IsValidEntry(Entry(expected, totalFrames: (long)int.MaxValue - 63)), "totalFrames over max invalid");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void DuplicateLastWins()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string firstPath = Path.Combine(dir, "Duplicate.wav");
                string secondPath = Path.Combine(dir, "duplicate.WAV");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(firstPath, 111, 111, 1, 8000, 111),
                    Entry(secondPath, 222, 222, 2, 16000, 222)
                };
                Assert.True(StreamInfoCacheFile.TrySave(file, list, out int written, out _, out string error), "save duplicate failed: " + error);
                Assert.Equal(2, written, "duplicate written");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load duplicate failed: " + error);
                Assert.Equal(1, entries.Count, "case-insensitive duplicate collapses to one entry");
                Assert.True(entries.ContainsKey(firstPath), "lookup by first case variant");
                Assert.True(entries.ContainsKey(secondPath), "lookup by second case variant");
                StreamInfoCacheEntry got = entries[firstPath];
                Assert.Equal(222L, got.FileLength, "last valid entry file length wins");
                Assert.Equal(222L, got.LastWriteTimeUtcTicks, "last valid entry ticks wins");
                Assert.Equal(2, got.Channels, "last valid entry channels wins");
                Assert.Equal(16000, got.SampleRate, "last valid entry sample rate wins");
                Assert.Equal(222L, got.TotalFrames, "last valid entry total frames wins");
                Assert.Equal(Path.GetFullPath(secondPath), got.Path, "last valid entry path wins");

                byte[] raw = BuildRaw(1, 3, writer =>
                {
                    WriteRawEntry(writer, firstPath, 10, 10, 1, 8000, 10);
                    WriteRawEntry(writer, firstPath, 20, 20, 2, 16000, 20);
                    WriteRawEntry(writer, firstPath, 30, 30, 3, 32000, 30);
                });
                Assert.True(StreamInfoCacheFile.TryReadBytes(raw, out Dictionary<string, StreamInfoCacheEntry> rawEntries, out error), "raw duplicate load failed: " + error);
                Assert.Equal(1, rawEntries.Count, "raw duplicate count");
                Assert.Equal(30L, rawEntries[firstPath].FileLength, "raw last entry wins");
                Assert.Equal(3, rawEntries[firstPath].Channels, "raw last entry channels");
                Assert.Equal(30L, rawEntries[firstPath].TotalFrames, "raw last entry frames");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void MagicMismatch()
        {
            string dir = NewTempDir();
            try
            {
                byte[] valid = BuildRaw(1, 0, null);
                byte[] badFirst = (byte[])valid.Clone();
                badFirst[0] = (byte)'X';
                AssertFails(badFirst, "wrong magic first byte");
                byte[] badLast = (byte[])valid.Clone();
                badLast[7] = (byte)'2';
                AssertFails(badLast, "wrong magic last byte");
                byte[] zeros = new byte[16];
                AssertFails(zeros, "zero header");

                string file = Path.Combine(dir, "bad.dat");
                File.WriteAllBytes(file, badFirst);
                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.False(loaded, "corrupt magic on disk must fail");
                Assert.Null(entries, "no entries on disk magic mismatch");
                Assert.NotNull(error, "disk magic mismatch error");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void VersionMismatch()
        {
            string dir = NewTempDir();
            try
            {
                string path = Path.Combine(dir, "a.wav");
                AssertFails(MutateVersion(BuildSingleRaw(path), 2), "version 2");
                AssertFails(BuildRaw(0, 1, writer => WriteRawEntry(writer, path)), "version 0");
                AssertFails(BuildRaw(-1, 1, writer => WriteRawEntry(writer, path)), "version -1");
                AssertFails(BuildRaw(99, 0, null), "version 99 empty");

                string file = Path.Combine(dir, "version.dat");
                File.WriteAllBytes(file, BuildRaw(2, 1, writer => WriteRawEntry(writer, path)));
                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.False(loaded, "version mismatch on disk must fail");
                Assert.Null(entries, "no entries on version mismatch");
                Assert.NotNull(error, "version mismatch error");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static byte[] MutateVersion(byte[] data, int version)
        {
            byte[] copy = (byte[])data.Clone();
            byte[] versionBytes = BitConverter.GetBytes(version);
            Buffer.BlockCopy(versionBytes, 0, copy, 8, 4);
            return copy;
        }

        private static void InvalidEntryCount()
        {
            string dir = NewTempDir();
            try
            {
                string path = Path.Combine(dir, "a.wav");
                AssertFails(BuildRaw(1, -1, null), "negative entry count");
                AssertFails(BuildRaw(1, 10001, null), "entry count over 10000");
                AssertFails(BuildRaw(1, int.MaxValue, null), "entry count int.MaxValue");
                AssertFails(BuildRaw(1, 1, null), "count 1 without entry");
                AssertFails(BuildRaw(1, 2, writer => WriteRawEntry(writer, path)), "count 2 with one entry");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void TruncatedAndTrailing()
        {
            string dir = NewTempDir();
            try
            {
                string p1 = Path.Combine(dir, "first.wav");
                string p2 = Path.Combine(dir, "second.wav");
                byte[] valid = BuildRaw(1, 2, writer =>
                {
                    WriteRawEntry(writer, p1, 10, 20, 2, 44100, 30);
                    WriteRawEntry(writer, p2, 40, 50, 1, 48000, 60);
                });

                AssertFails(new byte[0], "empty bytes");
                AssertFails(new byte[7], "shorter than magic");
                AssertFails(new byte[15], "shorter than header");
                AssertFails(new byte[16], "header only with zeroed magic");
                AssertFails(Concat(Encoding.ASCII.GetBytes("FMPSCHE1"), new byte[8]), "magic only header invalid");

                int[] cuts = new int[] { 1, 7, 8, 11, 12, 15, 16, 17, 19, 20, 24, valid.Length / 2, valid.Length - 1 };
                foreach (int cut in cuts)
                {
                    byte[] prefix = new byte[cut];
                    Buffer.BlockCopy(valid, 0, prefix, 0, cut);
                    AssertFails(prefix, "truncated at " + cut);
                }

                AssertFails(Concat(valid, new byte[] { 0 }), "one trailing byte");
                AssertFails(Concat(valid, new byte[] { 1, 2, 3, 4 }), "four trailing bytes");
                Assert.True(StreamInfoCacheFile.TryReadBytes(valid, out Dictionary<string, StreamInfoCacheEntry> entries, out string error), "original valid bytes still load: " + error);
                Assert.Equal(2, entries.Count, "original entries count");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void InvalidFields()
        {
            string dir = NewTempDir();
            try
            {
                string path = Path.Combine(dir, "valid.wav");
                List<KeyValuePair<string, byte[]>> cases = new List<KeyValuePair<string, byte[]>>
                {
                    Case("channels 0", BuildSingleRaw(path, channels: 0)),
                    Case("channels -1", BuildSingleRaw(path, channels: -1)),
                    Case("channels 65", BuildSingleRaw(path, channels: 65)),
                    Case("sampleRate 0", BuildSingleRaw(path, sampleRate: 0)),
                    Case("sampleRate -1", BuildSingleRaw(path, sampleRate: -1)),
                    Case("sampleRate 1000001", BuildSingleRaw(path, sampleRate: 1000001)),
                    Case("totalFrames 0", BuildSingleRaw(path, totalFrames: 0)),
                    Case("totalFrames -5", BuildSingleRaw(path, totalFrames: -5)),
                    Case("totalFrames over max", BuildSingleRaw(path, totalFrames: (long)int.MaxValue - 63)),
                    Case("fileLength -1", BuildSingleRaw(path, fileLength: -1)),
                    Case("ticks -1", BuildSingleRaw(path, ticks: -1)),
                    Case("path length 0", BuildRawWithDeclaredPathLength(0, Array.Empty<byte>())),
                    Case("path length -1", BuildRawWithDeclaredPathLength(-1, Array.Empty<byte>())),
                    Case("path length 4097", BuildRawWithDeclaredPathLength(4097, Encoding.ASCII.GetBytes(new string('a', 4097)))),
                    Case("path length beyond remaining", BuildRaw(1, 1, writer =>
                    {
                        writer.Write(100);
                        writer.Write(new byte[] { 1, 2, 3, 4, 5 });
                    })),
                    Case("invalid UTF-8 path", BuildRaw(1, 1, writer => WriteRawEntry(writer, new byte[] { 0xFF, 0xFE, 0xFD }, 100, 100, 2, 44100, 100))),
                    Case("NUL path", BuildSingleRaw("bad\0path.wav")),
                    Case("empty path string", BuildSingleRaw("")),
                    Case("truncated fields", BuildRaw(1, 1, writer =>
                    {
                        byte[] pathBytes = Encoding.UTF8.GetBytes(path);
                        writer.Write(pathBytes.Length);
                        writer.Write(pathBytes);
                        writer.Write(1L);
                    }))
                };
                foreach (KeyValuePair<string, byte[]> item in cases)
                {
                    AssertFails(item.Value, item.Key);
                }

                string maxPath = "C:\\" + new string('a', 4089) + ".wav";
                Assert.Equal(4096, Encoding.UTF8.GetByteCount(maxPath), "boundary path byte length");
                byte[] maxPathData = BuildSingleRaw(maxPath, 10, 20, 2, 44100, 30);
                Assert.True(StreamInfoCacheFile.TryReadBytes(maxPathData, out Dictionary<string, StreamInfoCacheEntry> maxEntries, out string maxError), "4096-byte path accepted: " + maxError);
                Assert.Equal(1, maxEntries.Count, "4096-byte path entry loaded");
                Assert.Equal(Path.GetFullPath(maxPath), maxEntries[Path.GetFullPath(maxPath)].Path, "4096-byte path normalized");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static KeyValuePair<string, byte[]> Case(string name, byte[] data)
        {
            return new KeyValuePair<string, byte[]>(name, data);
        }

        private static void OverlongPathSkipped()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string valid1 = Path.Combine(dir, "first.wav");
                string overlong = "C:\\" + new string('a', 5000) + ".wav";
                string empty = "";
                string valid2 = Path.Combine(dir, "second.wav");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(valid1, 11, 12, 1, 8000, 13),
                    Entry(overlong, 21, 22, 2, 16000, 23),
                    Entry(empty, 31, 32, 2, 32000, 33),
                    Entry(valid2, 41, 42, 2, 44100, 43)
                };
                bool saved = StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error);
                Assert.True(saved, "save with over-long path must succeed: " + error);
                Assert.Equal(2, written, "only valid entries written");
                Assert.Equal(2, skipped, "over-long and invalid path entries skipped");
                Assert.Null(error, "skipping entries is not a save failure");

                byte[] fileBytes = File.ReadAllBytes(file);
                Assert.False(ContainsSequence(fileBytes, Encoding.ASCII.GetBytes(new string('a', 5000))), "over-long path must not be written");
                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load after skipped entries failed: " + error);
                Assert.Equal(2, entries.Count, "other entries persisted");
                Assert.True(entries.ContainsKey(Path.GetFullPath(valid1)), "first valid persisted");
                Assert.True(entries.ContainsKey(Path.GetFullPath(valid2)), "second valid persisted");
                Assert.Equal(11L, entries[Path.GetFullPath(valid1)].FileLength, "first valid fields");
                Assert.Equal(41L, entries[Path.GetFullPath(valid2)].FileLength, "second valid fields");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        // Relative path whose raw UTF-8 bytes fit MaxPathBytes but whose normalized full path
        // exceeds it once NormalizePath resolves it against the current directory.
        private static string RelativePathExceedingNormalizedLimit()
        {
            const string suffix = ".wav";
            string relative = new string('a', StreamInfoCacheFile.MaxPathBytes - suffix.Length) + suffix;
            Assert.Equal(StreamInfoCacheFile.MaxPathBytes, Encoding.UTF8.GetByteCount(relative), "raw path fits byte limit");
            string normalized = StreamInfoCacheFile.NormalizePath(relative);
            Assert.NotNull(normalized, "relative path normalizes");
            Assert.True(Encoding.UTF8.GetByteCount(normalized) > StreamInfoCacheFile.MaxPathBytes, "normalized path exceeds byte limit");
            return relative;
        }

        private static void NormalizedOverlongPathRejectedOnLoad()
        {
            string dir = NewTempDir();
            string originalCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = dir;
                string relative = RelativePathExceedingNormalizedLimit();
                byte[] data = BuildSingleRaw(relative, 1000, 100, 2, 44100, 1000);

                bool read = StreamInfoCacheFile.TryReadBytes(data, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.False(read, "normalized over-long path must be rejected");
                Assert.Null(entries, "normalized over-long path must not return partial entries");
                Assert.NotNull(error, "normalized over-long path should report an error");
                Assert.True(error.Contains("normalized path too long at entry 0"), "read error identifies normalized path limit: " + error);

                string file = Path.Combine(dir, "stream-info-cache.dat");
                File.WriteAllBytes(file, data);
                bool loaded = StreamInfoCacheFile.TryLoad(file, out entries, out error);
                Assert.False(loaded, "normalized over-long path on disk must fail");
                Assert.Null(entries, "normalized over-long file must not return partial entries");
                Assert.NotNull(error, "normalized over-long file should report an error");
                Assert.True(error.Contains("normalized path too long at entry 0"), "load error identifies normalized path limit: " + error);
            }
            finally
            {
                Environment.CurrentDirectory = originalCwd;
                DeleteTempDir(dir);
            }
        }

        private static void NormalizedOverlongPathSkippedOnSave()
        {
            string dir = NewTempDir();
            string originalCwd = Environment.CurrentDirectory;
            try
            {
                Environment.CurrentDirectory = dir;
                string relative = RelativePathExceedingNormalizedLimit();
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string keep1 = Path.Combine(dir, "first.wav");
                string keep2 = Path.Combine(dir, "second.wav");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(keep1, 11, 12, 1, 8000, 13),
                    Entry(relative, 21, 22, 2, 16000, 23),
                    Entry(keep2, 31, 32, 2, 44100, 33)
                };

                bool saved = StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error);
                Assert.True(saved, "save with normalized over-long path must succeed: " + error);
                Assert.Equal(2, written, "only valid entries written");
                Assert.Equal(1, skipped, "normalized over-long path skipped");
                Assert.Null(error, "skipping normalized over-long path is not a save failure");

                byte[] fileBytes = File.ReadAllBytes(file);
                Assert.False(ContainsSequence(fileBytes, Encoding.ASCII.GetBytes(new string('a', 100))), "normalized over-long path must not be written");
                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load after skipped normalized over-long path failed: " + error);
                Assert.Equal(2, entries.Count, "valid entries persisted");
                Assert.False(entries.ContainsKey(StreamInfoCacheFile.NormalizePath(relative)), "normalized over-long path not persisted");
                string key1 = Path.GetFullPath(keep1);
                string key2 = Path.GetFullPath(keep2);
                Assert.True(entries.ContainsKey(key1), "first valid entry persisted");
                Assert.True(entries.ContainsKey(key2), "second valid entry persisted");
                Assert.Equal(11L, entries[key1].FileLength, "first valid entry fields");
                Assert.Equal(31L, entries[key2].FileLength, "second valid entry fields");
            }
            finally
            {
                Environment.CurrentDirectory = originalCwd;
                DeleteTempDir(dir);
            }
        }

        private static void InvalidFieldEntriesSkippedOnSave()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string valid1 = Path.Combine(dir, "first.wav");
                string valid2 = Path.Combine(dir, "second.wav");
                string invalidChannels0 = Path.Combine(dir, "invalid_channels0.wav");
                string invalidChannels65 = Path.Combine(dir, "invalid_channels65.wav");
                string invalidSampleRate0 = Path.Combine(dir, "invalid_samplerate0.wav");
                string invalidSampleRateOver = Path.Combine(dir, "invalid_samplerate_over.wav");
                string invalidTotalFrames0 = Path.Combine(dir, "invalid_totalframes0.wav");
                string invalidTotalFramesOver = Path.Combine(dir, "invalid_totalframes_over.wav");
                string invalidFileLength = Path.Combine(dir, "invalid_filelength_neg.wav");
                string invalidTicks = Path.Combine(dir, "invalid_ticks_neg.wav");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(valid1, 11, 12, 1, 8000, 13),
                    Entry(invalidChannels0, 21, 22, channels: 0, sampleRate: 16000, totalFrames: 23),
                    Entry(invalidChannels65, 31, 32, channels: StreamInfoCacheFile.MaxChannels + 1, sampleRate: 16000, totalFrames: 33),
                    Entry(invalidSampleRate0, 41, 42, channels: 2, sampleRate: 0, totalFrames: 43),
                    Entry(invalidSampleRateOver, 51, 52, channels: 2, sampleRate: StreamInfoCacheFile.MaxSampleRate + 1, totalFrames: 53),
                    Entry(invalidTotalFrames0, 61, 62, channels: 2, sampleRate: 44100, totalFrames: 0),
                    Entry(invalidTotalFramesOver, 71, 72, channels: 2, sampleRate: 44100, totalFrames: StreamInfoCacheFile.MaxTotalFrames + 1),
                    Entry(invalidFileLength, -1, 82, 2, 44100, 83),
                    Entry(invalidTicks, 91, -1, 2, 44100, 93),
                    Entry(valid2, 101, 102, 2, 44100, 103)
                };
                string[] invalidPaths = new string[]
                {
                    invalidChannels0,
                    invalidChannels65,
                    invalidSampleRate0,
                    invalidSampleRateOver,
                    invalidTotalFrames0,
                    invalidTotalFramesOver,
                    invalidFileLength,
                    invalidTicks
                };

                bool saved = StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error);
                Assert.True(saved, "save with invalid field entries must succeed: " + error);
                Assert.Null(error, "skipping invalid field entries is not a save failure");
                Assert.Equal(2, written, "only valid entries written");
                Assert.Equal(invalidPaths.Length, skipped, "invalid field entries skipped");

                byte[] fileBytes = File.ReadAllBytes(file);
                foreach (string invalidPath in invalidPaths)
                {
                    Assert.False(ContainsSequence(fileBytes, Encoding.UTF8.GetBytes(Path.GetFileName(invalidPath))), "invalid entry must not be written: " + Path.GetFileName(invalidPath));
                }

                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load after skipped invalid field entries failed: " + error);
                Assert.Equal(2, entries.Count, "valid entries persisted");
                string key1 = Path.GetFullPath(valid1);
                string key2 = Path.GetFullPath(valid2);
                Assert.True(entries.ContainsKey(key1), "first valid entry persisted");
                Assert.True(entries.ContainsKey(key2), "second valid entry persisted");
                Assert.Equal(key1, entries[key1].Path, "first valid path");
                Assert.Equal(11L, entries[key1].FileLength, "first valid file length");
                Assert.Equal(12L, entries[key1].LastWriteTimeUtcTicks, "first valid ticks");
                Assert.Equal(1, entries[key1].Channels, "first valid channels");
                Assert.Equal(8000, entries[key1].SampleRate, "first valid sample rate");
                Assert.Equal(13L, entries[key1].TotalFrames, "first valid total frames");
                Assert.Equal(key2, entries[key2].Path, "second valid path");
                Assert.Equal(101L, entries[key2].FileLength, "second valid file length");
                Assert.Equal(102L, entries[key2].LastWriteTimeUtcTicks, "second valid ticks");
                Assert.Equal(2, entries[key2].Channels, "second valid channels");
                Assert.Equal(44100, entries[key2].SampleRate, "second valid sample rate");
                Assert.Equal(103L, entries[key2].TotalFrames, "second valid total frames");
                foreach (string invalidPath in invalidPaths)
                {
                    Assert.False(entries.ContainsKey(Path.GetFullPath(invalidPath)), "invalid entry must not load: " + Path.GetFileName(invalidPath));
                }

                bool serialized = StreamInfoCacheFile.TryWriteBytes(list, out byte[] data, out int writeWritten, out int writeSkipped, out error);
                Assert.True(serialized, "serialize with invalid field entries must succeed: " + error);
                Assert.Null(error, "serializing invalid field entries is not a failure");
                Assert.Equal(2, writeWritten, "TryWriteBytes written count matches");
                Assert.Equal(invalidPaths.Length, writeSkipped, "TryWriteBytes skipped count matches");
                Assert.True(StreamInfoCacheFile.TryReadBytes(data, out Dictionary<string, StreamInfoCacheEntry> writtenEntries, out error), "serialized filtered data loads: " + error);
                Assert.Equal(2, writtenEntries.Count, "serialized filtered data entry count");
                Assert.True(writtenEntries.ContainsKey(key1), "serialized filtered data keeps first valid entry");
                Assert.True(writtenEntries.ContainsKey(key2), "serialized filtered data keeps second valid entry");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void NormalizedMaxPathLengthAcceptedOnSave()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string maxPath = "C:\\" + new string('a', 4089) + ".wav";
                Assert.Equal(StreamInfoCacheFile.MaxPathBytes, Encoding.UTF8.GetByteCount(maxPath), "boundary path byte length");
                string normalizedMax = StreamInfoCacheFile.NormalizePath(maxPath);
                Assert.NotNull(normalizedMax, "boundary path normalizes");
                Assert.Equal(StreamInfoCacheFile.MaxPathBytes, Encoding.UTF8.GetByteCount(normalizedMax), "normalized boundary path byte length");
                string key = Path.GetFullPath(maxPath);
                Assert.Equal(key, normalizedMax, "boundary path normalizes to itself");

                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>
                {
                    Entry(maxPath, 111, 222, 2, 48000, 333)
                };
                bool saved = StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error);
                Assert.True(saved, "save 4096-byte path failed: " + error);
                Assert.Null(error, "4096-byte path save error");
                Assert.Equal(1, written, "4096-byte path written");
                Assert.Equal(0, skipped, "4096-byte path skipped");

                byte[] bytes = File.ReadAllBytes(file);
                Assert.True(ContainsSequence(bytes, Encoding.UTF8.GetBytes(normalizedMax)), "4096-byte path bytes stored");
                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error);
                Assert.True(loaded, "load 4096-byte path failed: " + error);
                Assert.Equal(1, entries.Count, "4096-byte path loaded count");
                Assert.True(entries.ContainsKey(key), "4096-byte path key persisted");
                Assert.Equal(key, entries[key].Path, "4096-byte path loaded");
                Assert.Equal(111L, entries[key].FileLength, "4096-byte path file length");
                Assert.Equal(222L, entries[key].LastWriteTimeUtcTicks, "4096-byte path ticks");
                Assert.Equal(2, entries[key].Channels, "4096-byte path channels");
                Assert.Equal(48000, entries[key].SampleRate, "4096-byte path sample rate");
                Assert.Equal(333L, entries[key].TotalFrames, "4096-byte path total frames");

                string overPath = "C:\\" + new string('a', 4090) + ".wav";
                Assert.Equal(StreamInfoCacheFile.MaxPathBytes + 1, Encoding.UTF8.GetByteCount(overPath), "over-long path byte length");
                string overFile = Path.Combine(dir, "over-limit.dat");
                List<StreamInfoCacheEntry> overList = new List<StreamInfoCacheEntry>
                {
                    Entry(overPath, 444, 555, 2, 44100, 666)
                };
                bool overSaved = StreamInfoCacheFile.TrySave(overFile, overList, out int overWritten, out int overSkipped, out error);
                Assert.True(overSaved, "save 4097-byte path is skipped, not a failure: " + error);
                Assert.Null(error, "4097-byte path skip error");
                Assert.Equal(0, overWritten, "4097-byte path not written");
                Assert.Equal(1, overSkipped, "4097-byte path skipped");
                bool overLoaded = StreamInfoCacheFile.TryLoad(overFile, out Dictionary<string, StreamInfoCacheEntry> overEntries, out error);
                Assert.True(overLoaded, "load after skipped 4097-byte path failed: " + error);
                Assert.Equal(0, overEntries.Count, "4097-byte path yields no entries");
                Assert.False(overEntries.ContainsKey(Path.GetFullPath(overPath)), "4097-byte path not persisted");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void EntryLimit()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>();
                for (int i = 0; i < 10005; i++)
                {
                    list.Add(Entry(Path.Combine(dir, "limit_" + i.ToString("D5") + ".wav"), i, i, 2, 44100, i + 1));
                }
                bool saved = StreamInfoCacheFile.TrySave(file, list, out int written, out int skipped, out string error);
                Assert.True(saved, "save over entry limit failed: " + error);
                Assert.Equal(10000, written, "written capped at 10000");
                Assert.Equal(5, skipped, "entries beyond cap skipped");

                byte[] bytes = File.ReadAllBytes(file);
                Assert.Equal(10000, BitConverter.ToInt32(bytes, 12), "header count capped at 10000");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load capped file failed: " + error);
                Assert.Equal(10000, entries.Count, "loaded count capped at 10000");
                Assert.True(entries.ContainsKey(Path.GetFullPath(list[0].Path)), "first entry kept");
                Assert.True(entries.ContainsKey(Path.GetFullPath(list[9999].Path)), "entry 10000 kept");
                Assert.False(entries.ContainsKey(Path.GetFullPath(list[10000].Path)), "entry beyond cap dropped");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void FileSizeCap()
        {
            string dir = NewTempDir();
            try
            {
                string prefix = "C:\\" + new string('b', 2900) + "_";
                List<StreamInfoCacheEntry> list = new List<StreamInfoCacheEntry>();
                for (int i = 0; i < 3000; i++)
                {
                    list.Add(Entry(prefix + i.ToString("D4") + ".wav", i, i, 2, 44100, i + 1));
                }
                bool serialized = StreamInfoCacheFile.TryWriteBytes(list, out byte[] data, out int written, out int skipped, out string error);
                Assert.True(serialized, "serialize large list failed: " + error);
                Assert.NotNull(data, "serialized data present");
                Assert.True(data.Length <= StreamInfoCacheFile.MaxFileBytes, "serialized size must stay within 8 MiB");
                Assert.True(written > 0 && written < 3000, "written entries truncated by size cap");
                Assert.Equal(3000, written + skipped, "written plus skipped equals input count");
                Assert.True(StreamInfoCacheFile.TryReadBytes(data, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "serialized capped data loads: " + error);
                Assert.Equal(written, entries.Count, "loaded count matches written count");

                byte[] tooBig = new byte[StreamInfoCacheFile.MaxFileBytes + 1];
                byte[] magic = Encoding.ASCII.GetBytes("FMPSCHE1");
                Buffer.BlockCopy(magic, 0, tooBig, 0, magic.Length);
                AssertFails(tooBig, "oversized in-memory cache");

                string hugeFile = Path.Combine(dir, "huge.dat");
                File.WriteAllBytes(hugeFile, tooBig);
                bool loaded = StreamInfoCacheFile.TryLoad(hugeFile, out Dictionary<string, StreamInfoCacheEntry> diskEntries, out string loadError);
                Assert.False(loaded, "oversized file on disk rejected");
                Assert.Null(diskEntries, "no entries from oversized file");
                Assert.NotNull(loadError, "oversized file error");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void SaveOverwriteAndCleanup()
        {
            string dir = NewTempDir();
            try
            {
                string targetDir = Path.Combine(dir, "cache", "nested");
                string file = Path.Combine(targetDir, "stream-info-cache.dat");
                string path = Path.Combine(dir, "track.wav");
                Assert.True(StreamInfoCacheFile.TrySave(file, new[] { Entry(path, 100) }, out _, out _, out string error), "first save failed: " + error);
                Assert.True(File.Exists(file), "save creates directories and file");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out error), "load first failed: " + error);
                Assert.Equal(100L, entries[Path.GetFullPath(path)].FileLength, "first value loaded");

                Assert.True(StreamInfoCacheFile.TrySave(file, new[] { Entry(path, 200) }, out _, out _, out error), "overwrite save failed: " + error);
                Assert.True(StreamInfoCacheFile.TryLoad(file, out entries, out error), "load second failed: " + error);
                Assert.Equal(200L, entries[Path.GetFullPath(path)].FileLength, "second value replaced first");
                Assert.Equal(1, Directory.GetFiles(targetDir, "*", SearchOption.TopDirectoryOnly).Length, "no temp leftovers");
                Assert.Equal(0, Directory.GetFiles(dir, "*tmp*", SearchOption.AllDirectories).Length, "no temp files anywhere");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void AtomicFailurePreservesOld()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string path = Path.Combine(dir, "track.wav");
                Assert.True(StreamInfoCacheFile.TrySave(file, new[] { Entry(path, 100, 200, 2, 44100, 300) }, out _, out _, out string error), "initial save failed: " + error);
                byte[] originalBytes = File.ReadAllBytes(file);

                bool saved = StreamInfoCacheFile.TrySave(
                    file,
                    new[] { Entry(path, 999, 888, 1, 8000, 777) },
                    out int written,
                    out int skipped,
                    out string failure,
                    tempPath =>
                    {
                        Assert.True(File.Exists(tempPath), "temp file exists before commit");
                        throw new IOException("injected commit failure");
                    });
                Assert.False(saved, "injected failure must fail save");
                Assert.NotNull(failure, "failure message");
                Assert.True(failure.Contains("injected commit failure"), "failure includes cause");
                Assert.Equal(0, written, "failed save reports zero written");
                Assert.Equal(0, skipped, "failed save reports zero skipped");

                byte[] afterBytes = File.ReadAllBytes(file);
                Assert.Equal(originalBytes.Length, afterBytes.Length, "old file length unchanged");
                for (int i = 0; i < originalBytes.Length; i++)
                {
                    Assert.Equal(originalBytes[i], afterBytes[i], "old file byte " + i + " unchanged");
                }
                Assert.True(StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out string loadError), "old file still loads: " + loadError);
                Assert.Equal(100L, entries[Path.GetFullPath(path)].FileLength, "old cache content preserved");
                Assert.Equal(0, Directory.GetFiles(dir, "*tmp*", SearchOption.AllDirectories).Length, "temp file removed after failure");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void SaveTargetIsDirectory()
        {
            string dir = NewTempDir();
            try
            {
                string target = Path.Combine(dir, "target.dat");
                Directory.CreateDirectory(target);
                string path = Path.Combine(dir, "track.wav");
                bool saved = StreamInfoCacheFile.TrySave(target, new[] { Entry(path) }, out int written, out int skipped, out string error);
                Assert.False(saved, "saving over a directory must fail");
                Assert.NotNull(error, "directory target error message");
                Assert.True(Directory.Exists(target), "existing directory remains");
                Assert.Equal(0, written, "directory failure reports no written");
                Assert.Equal(0, skipped, "directory failure reports no skipped");
                Assert.Equal(0, Directory.GetFiles(dir, "*tmp*", SearchOption.AllDirectories).Length, "temp file cleaned on directory target failure");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void LoadFromDisk()
        {
            string dir = NewTempDir();
            try
            {
                string missing = Path.Combine(dir, "missing.dat");
                bool loaded = StreamInfoCacheFile.TryLoad(missing, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.False(loaded, "missing file returns false");
                Assert.Null(entries, "missing file yields no entries");
                Assert.Null(error, "missing file is not corruption");

                string corrupt = Path.Combine(dir, "corrupt.dat");
                File.WriteAllBytes(corrupt, new byte[] { 1, 2, 3, 4 });
                loaded = StreamInfoCacheFile.TryLoad(corrupt, out entries, out error);
                Assert.False(loaded, "corrupt file returns false");
                Assert.Null(entries, "corrupt file yields no partial entries");
                Assert.NotNull(error, "corrupt file error message");

                string emptypath = Path.Combine(dir, "empty.dat");
                File.WriteAllBytes(emptypath, Array.Empty<byte>());
                loaded = StreamInfoCacheFile.TryLoad(emptypath, out entries, out error);
                Assert.False(loaded, "empty file on disk returns false");
                Assert.Null(entries, "empty file yields no entries");
                Assert.NotNull(error, "empty file error message");

                loaded = StreamInfoCacheFile.TryLoad("", out entries, out error);
                Assert.False(loaded, "empty path load returns false");
                Assert.NotNull(error, "empty path error message");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void LoadLockedFileReportsReadFailure()
        {
            string dir = NewTempDir();
            try
            {
                string file = Path.Combine(dir, "stream-info-cache.dat");
                string path = Path.Combine(dir, "a.wav");
                StreamInfoCacheEntry entry = Entry(path, 111, 222, 1, 8000, 333);
                Assert.True(StreamInfoCacheFile.TrySave(file, new[] { entry }, out _, out _, out string saveError), "save locked test cache failed: " + saveError);
                string key = Path.GetFullPath(path);

                bool lockedLoaded;
                Dictionary<string, StreamInfoCacheEntry> lockedEntries;
                string lockedError;
                using (FileStream handle = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    lockedLoaded = StreamInfoCacheFile.TryLoad(file, out lockedEntries, out lockedError);
                    Assert.False(lockedLoaded, "locked cache file must fail to load");
                    Assert.Null(lockedEntries, "locked cache file yields no entries");
                    Assert.NotNull(lockedError, "locked cache file reports an error");
                    Assert.True(lockedError.StartsWith("failed to read cache", StringComparison.Ordinal), "locked cache error prefix: " + lockedError);
                }

                bool loaded = StreamInfoCacheFile.TryLoad(file, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.True(loaded, "load after releasing lock failed: " + error);
                Assert.NotNull(entries, "released cache entries present");
                Assert.Equal(1, entries.Count, "released cache entry count");
                Assert.True(entries.ContainsKey(key), "released cache entry key present");
                Assert.Equal(key, entries[key].Path, "released cache path");
                Assert.Equal(111L, entries[key].FileLength, "released cache file length");
                Assert.Equal(222L, entries[key].LastWriteTimeUtcTicks, "released cache ticks");
                Assert.Equal(1, entries[key].Channels, "released cache channels");
                Assert.Equal(8000, entries[key].SampleRate, "released cache sample rate");
                Assert.Equal(333L, entries[key].TotalFrames, "released cache total frames");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void NullInputs()
        {
            string dir = NewTempDir();
            try
            {
                bool read = StreamInfoCacheFile.TryReadBytes(null, out Dictionary<string, StreamInfoCacheEntry> entries, out string error);
                Assert.False(read, "null data rejected");
                Assert.Null(entries, "null data no entries");
                Assert.NotNull(error, "null data error");

                string file = Path.Combine(dir, "cache.dat");
                bool saved = StreamInfoCacheFile.TrySave(file, null, out int written, out int skipped, out string saveError);
                Assert.True(saved, "null entries saves empty cache: " + saveError);
                Assert.Equal(0, written, "null entries written count");
                Assert.Equal(0, skipped, "null entries skipped count");
                Assert.True(StreamInfoCacheFile.TryLoad(file, out entries, out string loadError), "empty cache from null loads: " + loadError);
                Assert.Equal(0, entries.Count, "empty cache has no entries");

                saved = StreamInfoCacheFile.TrySave("", new[] { Entry(Path.Combine(dir, "a.wav")) }, out _, out _, out saveError);
                Assert.False(saved, "empty save path rejected");
                Assert.NotNull(saveError, "empty save path error");
            }
            finally
            {
                DeleteTempDir(dir);
            }
        }

        private static void PruneBatchCursor()
        {
            List<string> keys = new List<string>();
            for (int i = 0; i < 450; i++)
            {
                keys.Add("key_" + i.ToString("D3"));
            }
            int cursor = 0;
            List<string> batch = new List<string>();
            HashSet<string> seen = new HashSet<string>();
            int[] expectedSizes = new int[] { 200, 200, 50 };
            for (int round = 0; round < 3; round++)
            {
                int count = StreamInfoCacheFile.TakePruneBatch(keys, ref cursor, StreamInfoCacheFile.PruneBatchSize, batch);
                Assert.Equal(expectedSizes[round], count, "prune batch size round " + round);
                Assert.Equal(count, batch.Count, "batch list count round " + round);
                foreach (string key in batch)
                {
                    Assert.True(seen.Add(key), "prune batch must not repeat key " + key);
                }
            }
            Assert.Equal(0, cursor, "cursor wraps to 0 after full cycle");
            Assert.Equal(450, seen.Count, "all keys covered in one cycle");
            Assert.Equal(200, StreamInfoCacheFile.PruneBatchSize, "prune batch size constant");

            int next = StreamInfoCacheFile.TakePruneBatch(keys, ref cursor, 200, batch);
            Assert.Equal(200, next, "next cycle starts from first key");
            Assert.Equal(200, cursor, "cursor advances after partial batch");
            Assert.Equal("key_000", batch[0], "first key of new cycle");

            cursor = 999;
            int wrapped = StreamInfoCacheFile.TakePruneBatch(keys, ref cursor, 200, batch);
            Assert.Equal(200, wrapped, "out-of-range cursor restarts at 0");
            Assert.Equal("key_000", batch[0], "wrapped batch starts at first key");

            int zero = StreamInfoCacheFile.TakePruneBatch(keys, ref cursor, 0, batch);
            Assert.Equal(0, zero, "zero batch size returns 0");
            Assert.Equal(0, cursor, "zero batch resets cursor");
            Assert.Equal(0, batch.Count, "zero batch clears list");

            List<string> emptyKeys = new List<string>();
            cursor = 7;
            int emptyCount = StreamInfoCacheFile.TakePruneBatch(emptyKeys, ref cursor, 200, batch);
            Assert.Equal(0, emptyCount, "empty key list returns 0");
            Assert.Equal(0, cursor, "empty key list resets cursor");
            Assert.Equal(0, batch.Count, "empty key list clears batch");

            cursor = 3;
            int nullCount = StreamInfoCacheFile.TakePruneBatch(null, ref cursor, 200, batch);
            Assert.Equal(0, nullCount, "null key list returns 0");
            Assert.Equal(0, cursor, "null key list resets cursor");
        }
    }
}
