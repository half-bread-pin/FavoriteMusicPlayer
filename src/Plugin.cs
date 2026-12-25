using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using Comfort.Common;
using EFT.UI;
using FavoriteMusicPlayer.Patches;
using SPTushonka.Reflection.Patching;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace FavoriteMusicPlayer
{
    // FavoriteMusicPlayer: a BepInEx client plugin that replaces and supplements the game's menu, raid
    // and hideout music with user-supplied audio files, adds a jukebox, combat-reactive music transitions
    // and per-category playback duration limits.
    [BepInPlugin("com.halfbreadpin.favoritemusicplayer", "FavoriteMusicPlayer", "2.0.0")]
    [BepInDependency("com.sptushonka.core")]
    public class Plugin : BasePlugin
    {
        public static bool InRaid { get; set; } = false;
        // True while the player is in the hideout (loading or hideout UI shown).
        public static bool InHideout { get; set; } = false;
        // True while inside the hideout and the hideout music source is the HideoutMusic playlist;
        // the jukebox keys then control the hideout playlist instead of the main menu playlist.
        public static bool HideoutMusicActive { get; set; } = false;
        // Set by the hideout screen/exit patches; combined with the cached hideout world to detect an active hideout visit.
        public static bool HideoutShown { get; set; } = false;

        #region Config

        public static ConfigEntry<float> SoundtrackVolume { get; set; }
        public static ConfigEntry<float> SpawnMusicVolume { get; set; }
        public static ConfigEntry<ESoundtrackPlaylist> SoundtrackPlaylist;
        public static ConfigEntry<KeyboardShortcut> RestartTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> SkipTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> PreviousTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> PauseTrack { get; set; }
        public static ConfigEntry<float> AmbientCombatMultiplier { get; set; }
        public static ConfigEntry<bool> CombatMusicOffDisablesCombatEffect { get; set; }
        public static ConfigEntry<float> CombatAttackedEntryTime { get; set; }
        public static ConfigEntry<float> CombatDangerEntryTime { get; set; }
        public static ConfigEntry<float> CombatGrenadeEntryTime { get; set; }
        public static ConfigEntry<float> CombatFireEntryTime { get; set; }
        public static ConfigEntry<float> CombatHitEntryTime { get; set; }
        public static ConfigEntry<float> CombatMusicVolume { get; set; }
        public static ConfigEntry<float> CombatInFader { get; set; }
        public static ConfigEntry<float> CombatOutFader { get; set; }
        public static ConfigEntry<float> ShotNearCutoff { get; set; }
        public static ConfigEntry<float> GrenadeNearCutoff { get; set; }
        public static ConfigEntry<float> IndoorMultiplier { get; set; }
        public static ConfigEntry<float> HeadsetMultiplier { get; set; }
        public static ConfigEntry<ELanguage> Language { get; set; }
        public static ConfigEntry<float> SpawnMusicMaxLength { get; set; }
        public static ConfigEntry<float> UISoundsMaxLength { get; set; }
        public static ConfigEntry<EHideoutMusicPlaylist> HideoutMusicPlaylist { get; set; }
        public static ConfigEntry<float> HideoutMusicVolume { get; set; }
        public static ConfigEntry<EPlaylistOrder> MenuMusicPlaybackOrder { get; set; }
        public static ConfigEntry<EPlaylistOrder> AmbientSoundtrackPlaybackOrder { get; set; }
        public static ConfigEntry<EPlaylistOrder> HideoutMusicPlaybackOrder { get; set; }
        public static ConfigEntry<float> DeathMusicVolume { get; set; }
        public static ConfigEntry<float> ExtractMusicVolume { get; set; }
        public static ConfigEntry<float> UISoundsVolume { get; set; }
        public static ConfigEntry<bool> DetailedLogging { get; set; }
        public static ConfigEntry<bool> MainQuestUseCommonQuestSounds { get; set; }
        public static ConfigEntry<bool>[] UISoundsEnabled { get; set; }
        public static ConfigEntry<bool> MenuMusicEnabled { get; set; }
        public static ConfigEntry<bool> AmbientMusicEnabled { get; set; }
        public static ConfigEntry<bool> SpawnMusicEnabled { get; set; }
        public static ConfigEntry<bool> CombatMusicEnabled { get; set; }
        public static ConfigEntry<bool> HideoutMusicEnabled { get; set; }
        public static ConfigEntry<bool> DeathMusicEnabled { get; set; }
        public static ConfigEntry<bool> ExtractMusicEnabled { get; set; }
        public static ConfigEntry<bool> PerMapMusicEnabled { get; set; }
        public static Dictionary<string, ConfigEntry<float>> MapMusicVolumes { get; set; }
        public static ConfigEntry<bool> PerUiSoundVolumeEnabled { get; set; }
        public static ConfigEntry<bool> PerUiSoundDurationEnabled { get; set; }
        public static ConfigEntry<float>[] UiSoundVolumes { get; set; }
        public static ConfigEntry<float>[] UiSoundMaxLengths { get; set; }
        public static ConfigEntry<float> DeathMusicMaxLength { get; set; }
        public static ConfigEntry<float> ExtractMusicMaxLength { get; set; }

        #endregion

        // ConfigurationManager reads DescriptionAttribute from enum members and shows it as the option
        // label; this subclass returns the English or Chinese text for the current language.
        // Enum member names are persisted in the cfg file and must not be renamed.
        [AttributeUsage(AttributeTargets.Field)]
        private sealed class LocalizedDescriptionAttribute : System.ComponentModel.DescriptionAttribute
        {
            private readonly string zh;

            public LocalizedDescriptionAttribute(string en, string zh) : base(en)
            {
                this.zh = zh;
            }

            // ConfigurationManager reads this property every frame for the closed dropdown label,
            // so a language switch updates the label immediately.
            public override string Description
            {
                get { return Language != null && Language.Value == ELanguage.Chinese ? zh : base.Description; }
            }
        }

        public enum ESoundtrackPlaylist
        {
            [LocalizedDescription("Map Specific Playlist Only", "仅地图歌单")]
            MapSpecificPlaylistOnly,
            [LocalizedDescription("Combined Playlists", "混合歌单")]
            CombinedPlaylists,
            [LocalizedDescription("Default Playlist Only", "仅默认歌单")]
            DefaultPlaylistOnly
        }

        // Hideout music playlist source (no combined option). Member names are persisted in cfg.
        public enum EHideoutMusicPlaylist
        {
            // Main menu playlist: entering the hideout pauses the main menu playlist (silent while loading),
            // and after loading finishes it resumes from the pause point at the hideout music volume.
            [LocalizedDescription("Menu Music Playlist", "主菜单歌单")]
            MenuMusicPlaylist,
            // Hideout playlist: a separate HideoutMusic folder playlist loaded lazily (playback order
            // follows HideoutMusicPlaybackOrder); it parks on exit and resumes from the pause point
            // on the next hideout visit.
            [LocalizedDescription("Hideout Playlist", "藏身处歌单")]
            HideoutPlaylist
        }

        // Playlist playback order for the main menu, ambient soundtrack and hideout playlists.
        // Member names are persisted in cfg.
        public enum EPlaylistOrder
        {
            // Sorted by file name (then full path) using pure lexicographic comparison, e.g. 10 before 2.
            [LocalizedDescription("Sequential", "顺序播放")]
            Sequential,
            // Fisher-Yates shuffle once when the playlist is generated; loops in that order.
            [LocalizedDescription("Random", "随机播放")]
            Random
        }

        // Playback-order display name for logs.
        internal static string GetPlaybackOrderDisplayName(EPlaylistOrder order)
        {
            return order == EPlaylistOrder.Sequential ? "Sequential" : "Random";
        }

        public enum ELanguage
        {
            [LocalizedDescription("English", "English")]
            English,
            // The language option always shows its native name in both languages.
            [LocalizedDescription("简体中文", "简体中文")]
            Chinese
        }

        internal static System.Random rand = new System.Random();

        #region 路径与音频文件枚举

        internal static readonly string PluginDir =
            Path.GetFullPath(Path.Combine(BepInEx.Paths.PluginPath, "FavoriteMusicPlayer"));
        private static readonly string MenuMusicDir = Path.Combine(PluginDir, "CustomMenuMusic", "sounds");
        private static readonly string DefaultSoundtrackDir = Path.Combine(PluginDir, "Soundtrack", "default_soundtrack");
        private static readonly string CombatMusicDir = Path.Combine(PluginDir, "Soundtrack", "combat_music");
        private static readonly string SpawnMusicDir = Path.Combine(PluginDir, "Soundtrack", "spawn_music");
        internal static readonly string MapSpecificDir = Path.Combine(PluginDir, "Soundtrack", "map_specific_soundtrack");
        private static readonly string DeathMusicDir = Path.Combine(PluginDir, "DeathMusic");
        private static readonly string ExtractMusicDir = Path.Combine(PluginDir, "ExtractMusic");
        private static readonly string UiSoundsDir = Path.Combine(PluginDir, "UISounds");
        private static readonly string HideoutMusicDir = Path.Combine(PluginDir, "HideoutMusic");

        // Audio file extensions supported by the managed decoders.
        // Non-audio files (readme txt etc.) in the folders are ignored.
        private static readonly HashSet<string> AudioExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".wav", ".ogg", ".mp2", ".mp3", ".aiff", ".flac"
        };

        // Returns an empty list when the folder does not exist or cannot be read.
        internal static List<string> GetAudioFiles(string dir)
        {
            var result = new List<string>();
            try
            {
                if (!Directory.Exists(dir))
                {
                    return result;
                }
                foreach (string file in Directory.GetFiles(dir))
                {
                    if (AudioExtensions.Contains(Path.GetExtension(file)))
                    {
                        result.Add(file);
                    }
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("扫描音乐文件夹失败 " + dir + ": " + e.Message);
            }
            return result;
        }

        // True when at least one map-specific soundtrack folder contains an audio file.
        private static bool? hasMapSpecificAudio;
        internal static bool HasMapSpecificAudio
        {
            get
            {
                if (!hasMapSpecificAudio.HasValue)
                {
                    bool found = false;
                    foreach (string folder in MapFolderNames.Values.Distinct())
                    {
                        if (!IsNullOrEmpty(GetAudioFiles(Path.Combine(MapSpecificDir, folder))))
                        {
                            found = true;
                            break;
                        }
                    }
                    hasMapSpecificAudio = found;
                }
                return hasMapSpecificAudio.Value;
            }
        }

        // In-game Location ID (case-insensitive) -> subfolder name under map_specific_soundtrack.
        internal static readonly Dictionary<string, string> MapFolderNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["bigmap"] = "customs",
                ["factory4_day"] = "factory",
                ["factory4_night"] = "factory",
                ["factory_event"] = "factory",
                ["Icebreaker"] = "icebreaker",
                ["Interchange"] = "interchange",
                ["laboratory"] = "labs",
                ["laboratory_dark"] = "labs",
                ["laboratory_event"] = "labs",
                ["Labyrinth"] = "labyrinth",
                ["Lighthouse"] = "lighthouse",
                ["Lighthouse2"] = "lighthouse",
                ["RezervBase"] = "reserve",
                ["Sandbox"] = "ground_zero",
                ["Sandbox_high"] = "ground_zero",
                ["Sandbox_start"] = "ground_zero",
                ["Shoreline"] = "shoreline",
                ["TarkovStreets"] = "streets",
                ["Terminal"] = "terminal",
                ["Terminal_ui"] = "terminal",
                ["Woods"] = "woods"
            };

        // Creates all music folders on first start so players only need to copy files into them.
        private static void CreateFolderStructure()
        {
            try
            {
                Directory.CreateDirectory(MenuMusicDir);
                Directory.CreateDirectory(DefaultSoundtrackDir);
                Directory.CreateDirectory(CombatMusicDir);
                Directory.CreateDirectory(SpawnMusicDir);
                foreach (string folder in MapFolderNames.Values.Distinct())
                {
                    Directory.CreateDirectory(Path.Combine(MapSpecificDir, folder));
                }
                Directory.CreateDirectory(DeathMusicDir);
                Directory.CreateDirectory(ExtractMusicDir);
                Directory.CreateDirectory(HideoutMusicDir);
                foreach (string dir in UISoundsPatch.uiSoundsDir)
                {
                    Directory.CreateDirectory(Path.Combine(UiSoundsDir, dir));
                }
            }
            catch (Exception e)
            {
                LogSource.LogError("创建音乐文件夹结构失败: " + e.Message);
            }
        }

        #endregion

        internal static bool IsNullOrEmpty<T>(ICollection<T> collection)
        {
            return collection == null || collection.Count == 0;
        }

        // ============ 时长限制（定时淡出） ============
        // Audio data is never modified: playback duration is controlled at play time.
        // - Plugin-owned channels (spawn music): ProcessSpawnFade fades out and stops at the limit.
        // - Game channels (one-shot UI sounds / end-game music): the patch that starts the sound
        //   schedules a DuckTask when its duration exceeds the current limit, and ProcessDucks
        //   fades out, stops and restores the source volume each frame.

        // 槽位启用开关未绑定或索引越界时默认启用。
        internal static bool IsUiSoundEnabled(int index)
        {
            ConfigEntry<bool>[] enabled = UISoundsEnabled;
            if (enabled == null || index < 0 || index >= enabled.Length)
            {
                return true;
            }
            ConfigEntry<bool> entry = enabled[index];
            return entry == null || entry.Value;
        }

        // UI sounds are streamed per trigger, so the limit is read from the config at trigger time.
        // This only logs the new value; sounds already playing are not cut.
        internal static void ReregisterUiSoundLimits()
        {
            LogUiSoundLimitChanged("UI 音效", UISoundsMaxLength.Value);
        }

        private static void LogUiSoundLimitChanged(string label, float maxSeconds)
        {
            if (maxSeconds <= 0f)
            {
                LogInfo(label + "时长限制已关闭（0=不限）");
                return;
            }
            LogInfo(label + "时长限制已更新为 " + maxSeconds.ToString("F0") + "s，对之后触发的音效即时生效");
        }

        internal class DuckTask
        {
            public AudioSource Source;
            public float OriginalVolume;
            // One-shot clip played via PlayOneShot (not assigned to source.clip). When the clip's
            // own length has elapsed the channel may already carry a different sound, so the task
            // restores the baseline volume and drops the task instead of stopping the channel.
            public AudioClip Clip;
            public float StartTime;
            public float EndTime;
            // 该限时任务所属的单次播放令牌；0 表示不绑定具体播放。
            public long PlaybackToken;
        }

        private static readonly List<DuckTask> duckTasks = new List<DuckTask>();

        // 每个声道最近一次单次播放的令牌，用于判断限时任务所属播放是否已被新的播放接管。
        private sealed class SourcePlaybackToken
        {
            internal AudioSource Source;
            internal long Token;
        }

        private static readonly List<SourcePlaybackToken> sourcePlaybackTokens = new List<SourcePlaybackToken>();
        private static long nextPlaybackToken;

        private static bool IsSourceAlive(AudioSource source)
        {
            if (source == null)
            {
                return false;
            }
            try
            {
                return source.gameObject != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // 清理已销毁或为空的声道条目，防止令牌列表随销毁声道增长。
        private static void PruneSourcePlaybackTokens()
        {
            for (int i = sourcePlaybackTokens.Count - 1; i >= 0; i--)
            {
                if (!IsSourceAlive(sourcePlaybackTokens[i].Source))
                {
                    sourcePlaybackTokens.RemoveAt(i);
                }
            }
        }

        private static void SetSourcePlaybackToken(AudioSource source, long token)
        {
            PruneSourcePlaybackTokens();
            for (int i = 0; i < sourcePlaybackTokens.Count; i++)
            {
                if (ReferenceEquals(sourcePlaybackTokens[i].Source, source))
                {
                    sourcePlaybackTokens[i].Token = token;
                    return;
                }
            }
            sourcePlaybackTokens.Add(new SourcePlaybackToken { Source = source, Token = token });
        }

        // 返回该声道当前最新的单次播放令牌；无记录或声道无效时返回 0。
        internal static long GetSourcePlaybackToken(AudioSource source)
        {
            if (!IsSourceAlive(source))
            {
                return 0;
            }
            PruneSourcePlaybackTokens();
            for (int i = 0; i < sourcePlaybackTokens.Count; i++)
            {
                if (ReferenceEquals(sourcePlaybackTokens[i].Source, source))
                {
                    return sourcePlaybackTokens[i].Token;
                }
            }
            return 0;
        }

        // One task per channel: a new trigger on the same channel removes the old task, inherits the
        // original baseline volume, restores it immediately and restarts the timing window. This keeps
        // the old task's Stop() from cutting the new sound and prevents a fading volume from becoming
        // the baseline for the next task.
        internal static void ScheduleDuck(AudioSource source, float maxSeconds, AudioClip clip = null, long playbackToken = 0)
        {
            if (source == null)
            {
                return;
            }
            if (playbackToken == 0)
            {
                playbackToken = GetSourcePlaybackToken(source);
            }
            float now = Time.unscaledTime;
            float baseline = source.volume;
            for (int i = duckTasks.Count - 1; i >= 0; i--)
            {
                if (duckTasks[i].Source == source)
                {
                    baseline = duckTasks[i].OriginalVolume;
                    duckTasks.RemoveAt(i);
                }
            }
            source.volume = baseline;
            duckTasks.Add(new DuckTask
            {
                Source = source,
                OriginalVolume = baseline,
                Clip = clip,
                StartTime = now,
                EndTime = now + maxSeconds,
                PlaybackToken = playbackToken
            });
            LogInfo("限时播放登记: 音效将在 " + maxSeconds.ToString("F0") + "s 后淡出停止");
        }

        internal static void ProcessDucks()
        {
            float now = Time.unscaledTime;
            for (int i = duckTasks.Count - 1; i >= 0; i--)
            {
                DuckTask task = duckTasks[i];
                if (task.Source == null)
                {
                    duckTasks.RemoveAt(i);
                    continue;
                }
                // 该声道已开始新的单次播放：旧任务不再拥有该声道，仅恢复其原始音量后移除。
                if (task.PlaybackToken != 0 && task.PlaybackToken != GetSourcePlaybackToken(task.Source))
                {
                    task.Source.volume = task.OriginalVolume;
                    duckTasks.RemoveAt(i);
                    LogInfo("限时任务所属声道已开始新的单次播放: 已移除旧任务并恢复该声道音量");
                    continue;
                }
                if (task.Clip != null)
                {
                    float clipLength = 0f;
                    try
                    {
                        clipLength = task.Clip.length;
                    }
                    catch (Exception)
                    {
                    }
                    // PlayOneShot finished naturally; the channel (if still playing) belongs to
                    // another sound, so restore the baseline without stopping it.
                    if (now - task.StartTime >= clipLength)
                    {
                        task.Source.volume = task.OriginalVolume;
                        duckTasks.RemoveAt(i);
                        LogInfo("限时任务曲目已播完: 已恢复该声道音量");
                        continue;
                    }
                }
                if (!task.Source.isPlaying)
                {
                    task.Source.volume = task.OriginalVolume;
                    duckTasks.RemoveAt(i);
                    LogInfo("限时任务声道已停止播放: 已恢复该声道音量");
                    continue;
                }
                float remaining = task.EndTime - now;
                if (remaining <= 0f)
                {
                    task.Source.Stop();
                    if (task.Clip != null)
                    {
                        EndOneShotPlayback(task.Clip);
                    }
                    task.Source.volume = task.OriginalVolume;
                    duckTasks.RemoveAt(i);
                    LogInfo("限时播放结束: 已停止并恢复该声道音量");
                }
                else if (remaining < 2f)
                {
                    task.Source.volume = task.OriginalVolume * (remaining / 2f);
                }
            }
        }

        // AudioClip data created at runtime can be invalidated by scene changes / audio engine resets
        // even though the object still exists (samples/channels/length become 0). Playback paths
        // must treat such clips as unusable and reload their playlist instead of scheduling 0s timers.
        internal static bool IsClipUsable(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            try
            {
                return clip.samples > 0 && clip.channels > 0 && clip.length > 0f;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool AnyClipUnusable(List<AudioClip> clips)
        {
            if (clips == null || clips.Count == 0)
            {
                return false;
            }
            for (int i = 0; i < clips.Count; i++)
            {
                if (!IsClipUsable(clips[i]))
                {
                    return true;
                }
            }
            return false;
        }

        // Creates a Unity AudioClip from decoded PCM on the main thread. Destroys the native clip
        // again when SetData fails so failed loads do not accumulate native audio objects.
        internal static AudioClip CreateClip(string path, DecodedAudio decoded)
        {
            if (decoded == null || decoded.Samples == null
                || decoded.Channels <= 0 || decoded.SampleRate <= 0 || decoded.SamplesPerChannel <= 0)
            {
                LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + ")");
                return null;
            }
            string name = Path.GetFileNameWithoutExtension(path);
            AudioClip clip = AudioClip.Create(name, decoded.SamplesPerChannel, decoded.Channels, decoded.SampleRate, false);
            if (clip == null)
            {
                LogSource?.LogError("Soundtrack: Failed To Create Audio Clip (" + path + ")");
                return null;
            }
            // Keep runtime-created audio data alive across scenes; UnloadUnusedAssets otherwise
            // silently drops the samples of clips no scene object references.
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            try
            {
                if (!clip.SetData(decoded.Samples, 0))
                {
                    LogSource?.LogError("Soundtrack: Failed To Set Audio Clip Data (" + path + ")");
                    UnityEngine.Object.Destroy(clip);
                    return null;
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("Soundtrack: Failed To Set Audio Clip Data (" + path + "): " + e.Message);
                UnityEngine.Object.Destroy(clip);
                return null;
            }
            return clip;
        }

        // Decodes an audio file on a background thread and creates the AudioClip on the main thread.
        // Cancellation is checked before and after decoding (and before clip creation).
        internal static async Task<AudioClip> AsyncRequestAudioClip(string path, CancellationToken token = default)
        {
            try
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                string extension = Path.GetExtension(path);
                if (!AudioExtensions.Contains(extension))
                {
                    LogSource?.LogError("不支持的音频格式: " + path);
                    return null;
                }
                DecodedAudio decoded = await Task.Run(() => AudioDecoder.Decode(path));
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                if (decoded == null)
                {
                    LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + ")");
                    return null;
                }
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                return CreateClip(path, decoded);
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + "): " + e);
                return null;
            }
        }

        // Probes an audio file on a background thread and creates a streaming AudioClip on the main
        // thread. Cancellation is checked before and after probing (and before clip creation).
        internal static async Task<AudioClip> AsyncRequestStreamingClip(string path, CancellationToken token = default)
        {
            try
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                string extension = Path.GetExtension(path);
                if (!AudioExtensions.Contains(extension))
                {
                    LogSource?.LogError("不支持的音频格式: " + path);
                    return null;
                }
                AudioStreamInfo info = null;
                long stampLength = 0;
                long stampTicks = 0;
                bool stampVerified = false;
                bool cacheHit = false;
                if (StreamingAudio.TryGetCachedInfo(path, out info, out stampLength, out stampTicks))
                {
                    // Yield so a cache hit never completes the caller's async load synchronously
                    // on the calling stack (playlist loads rely on returning to the caller first).
                    await Task.Yield();
                    if (token.IsCancellationRequested)
                    {
                        return null;
                    }
                    AudioStreamInfo verifiedInfo;
                    long verifiedLength;
                    long verifiedTicks;
                    if (StreamingAudio.TryGetCachedInfo(path, out verifiedInfo, out verifiedLength, out verifiedTicks)
                        && verifiedLength == stampLength
                        && verifiedTicks == stampTicks
                        && verifiedInfo.Path == info.Path
                        && verifiedInfo.Channels == info.Channels
                        && verifiedInfo.SampleRate == info.SampleRate
                        && verifiedInfo.TotalFrames == info.TotalFrames)
                    {
                        info = verifiedInfo;
                        stampVerified = true;
                        cacheHit = true;
                    }
                    else if (!StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks))
                    {
                        StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                    }
                }
                if (!cacheHit)
                {
                    info = null;
                    stampLength = 0;
                    stampTicks = 0;
                    stampVerified = StreamingAudio.TryCaptureFileStamp(path, out stampLength, out stampTicks);
                    info = await Task.Run(() => AudioStreamReader.Probe(path));
                    if (token.IsCancellationRequested)
                    {
                        return null;
                    }
                    if (info != null)
                    {
                        bool unchanged = stampVerified
                            && StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks);
                        if (!unchanged)
                        {
                            // The file changed while probing: drop cache state only while it
                            // still carries the old stamp and re-probe once against a fresh one.
                            StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                            stampVerified = StreamingAudio.TryCaptureFileStamp(path, out stampLength, out stampTicks);
                            info = await Task.Run(() => AudioStreamReader.Probe(path));
                            if (token.IsCancellationRequested)
                            {
                                return null;
                            }
                            unchanged = info != null && stampVerified
                                && StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks);
                            if (!unchanged)
                            {
                                StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                                stampVerified = false;
                            }
                        }
                    }
                    else
                    {
                        stampVerified = false;
                    }
                }
                if (info == null)
                {
                    LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + ")");
                    return null;
                }
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                AudioClip clip = stampVerified
                    ? StreamingAudio.CreateStreamingClip(path, info, stampLength, stampTicks)
                    : StreamingAudio.CreateStreamingClip(path, info);
                if (clip == null || !IsClipUsable(clip))
                {
                    if (clip != null)
                    {
                        StreamingAudio.ForgetClip(clip);
                        UnityEngine.Object.Destroy(clip);
                    }
                    LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + ")");
                    return null;
                }
                return clip;
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + "): " + e);
                return null;
            }
        }

        // Probes an audio file on a background thread and returns its stream metadata for
        // per-trigger streaming clips. Creates no Unity objects; returns null when unsupported,
        // unreadable or cancelled.
        internal static async Task<AudioStreamInfo> AsyncProbeAudioInfo(string path, CancellationToken token = default)
        {
            try
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                string extension = Path.GetExtension(path);
                if (!AudioExtensions.Contains(extension))
                {
                    LogSource?.LogError("不支持的音频格式: " + path);
                    return null;
                }
                AudioStreamInfo info;
                long stampLength = 0;
                long stampTicks = 0;
                if (StreamingAudio.TryGetCachedInfo(path, out info, out stampLength, out stampTicks))
                {
                    // Yield so a cache hit keeps the asynchronous completion of a probe.
                    await Task.Yield();
                    if (token.IsCancellationRequested)
                    {
                        return null;
                    }
                    if (StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks))
                    {
                        LogInfo("元数据缓存命中: " + Path.GetFileName(path));
                        return info;
                    }
                    StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                    info = null;
                    stampLength = 0;
                    stampTicks = 0;
                }
                bool stampCaptured = StreamingAudio.TryCaptureFileStamp(path, out stampLength, out stampTicks);
                info = await Task.Run(() => AudioStreamReader.Probe(path));
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                if (info != null)
                {
                    bool unchanged = stampCaptured
                        && StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks);
                    if (!unchanged)
                    {
                        // The file changed while probing: drop cache state only while it
                        // still carries the old stamp and re-probe once against a fresh one.
                        StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                        stampCaptured = StreamingAudio.TryCaptureFileStamp(path, out stampLength, out stampTicks);
                        info = await Task.Run(() => AudioStreamReader.Probe(path));
                        if (token.IsCancellationRequested)
                        {
                            return null;
                        }
                        unchanged = info != null && stampCaptured
                            && StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks);
                        if (!unchanged)
                        {
                            StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                            return info;
                        }
                    }
                    StreamingAudio.CacheProbedInfo(path, info, stampLength, stampTicks);
                }
                else if (stampCaptured && !StreamingAudio.MatchesFileStamp(path, stampLength, stampTicks))
                {
                    StreamingAudio.InvalidateCachedInfo(path, stampLength, stampTicks);
                }
                return info;
            }
            catch (Exception e)
            {
                if (token.IsCancellationRequested)
                {
                    return null;
                }
                LogSource?.LogError("Soundtrack: Failed To Load Audio Clip (" + path + "): " + e);
                return null;
            }
        }

        // Destroys not-yet-committed clips from a cancelled or discarded load.
        internal static void DestroyAudioClips(List<AudioClip> clips)
        {
            if (clips == null)
            {
                return;
            }
            foreach (AudioClip clip in clips)
            {
                if (clip != null)
                {
                    StreamingAudio.ForgetClip(clip);
                    UnityEngine.Object.Destroy(clip);
                }
            }
            clips.Clear();
        }

        // Tracks AudioSources that may currently reference plugin-owned clips: the mod's own
        // channels plus game sources returned by GUISounds.TryPlaySound.
        private static readonly List<AudioSource> trackedSources = new List<AudioSource>();
        private static readonly List<AudioClip> retiredClips = new List<AudioClip>();

        // Tracks clips currently played through AudioSource.PlayOneShot. TryPlaySound never assigns
        // source.clip for one-shots, so the source-based check alone would destroy a clip while it
        // is still audibly playing after its playlist/cache was retired.
        private sealed class OneShotPlayback
        {
            internal AudioClip Clip;
            internal AudioSource Source;
            internal float EndTime;
        }

        private static readonly List<OneShotPlayback> activeOneShots = new List<OneShotPlayback>();

        // A one-shot only counts as active while the clip is usable, the duration window has not
        // elapsed and the source it was played on is still playing. Stopping the source early
        // (leaving a results screen, a reset, a stopped UI channel) must let the clip be reclaimed.
        private static bool IsOneShotEntryActive(OneShotPlayback entry, float now)
        {
            if (entry == null || entry.Clip == null || entry.EndTime <= now)
            {
                return false;
            }
            if (!IsClipUsable(entry.Clip))
            {
                return false;
            }
            AudioSource source = entry.Source;
            if (ReferenceEquals(source, null))
            {
                // No source was recorded for this playback; fall back to the duration window.
                return true;
            }
            try
            {
                return source.isPlaying;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // Main thread: true while the clip has an active one-shot playback window.
        internal static bool IsClipOneShotActive(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            float now = Time.unscaledTime;
            for (int i = 0; i < activeOneShots.Count; i++)
            {
                if (activeOneShots[i].Clip == clip && IsOneShotEntryActive(activeOneShots[i], now))
                {
                    return true;
                }
            }
            return false;
        }

        // True while a clip is retired or is an active one-shot playback. Streaming sessions of a
        // one-shot are not assigned to a mod source, so they must not be stopped mid-play.
        internal static bool IsClipPendingRetirement(AudioClip clip)
        {
            if (clip == null)
            {
                return false;
            }
            for (int i = 0; i < retiredClips.Count; i++)
            {
                if (retiredClips[i] == clip)
                {
                    return true;
                }
            }
            return IsClipOneShotActive(clip);
        }

        // Ends the one-shot playback windows of a clip so its retired session/pool can be released.
        internal static void EndOneShotPlayback(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            for (int i = activeOneShots.Count - 1; i >= 0; i--)
            {
                if (activeOneShots[i].Clip == clip)
                {
                    activeOneShots.RemoveAt(i);
                }
            }
        }

        // Registers a one-shot playback for the clip's full duration so retired clips stay alive
        // until the playback finishes naturally or is stopped by the duration limit. The source is
        // tracked so an early stop releases the clip without waiting for the remaining duration.
        // Every call generates a new playback token that takes over the source, dropping any
        // duration-limited task previously scheduled on it and restoring its original volume.
        internal static long RegisterOneShotPlayback(AudioClip clip, AudioSource source, float durationSeconds)
        {
            if (clip == null)
            {
                return 0;
            }
            long playbackToken = ++nextPlaybackToken;
            if (IsSourceAlive(source))
            {
                float restoredVolume = 0f;
                bool removedTask = false;
                for (int i = duckTasks.Count - 1; i >= 0; i--)
                {
                    if (ReferenceEquals(duckTasks[i].Source, source))
                    {
                        restoredVolume = duckTasks[i].OriginalVolume;
                        removedTask = true;
                        duckTasks.RemoveAt(i);
                    }
                }
                if (removedTask)
                {
                    try
                    {
                        source.volume = restoredVolume;
                    }
                    catch (Exception)
                    {
                    }
                }
                SetSourcePlaybackToken(source, playbackToken);
            }
            const float OneShotEndMargin = 0.1f;
            float endTime = Time.unscaledTime + Mathf.Max(0f, durationSeconds) + OneShotEndMargin;
            for (int i = 0; i < activeOneShots.Count; i++)
            {
                if (activeOneShots[i].Clip == clip)
                {
                    if (endTime > activeOneShots[i].EndTime)
                    {
                        activeOneShots[i].EndTime = endTime;
                    }
                    activeOneShots[i].Source = source;
                    return playbackToken;
                }
            }
            activeOneShots.Add(new OneShotPlayback { Clip = clip, Source = source, EndTime = endTime });
            return playbackToken;
        }

        private static void AddTrackedSource(AudioSource source)
        {
            if (source == null)
            {
                return;
            }
            for (int i = 0; i < trackedSources.Count; i++)
            {
                if (trackedSources[i] == source)
                {
                    return;
                }
            }
            trackedSources.Add(source);
        }

        private static void TrackModAudioSources()
        {
            AddTrackedSource(Audio.soundtrackAudioSource);
            AddTrackedSource(Audio.spawnAudioSource);
            AddTrackedSource(Audio.combatAudioSource);
            AddTrackedSource(Audio.menuMusicAudioSource);
            AddTrackedSource(Audio.hideoutAudioSource);
        }

        internal static void TrackSource(AudioSource source)
        {
            AddTrackedSource(source);
        }

        // Retires plugin-created AudioClips that were removed from a playlist or cache. Clips still
        // playing or paused on a tracked source are deferred until the source releases them, so
        // native audio memory is reclaimed without cutting active playback.
        internal static void RetireAudioClips(IEnumerable<AudioClip> clips)
        {
            if (clips == null)
            {
                return;
            }
            TrackModAudioSources();
            foreach (AudioClip clip in clips)
            {
                if (clip == null)
                {
                    continue;
                }
                bool pending = false;
                for (int i = 0; i < retiredClips.Count; i++)
                {
                    if (retiredClips[i] == clip)
                    {
                        pending = true;
                        break;
                    }
                }
                if (!pending)
                {
                    retiredClips.Add(clip);
                }
            }
            ProcessRetiredClips();
        }

        internal static void RetireAudioClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }
            RetireAudioClips(new AudioClip[] { clip });
        }

        internal static void RetireAndClearAudioClips(List<AudioClip> clips)
        {
            if (clips == null || clips.Count == 0)
            {
                return;
            }
            RetireAudioClips(clips);
            clips.Clear();
        }

        // Destroys retired clips that no tracked source is playing or holding. Called every frame
        // on the main thread so a clip deferred while playing is reclaimed once finished.
        internal static void ProcessRetiredClips()
        {
            float now = Time.unscaledTime;
            for (int i = activeOneShots.Count - 1; i >= 0; i--)
            {
                if (!IsOneShotEntryActive(activeOneShots[i], now))
                {
                    activeOneShots.RemoveAt(i);
                }
            }
            if (retiredClips.Count == 0)
            {
                return;
            }
            TrackModAudioSources();
            for (int i = trackedSources.Count - 1; i >= 0; i--)
            {
                if (trackedSources[i] == null)
                {
                    trackedSources.RemoveAt(i);
                }
            }
            for (int i = retiredClips.Count - 1; i >= 0; i--)
            {
                AudioClip clip = retiredClips[i];
                if (clip == null)
                {
                    retiredClips.RemoveAt(i);
                    continue;
                }
                float clipLength = 0f;
                try
                {
                    clipLength = clip.length;
                }
                catch (Exception)
                {
                }
                bool inUse = false;
                for (int s = 0; s < trackedSources.Count; s++)
                {
                    AudioSource source = trackedSources[s];
                    if (source == null || source.clip != clip)
                    {
                        continue;
                    }
                    // Paused sources report isPlaying == false but keep a mid-track position.
                    if (source.isPlaying || (source.time > 0f && source.time < clipLength))
                    {
                        inUse = true;
                        break;
                    }
                }
                if (!inUse)
                {
                    for (int o = 0; o < activeOneShots.Count; o++)
                    {
                        if (activeOneShots[o].Clip == clip && IsOneShotEntryActive(activeOneShots[o], now))
                        {
                            inUse = true;
                            break;
                        }
                    }
                }
                if (inUse)
                {
                    continue;
                }
                for (int s = 0; s < trackedSources.Count; s++)
                {
                    AudioSource source = trackedSources[s];
                    if (source != null && source.clip == clip)
                    {
                        source.clip = null;
                    }
                }
                for (int o = activeOneShots.Count - 1; o >= 0; o--)
                {
                    if (activeOneShots[o].Clip == clip)
                    {
                        activeOneShots.RemoveAt(o);
                    }
                }
                StreamingAudio.ForgetClip(clip);
                UnityEngine.Object.Destroy(clip);
                retiredClips.RemoveAt(i);
            }
        }

        #region 本地化（ConfigurationManager 显示文本）

        // Config keys and section names are always English so the cfg file stays stable across
        // language switches. Chinese text is applied to the display layer via
        // ConfigurationManagerAttributes (DispName/Description/Category; null falls back to English).
        private class LocalizedEntry
        {
            public ConfigurationManagerAttributes Attrs;
            public string ZhName;
            public string EnName;
            public string ZhDesc;
            public string ZhSection;
        }

        private static readonly List<LocalizedEntry> LocalizedEntries = new List<LocalizedEntry>();
        private static readonly Dictionary<ConfigEntryBase, ConfigurationManagerAttributes> EntryAttrs =
            new Dictionary<ConfigEntryBase, ConfigurationManagerAttributes>();
        // Last applied conditional visibility per entry; hidden entries stay in the cfg file.
        private static readonly Dictionary<ConfigEntryBase, bool> EntryVisibility =
            new Dictionary<ConfigEntryBase, bool>();

        private ConfigEntry<T> BindLocalized<T>(string enSection, string zhSection, string key, string zhName,
            T defaultValue, string enDesc, string zhDesc,
            AcceptableValueBase acceptable = null, int? order = null, bool? isAdvanced = null, string enName = null)
        {
            var attrs = new ConfigurationManagerAttributes();
            if (order != null)
            {
                attrs.Order = order;
            }
            if (isAdvanced != null)
            {
                attrs.IsAdvanced = isAdvanced;
            }
            ConfigEntry<T> entry = Config.Bind(enSection, key, defaultValue, new ConfigDescription(enDesc, acceptable, attrs));
            LocalizedEntries.Add(new LocalizedEntry { Attrs = attrs, ZhName = zhName, EnName = enName, ZhDesc = zhDesc, ZhSection = zhSection });
            EntryAttrs[entry] = attrs;
            ApplyEntryLanguage(LocalizedEntries[LocalizedEntries.Count - 1]);
            return entry;
        }

        private static void ApplyEntryLanguage(LocalizedEntry loc)
        {
            bool zh = Language != null && Language.Value == ELanguage.Chinese;
            loc.Attrs.DispName = zh ? loc.ZhName : loc.EnName;
            loc.Attrs.Description = zh ? loc.ZhDesc : null;
            loc.Attrs.Category = zh ? loc.ZhSection : null;
        }

        #endregion

        #region 旧配置迁移

        private const string LegacyDurationLimitsSection = "5. Duration Limits";
        private const string LegacyHideoutMusicSection = "6. Hideout Music Settings";
        private const string LegacyMenuMusicSection = "2. Custom Menu Music Settings";
        private const string LegacySpawnMaxLengthKey = "Spawn music max length (Seconds)";
        private const string LegacyDeathAndExtractMaxLengthKey = "Death and Extract music max length (Seconds)";
        private const string LegacyUiSoundsMaxLengthKey = "UI sounds max length (Seconds)";
        private const string LegacyHideoutPlaylistKey = "Hideout music playlist source";
        private const string LegacyHideoutVolumeKey = "Hideout music volume";
        private const string LegacyHideoutPlaybackOrderKey = "Hideout music playback order";
        private const string LegacyMenuMusicPlaylistLengthKey = "Menu Music playlist length (Minutes)";
        private const string LegacyAmbientSoundtrackPlaylistLengthKey = "Ambient Soundtrack playlist length (Minutes)";
        private const string LegacyHideoutMusicPlaylistLengthKey = "Hideout music playlist length (Minutes)";
        private const string AmbientSoundtrackSection = "3. Ambient Soundtrack Settings";
        private const string HideoutMusicSection = "5. Hideout Music Settings";
        private const string UiSoundSection = "6. UI Sound Settings";
        private const string SpawnMaxLengthKey = "Spawn music max length (Seconds)";
        private const string DeathMaxLengthKey = "Death music max length (Seconds)";
        private const string ExtractMaxLengthKey = "Extract music max length (Seconds)";
        private const string UiSoundsMaxLengthKey = "UI sounds max length (Seconds)";
        private const string HideoutPlaylistKey = "Hideout music playlist source";
        private const string HideoutVolumeKey = "Hideout music volume";
        private const string HideoutPlaybackOrderKey = "Hideout music playback order";
        private const string EnableHideoutMusicKey = "Enable hideout music";

        private sealed class LegacyConfigSnapshot
        {
            public readonly HashSet<string> ExistingKeys = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> RawValues = new Dictionary<string, string>(StringComparer.Ordinal);
            public bool HasSpawnMaxLength;
            public float SpawnMaxLength;
            public bool HasDeathAndExtractMaxLength;
            public float DeathAndExtractMaxLength;
            public bool HasUiSoundsMaxLength;
            public float UiSoundsMaxLength;
            public bool HasHideoutPlaylist;
            public EHideoutMusicPlaylist HideoutPlaylist;
            public bool HasHideoutVolume;
            public float HideoutVolume;
            public bool HasHideoutPlaybackOrder;
            public EPlaylistOrder HideoutPlaybackOrder;

            public void AddKey(string section, string key)
            {
                ExistingKeys.Add(SectionKey(section, key));
            }

            public bool Contains(string section, string key)
            {
                return ExistingKeys.Contains(SectionKey(section, key));
            }

            public void SetRawValue(string section, string key, string rawValue)
            {
                if (rawValue != null)
                {
                    RawValues[SectionKey(section, key)] = rawValue;
                }
            }

            public string GetRawValue(string section, string key)
            {
                string rawValue;
                return RawValues.TryGetValue(SectionKey(section, key), out rawValue) ? rawValue : null;
            }
        }

        private static string SectionKey(string section, string key)
        {
            return (section ?? string.Empty) + "\n" + (key ?? string.Empty);
        }

        private static System.Collections.IDictionary GetOrphanedConfigEntries(ConfigFile config)
        {
            try
            {
                PropertyInfo property = typeof(ConfigFile).GetProperty("OrphanedEntries",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object entries = property != null ? property.GetValue(config, null) : null;
                if (entries == null)
                {
                    FieldInfo field = typeof(ConfigFile).GetField("OrphanedEntries",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        ?? typeof(ConfigFile).GetField("<OrphanedEntries>k__BackingField",
                            BindingFlags.Instance | BindingFlags.NonPublic);
                    entries = field != null ? field.GetValue(config) : null;
                }
                return entries as System.Collections.IDictionary;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void ReadConfigFileEntries(ConfigFile config, LegacyConfigSnapshot snapshot)
        {
            try
            {
                string path = config.ConfigFilePath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return;
                }
                string section = string.Empty;
                foreach (string rawLine in File.ReadAllLines(path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                    {
                        continue;
                    }
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        section = line.Substring(1, line.Length - 2);
                        continue;
                    }
                    int separator = line.IndexOf('=');
                    if (separator <= 0)
                    {
                        continue;
                    }
                    string key = line.Substring(0, separator).Trim();
                    string value = line.Substring(separator + 1).Trim();
                    snapshot.AddKey(section, key);
                    snapshot.SetRawValue(section, key, value);
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取配置文件失败: " + e.Message);
            }
        }

        // 绑定新键前记录配置文件中已存在的全部键与旧分组中的旧值。
        private static LegacyConfigSnapshot CaptureLegacyConfigSnapshot(ConfigFile config)
        {
            LegacyConfigSnapshot snapshot = new LegacyConfigSnapshot();
            if (config == null)
            {
                return snapshot;
            }
            try
            {
                foreach (ConfigDefinition definition in config.Keys)
                {
                    if (definition != null)
                    {
                        snapshot.AddKey(definition.Section, definition.Key);
                    }
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取现有配置项失败: " + e.Message);
            }
            try
            {
                System.Collections.IDictionary orphaned = GetOrphanedConfigEntries(config);
                if (orphaned == null)
                {
                    ReadConfigFileEntries(config, snapshot);
                }
                else
                {
                    foreach (System.Collections.DictionaryEntry item in orphaned)
                    {
                        ConfigDefinition definition = item.Key as ConfigDefinition;
                        if (definition == null)
                        {
                            continue;
                        }
                        snapshot.AddKey(definition.Section, definition.Key);
                        snapshot.SetRawValue(definition.Section, definition.Key, item.Value as string);
                    }
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取未绑定配置项失败: " + e.Message);
            }
            snapshot.HasSpawnMaxLength = TryReadLegacyFloat(config, snapshot,
                LegacyDurationLimitsSection, LegacySpawnMaxLengthKey, out snapshot.SpawnMaxLength);
            snapshot.HasDeathAndExtractMaxLength = TryReadLegacyFloat(config, snapshot,
                LegacyDurationLimitsSection, LegacyDeathAndExtractMaxLengthKey, out snapshot.DeathAndExtractMaxLength);
            snapshot.HasUiSoundsMaxLength = TryReadLegacyFloat(config, snapshot,
                LegacyDurationLimitsSection, LegacyUiSoundsMaxLengthKey, out snapshot.UiSoundsMaxLength);
            snapshot.HasHideoutPlaylist = TryReadLegacyHideoutPlaylist(config, snapshot,
                LegacyHideoutMusicSection, LegacyHideoutPlaylistKey, out snapshot.HideoutPlaylist);
            snapshot.HasHideoutVolume = TryReadLegacyFloat(config, snapshot,
                LegacyHideoutMusicSection, LegacyHideoutVolumeKey, out snapshot.HideoutVolume);
            snapshot.HasHideoutPlaybackOrder = TryReadLegacyPlaybackOrder(config, snapshot,
                LegacyHideoutMusicSection, LegacyHideoutPlaybackOrderKey, out snapshot.HideoutPlaybackOrder);
            return snapshot;
        }

        private static bool TryReadLegacyFloat(ConfigFile config, LegacyConfigSnapshot snapshot,
            string section, string key, out float value)
        {
            value = 0f;
            try
            {
                ConfigEntry<float> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    value = entry.Value;
                    return true;
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            string rawValue = snapshot.GetRawValue(section, key);
            if (rawValue == null)
            {
                return false;
            }
            try
            {
                value = TomlTypeConverter.ConvertToValue<float>(rawValue);
                return true;
            }
            catch (Exception e)
            {
                LogSource?.LogError("解析旧配置项失败（" + section + "/" + key + "）: " + e.Message);
                return false;
            }
        }

        private static bool TryReadLegacyHideoutPlaylist(ConfigFile config, LegacyConfigSnapshot snapshot,
            string section, string key, out EHideoutMusicPlaylist value)
        {
            value = EHideoutMusicPlaylist.MenuMusicPlaylist;
            try
            {
                ConfigEntry<EHideoutMusicPlaylist> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    value = entry.Value;
                    return true;
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            string rawValue = snapshot.GetRawValue(section, key);
            if (rawValue == null)
            {
                return false;
            }
            try
            {
                value = TomlTypeConverter.ConvertToValue<EHideoutMusicPlaylist>(rawValue);
                return true;
            }
            catch (Exception e)
            {
                LogSource?.LogError("解析旧配置项失败（" + section + "/" + key + "）: " + e.Message);
                return false;
            }
        }

        private static bool TryReadLegacyPlaybackOrder(ConfigFile config, LegacyConfigSnapshot snapshot,
            string section, string key, out EPlaylistOrder value)
        {
            value = EPlaylistOrder.Random;
            try
            {
                ConfigEntry<EPlaylistOrder> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    value = entry.Value;
                    return true;
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("读取旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            string rawValue = snapshot.GetRawValue(section, key);
            if (rawValue == null)
            {
                return false;
            }
            try
            {
                value = TomlTypeConverter.ConvertToValue<EPlaylistOrder>(rawValue);
                return true;
            }
            catch (Exception e)
            {
                LogSource?.LogError("解析旧配置项失败（" + section + "/" + key + "）: " + e.Message);
                return false;
            }
        }

        private static bool TryAssignFloatValue(ConfigFile config, string section, string key, float value)
        {
            try
            {
                ConfigEntry<float> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    entry.Value = value;
                    return true;
                }
                LogSource?.LogError("迁移旧配置项失败，未找到新配置项: " + section + "/" + key);
            }
            catch (Exception e)
            {
                LogSource?.LogError("迁移旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            return false;
        }

        private static bool TryAssignBoolValue(ConfigFile config, string section, string key, bool value)
        {
            try
            {
                ConfigEntry<bool> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    entry.Value = value;
                    return true;
                }
                LogSource?.LogError("迁移旧配置项失败，未找到新配置项: " + section + "/" + key);
            }
            catch (Exception e)
            {
                LogSource?.LogError("迁移旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            return false;
        }

        private static bool TryAssignHideoutPlaylistValue(ConfigFile config, string section, string key,
            EHideoutMusicPlaylist value)
        {
            try
            {
                ConfigEntry<EHideoutMusicPlaylist> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    entry.Value = value;
                    return true;
                }
                LogSource?.LogError("迁移旧配置项失败，未找到新配置项: " + section + "/" + key);
            }
            catch (Exception e)
            {
                LogSource?.LogError("迁移旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            return false;
        }

        private static bool TryAssignPlaybackOrderValue(ConfigFile config, string section, string key,
            EPlaylistOrder value)
        {
            try
            {
                ConfigEntry<EPlaylistOrder> entry;
                if (config.TryGetEntry(section, key, out entry) && entry != null)
                {
                    entry.Value = value;
                    return true;
                }
                LogSource?.LogError("迁移旧配置项失败，未找到新配置项: " + section + "/" + key);
            }
            catch (Exception e)
            {
                LogSource?.LogError("迁移旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            return false;
        }

        private static bool RemoveConfigEntry(ConfigFile config, string section, string key)
        {
            bool removed = false;
            ConfigDefinition definition = new ConfigDefinition(section, key);
            try
            {
                if (config.ContainsKey(definition))
                {
                    removed = config.Remove(definition);
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("清理旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            try
            {
                System.Collections.IDictionary orphaned = GetOrphanedConfigEntries(config);
                if (orphaned != null && orphaned.Contains(definition))
                {
                    orphaned.Remove(definition);
                    removed = true;
                }
            }
            catch (Exception e)
            {
                LogSource?.LogError("清理旧配置项失败（" + section + "/" + key + "）: " + e.Message);
            }
            return removed;
        }

        // 把旧分组的值搬到新键，并在不覆盖已有新值的前提下清理旧键。
        private static void MigrateLegacyConfig(ConfigFile config, LegacyConfigSnapshot snapshot)
        {
            if (config == null || snapshot == null)
            {
                return;
            }
            try
            {
                List<string> migrated = new List<string>();
                List<string> removed = new List<string>();
                bool legacySpawnPresent = snapshot.Contains(LegacyDurationLimitsSection, LegacySpawnMaxLengthKey);
                bool legacyDeathAndExtractPresent = snapshot.Contains(LegacyDurationLimitsSection, LegacyDeathAndExtractMaxLengthKey);
                bool legacyUiSoundsPresent = snapshot.Contains(LegacyDurationLimitsSection, LegacyUiSoundsMaxLengthKey);
                bool legacyHideoutPlaylistPresent = snapshot.Contains(LegacyHideoutMusicSection, LegacyHideoutPlaylistKey);
                bool legacyHideoutVolumePresent = snapshot.Contains(LegacyHideoutMusicSection, LegacyHideoutVolumeKey);
                bool legacyHideoutPlaybackOrderPresent = snapshot.Contains(LegacyHideoutMusicSection, LegacyHideoutPlaybackOrderKey);

                if (legacySpawnPresent
                    && snapshot.HasSpawnMaxLength
                    && !snapshot.Contains(AmbientSoundtrackSection, SpawnMaxLengthKey)
                    && TryAssignFloatValue(config, AmbientSoundtrackSection, SpawnMaxLengthKey, snapshot.SpawnMaxLength))
                {
                    migrated.Add("Spawn music max length -> 3. Ambient Soundtrack Settings");
                }
                if (legacyDeathAndExtractPresent && snapshot.HasDeathAndExtractMaxLength)
                {
                    if (!snapshot.Contains(AmbientSoundtrackSection, DeathMaxLengthKey)
                        && TryAssignFloatValue(config, AmbientSoundtrackSection, DeathMaxLengthKey, snapshot.DeathAndExtractMaxLength))
                    {
                        migrated.Add("Death music max length -> 3. Ambient Soundtrack Settings");
                    }
                    if (!snapshot.Contains(AmbientSoundtrackSection, ExtractMaxLengthKey)
                        && TryAssignFloatValue(config, AmbientSoundtrackSection, ExtractMaxLengthKey, snapshot.DeathAndExtractMaxLength))
                    {
                        migrated.Add("Extract music max length -> 3. Ambient Soundtrack Settings");
                    }
                }
                if (legacyUiSoundsPresent
                    && snapshot.HasUiSoundsMaxLength
                    && !snapshot.Contains(UiSoundSection, UiSoundsMaxLengthKey)
                    && TryAssignFloatValue(config, UiSoundSection, UiSoundsMaxLengthKey, snapshot.UiSoundsMaxLength))
                {
                    migrated.Add("UI sounds max length -> 6. UI Sound Settings");
                }
                if (legacyHideoutPlaylistPresent
                    && snapshot.HasHideoutPlaylist
                    && !snapshot.Contains(HideoutMusicSection, HideoutPlaylistKey)
                    && TryAssignHideoutPlaylistValue(config, HideoutMusicSection, HideoutPlaylistKey, snapshot.HideoutPlaylist))
                {
                    migrated.Add("Hideout music playlist source -> 5. Hideout Music Settings");
                }
                if (legacyHideoutVolumePresent
                    && snapshot.HasHideoutVolume
                    && !snapshot.Contains(HideoutMusicSection, HideoutVolumeKey)
                    && TryAssignFloatValue(config, HideoutMusicSection, HideoutVolumeKey, snapshot.HideoutVolume))
                {
                    migrated.Add("Hideout music volume -> 5. Hideout Music Settings");
                }
                if (legacyHideoutPlaybackOrderPresent
                    && snapshot.HasHideoutPlaybackOrder
                    && !snapshot.Contains(HideoutMusicSection, HideoutPlaybackOrderKey)
                    && TryAssignPlaybackOrderValue(config, HideoutMusicSection, HideoutPlaybackOrderKey, snapshot.HideoutPlaybackOrder))
                {
                    migrated.Add("Hideout music playback order -> 5. Hideout Music Settings");
                }
                if (!snapshot.Contains(HideoutMusicSection, EnableHideoutMusicKey))
                {
                    bool oldVolumeEnabled = legacyHideoutVolumePresent
                        && snapshot.HasHideoutVolume && snapshot.HideoutVolume > 0f;
                    if (legacyHideoutPlaylistPresent || legacyHideoutVolumePresent || oldVolumeEnabled)
                    {
                        if (TryAssignBoolValue(config, HideoutMusicSection, EnableHideoutMusicKey, true))
                        {
                            migrated.Add("Enable hideout music -> true");
                        }
                    }
                }

                string[][] legacyEntries =
                {
                    new[] { LegacyDurationLimitsSection, LegacySpawnMaxLengthKey },
                    new[] { LegacyDurationLimitsSection, LegacyDeathAndExtractMaxLengthKey },
                    new[] { LegacyDurationLimitsSection, LegacyUiSoundsMaxLengthKey },
                    new[] { LegacyHideoutMusicSection, LegacyHideoutPlaylistKey },
                    new[] { LegacyHideoutMusicSection, LegacyHideoutVolumeKey },
                    new[] { LegacyHideoutMusicSection, LegacyHideoutPlaybackOrderKey },
                    // 以下旧配置项在新版本中已无对应键，仅清理残留项，不迁移数值。
                    new[] { LegacyMenuMusicSection, LegacyMenuMusicPlaylistLengthKey },
                    new[] { AmbientSoundtrackSection, LegacyAmbientSoundtrackPlaylistLengthKey },
                    new[] { LegacyHideoutMusicSection, LegacyHideoutMusicPlaylistLengthKey }
                };
                foreach (string[] legacyEntry in legacyEntries)
                {
                    if (!snapshot.Contains(legacyEntry[0], legacyEntry[1]))
                    {
                        continue;
                    }
                    if (RemoveConfigEntry(config, legacyEntry[0], legacyEntry[1]))
                    {
                        removed.Add(legacyEntry[0] + "/" + legacyEntry[1]);
                    }
                }

                if (migrated.Count == 0 && removed.Count == 0)
                {
                    return;
                }
                try
                {
                    config.Save();
                }
                catch (Exception e)
                {
                    LogSource?.LogError("保存配置迁移结果失败: " + e.Message);
                }
                string summary = "配置迁移完成：";
                if (migrated.Count > 0)
                {
                    summary += "已迁移 " + migrated.Count + " 项（" + string.Join("；", migrated) + "）";
                }
                else
                {
                    summary += "没有需要迁移的值";
                }
                if (removed.Count > 0)
                {
                    summary += "，已清理旧配置项 " + removed.Count + " 项（" + string.Join("；", removed) + "）";
                }
                LogInfo(summary);
            }
            catch (Exception e)
            {
                LogSource?.LogError("配置迁移失败: " + e.Message);
            }
        }

        #endregion

        #region 配置联动（条件显示 / 运行时访问器 / ConfigurationManager 刷新）

        // 环境音乐的基础音量：开启按地图分别设置时读取地图音量（未知地图回退 0.05），否则读取全局音量。
        internal static float GetAmbientMusicBaseVolume(string location)
        {
            if (PerMapMusicEnabled != null && PerMapMusicEnabled.Value)
            {
                if (!string.IsNullOrEmpty(location) && MapMusicVolumes != null)
                {
                    string folder;
                    if (MapFolderNames.TryGetValue(location, out folder) && folder != null)
                    {
                        ConfigEntry<float> entry;
                        if (MapMusicVolumes.TryGetValue(folder, out entry) && entry != null)
                        {
                            return entry.Value;
                        }
                    }
                }
                return 0.05f;
            }
            return SoundtrackVolume != null ? SoundtrackVolume.Value : 0.05f;
        }

        // 单个 UI 音效槽位的音量：开启按 UI 分别设置且槽位有效时读取槽位音量，否则读取全局 UI 音效音量。
        internal static float GetUiSoundVolume(int slotIndex)
        {
            if (PerUiSoundVolumeEnabled != null && PerUiSoundVolumeEnabled.Value
                && UiSoundVolumes != null && slotIndex >= 0 && slotIndex < UiSoundVolumes.Length)
            {
                ConfigEntry<float> entry = UiSoundVolumes[slotIndex];
                if (entry != null)
                {
                    return entry.Value;
                }
            }
            return UISoundsVolume != null ? UISoundsVolume.Value : 1f;
        }

        // 单个 UI 音效槽位的最长时长：开启按 UI 分别设置且槽位有效时读取槽位时长，否则读取全局最长时长。
        internal static float GetUiSoundMaxLength(int slotIndex)
        {
            if (PerUiSoundDurationEnabled != null && PerUiSoundDurationEnabled.Value
                && UiSoundMaxLengths != null && slotIndex >= 0 && slotIndex < UiSoundMaxLengths.Length)
            {
                ConfigEntry<float> entry = UiSoundMaxLengths[slotIndex];
                if (entry != null)
                {
                    return entry.Value;
                }
            }
            return UISoundsMaxLength != null ? UISoundsMaxLength.Value : 0f;
        }

        // 开启"主线章节与主线任务使用普通任务音效"时主线槽位复用普通任务槽位，其独立开关隐藏。
        private static bool IsUiSlotToggleVisible(int slotIndex)
        {
            bool mainQuestUsesCommon = MainQuestUseCommonQuestSounds != null && MainQuestUseCommonQuestSounds.Value;
            return !(mainQuestUsesCommon && UiSoundRouting.IsMainQuestSlot((UiSoundSlot)slotIndex));
        }

        private static bool UpdateEntryVisibility(ConfigEntryBase entry, bool visible)
        {
            if (entry == null)
            {
                return false;
            }
            ConfigurationManagerAttributes attrs;
            if (!EntryAttrs.TryGetValue(entry, out attrs) || attrs == null)
            {
                return false;
            }
            bool previous;
            if (EntryVisibility.TryGetValue(entry, out previous) && previous == visible)
            {
                return false;
            }
            EntryVisibility[entry] = visible;
            attrs.Browsable = visible;
            return true;
        }

        // 根据当前配置值重算条件显示项；返回是否有条目的可见性发生变化。
        // 隐藏条目仍保留在 cfg 中，运行时逻辑始终读取 cfg 的值。
        private static bool ApplyConditionalVisibility()
        {
            bool ambientEnabled = AmbientMusicEnabled != null && AmbientMusicEnabled.Value;
            bool perMap = PerMapMusicEnabled != null && PerMapMusicEnabled.Value;
            bool spawnEnabled = SpawnMusicEnabled != null && SpawnMusicEnabled.Value;
            bool deathEnabled = DeathMusicEnabled != null && DeathMusicEnabled.Value;
            bool extractEnabled = ExtractMusicEnabled != null && ExtractMusicEnabled.Value;
            bool combatEnabled = CombatMusicEnabled != null && CombatMusicEnabled.Value;
            bool combatOffDisablesEffect = CombatMusicOffDisablesCombatEffect != null && CombatMusicOffDisablesCombatEffect.Value;
            // 战斗音乐开启时始终显示战斗状态相关设置；战斗音乐关闭时，仅在未停用战斗状态影响的情况下显示。
            bool combatEffectVisible = combatEnabled || !combatOffDisablesEffect;
            bool hideoutEnabled = HideoutMusicEnabled != null && HideoutMusicEnabled.Value;
            bool menuEnabled = MenuMusicEnabled != null && MenuMusicEnabled.Value;
            bool perUi = PerUiSoundVolumeEnabled != null && PerUiSoundVolumeEnabled.Value;
            bool perUiDuration = PerUiSoundDurationEnabled != null && PerUiSoundDurationEnabled.Value;

            bool changed = false;
            changed |= UpdateEntryVisibility(MenuMusicPlaybackOrder, menuEnabled);
            changed |= UpdateEntryVisibility(SoundtrackPlaylist, ambientEnabled);
            changed |= UpdateEntryVisibility(AmbientSoundtrackPlaybackOrder, ambientEnabled);
            changed |= UpdateEntryVisibility(PerMapMusicEnabled, ambientEnabled);
            changed |= UpdateEntryVisibility(SoundtrackVolume, ambientEnabled && !perMap);
            if (MapMusicVolumes != null)
            {
                foreach (ConfigEntry<float> entry in MapMusicVolumes.Values)
                {
                    changed |= UpdateEntryVisibility(entry, ambientEnabled && perMap);
                }
            }
            changed |= UpdateEntryVisibility(SpawnMusicVolume, spawnEnabled);
            changed |= UpdateEntryVisibility(SpawnMusicMaxLength, spawnEnabled);
            changed |= UpdateEntryVisibility(DeathMusicVolume, deathEnabled);
            changed |= UpdateEntryVisibility(DeathMusicMaxLength, deathEnabled);
            changed |= UpdateEntryVisibility(ExtractMusicVolume, extractEnabled);
            changed |= UpdateEntryVisibility(ExtractMusicMaxLength, extractEnabled);
            changed |= UpdateEntryVisibility(CombatMusicVolume, combatEnabled);
            changed |= UpdateEntryVisibility(CombatMusicOffDisablesCombatEffect, !combatEnabled);
            changed |= UpdateEntryVisibility(CombatAttackedEntryTime, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatDangerEntryTime, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatGrenadeEntryTime, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatHitEntryTime, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatFireEntryTime, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatInFader, combatEffectVisible);
            changed |= UpdateEntryVisibility(CombatOutFader, combatEffectVisible);
            changed |= UpdateEntryVisibility(ShotNearCutoff, combatEffectVisible);
            changed |= UpdateEntryVisibility(GrenadeNearCutoff, combatEffectVisible);
            changed |= UpdateEntryVisibility(AmbientCombatMultiplier, combatEffectVisible);
            changed |= UpdateEntryVisibility(HideoutMusicPlaylist, hideoutEnabled);
            changed |= UpdateEntryVisibility(HideoutMusicVolume, hideoutEnabled);
            changed |= UpdateEntryVisibility(HideoutMusicPlaybackOrder,
                hideoutEnabled && HideoutMusicPlaylist != null
                && HideoutMusicPlaylist.Value == EHideoutMusicPlaylist.HideoutPlaylist);
            changed |= UpdateEntryVisibility(UISoundsVolume, !perUi);
            changed |= UpdateEntryVisibility(UISoundsMaxLength, !perUiDuration);
            if (UISoundsEnabled != null)
            {
                for (int i = 0; i < UISoundsEnabled.Length; i++)
                {
                    changed |= UpdateEntryVisibility(UISoundsEnabled[i], IsUiSlotToggleVisible(i));
                }
            }
            if (UiSoundVolumes != null)
            {
                for (int i = 0; i < UiSoundVolumes.Length; i++)
                {
                    bool visible = perUi && IsUiSlotToggleVisible(i) && IsUiSoundEnabled(i);
                    changed |= UpdateEntryVisibility(UiSoundVolumes[i], visible);
                }
            }
            if (UiSoundMaxLengths != null)
            {
                for (int i = 0; i < UiSoundMaxLengths.Length; i++)
                {
                    bool visible = perUiDuration && IsUiSlotToggleVisible(i) && IsUiSoundEnabled(i);
                    changed |= UpdateEntryVisibility(UiSoundMaxLengths[i], visible);
                }
            }
            return changed;
        }

        private static bool configurationManagerLookupAttempted;
        private static object configurationManagerInstance;
        private static System.Reflection.PropertyInfo configurationManagerDisplayingWindow;
        private static System.Reflection.MethodInfo configurationManagerBuildSettingList;
        private static bool configurationManagerWarningLogged;

        // 通过反射刷新已打开的 ConfigurationManager 设置窗口；未安装或窗口未打开时不处理。
        // 下一次打开窗口时 ConfigurationManager 会自行按 Browsable 重建列表。
        private static void RefreshConfigurationManagerIfOpen()
        {
            try
            {
                if (!configurationManagerLookupAttempted)
                {
                    configurationManagerLookupAttempted = true;
                    IL2CPPChainloader chainloader = IL2CPPChainloader.Instance;
                    if (chainloader != null && chainloader.Plugins != null)
                    {
                        BepInEx.PluginInfo info;
                        if (chainloader.Plugins.TryGetValue("com.bepis.bepinex.configurationmanager", out info)
                            && info != null && info.Instance != null)
                        {
                            object instance = info.Instance;
                            Type type = instance.GetType();
                            configurationManagerDisplayingWindow = type.GetProperty("DisplayingWindow",
                                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                            configurationManagerBuildSettingList = type.GetMethod("BuildSettingList",
                                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance,
                                null, Type.EmptyTypes, null);
                            if (configurationManagerDisplayingWindow != null && configurationManagerBuildSettingList != null)
                            {
                                configurationManagerInstance = instance;
                            }
                        }
                    }
                }
                if (configurationManagerInstance == null
                    || configurationManagerDisplayingWindow == null
                    || configurationManagerBuildSettingList == null)
                {
                    return;
                }
                object displaying = configurationManagerDisplayingWindow.GetValue(configurationManagerInstance, null);
                if (displaying is bool && (bool)displaying)
                {
                    configurationManagerBuildSettingList.Invoke(configurationManagerInstance, null);
                }
            }
            catch (Exception e)
            {
                if (!configurationManagerWarningLogged)
                {
                    configurationManagerWarningLogged = true;
                    LogWarning("刷新 ConfigurationManager 设置列表失败: " + e.Message);
                }
            }
        }

        // 由 MusicPlayerBehaviour.Update() 每帧调用：应用条件显示变更。
        internal static void TickSettingsRefresh()
        {
            if (ApplyConditionalVisibility())
            {
                RefreshConfigurationManagerIfOpen();
            }
        }

        #endregion

        internal static ManualLogSource LogSource;

        // Info/warning logs are emitted only when DetailedLogging is enabled; errors are always logged.
        internal static void LogInfo(object message)
        {
            if (DetailedLogging != null && DetailedLogging.Value)
            {
                LogSource?.LogInfo(message);
            }
        }

        internal static void LogWarning(object message)
        {
            if (DetailedLogging != null && DetailedLogging.Value)
            {
                LogSource?.LogWarning(message);
            }
        }

        // Audio file lists scanned at startup; consumed by MusicPlayerBehaviour.
        internal static List<string> defaultTrackList = new List<string>();
        internal static List<string> combatMusicTrackList = new List<string>();
        internal static List<string> spawnTrackList = new List<string>();
        internal static List<string> hideoutTrackList = new List<string>();
        internal static float lerp = 0f;
        internal static float combatTimer = 0f;
        internal static float soundtrackVolume = 0f;
        internal static float spawnMusicVolume = 0f;
        internal static float combatMusicVolume = 0f;
        internal static float headsetMultiplier = 1f;
        internal static bool HasFinishedLoadingAudio = false;
        internal static bool HasFinishedLoadingHideoutAudio = false;
        internal static MusicPlayerBehaviour Behaviour;

        // Audio system reset subscription state. The managed delegates are kept alive statically
        // so native callbacks cannot outlive their managed wrapper; the handler may run off the
        // main thread and only sets a pending flag consumed by Update on the main thread.
        private static System.Action<bool> audioConfigManagedHandler;
        private static AudioSettings.AudioConfigurationChangeHandler audioConfigHandler;
        private static int audioSystemResetPending;

        private static void SubscribeAudioSystemEvents()
        {
            try
            {
                System.Action<bool> managed = OnAudioConfigurationChanged;
                audioConfigManagedHandler = managed;
                audioConfigHandler = managed;
                AudioSettings.add_OnAudioConfigurationChanged(audioConfigHandler);
                LogInfo("已订阅音频系统重置事件");
            }
            catch (Exception e)
            {
                LogWarning("订阅音频系统重置事件失败: " + e.Message);
            }
        }

        private static void OnAudioConfigurationChanged(bool deviceWasChanged)
        {
            Interlocked.Exchange(ref audioSystemResetPending, 1);
        }

        // Main thread: returns true once when an audio system reset is pending. An audio reset
        // invalidates every runtime-created clip, so one-shot tracking is cleared to release the
        // retired clips and streaming sessions without waiting for the old clip duration.
        internal static bool ConsumeAudioSystemReset()
        {
            if (Interlocked.Exchange(ref audioSystemResetPending, 0) == 0)
            {
                return false;
            }
            ClearOneShotPlaybackState();
            return true;
        }

        private static void ClearOneShotPlaybackState()
        {
            for (int i = 0; i < duckTasks.Count; i++)
            {
                DuckTask task = duckTasks[i];
                AudioSource source = task.Source;
                if (source != null)
                {
                    try
                    {
                        source.volume = task.OriginalVolume;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            duckTasks.Clear();
            sourcePlaybackTokens.Clear();
            activeOneShots.Clear();
        }

        // Plays the next track on the game's main menu music channel. The menu music patch intercepts
        // PlayNextMenuTrack to substitute the custom playlist and re-arm the track-end timer.
        internal static void PlayMenuMusic()
        {
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds != null)
            {
                guiSounds.PlayNextMenuTrack();
            }
        }

        // 游戏主菜单音乐声道绕过 Music 混音组后（outputAudioMixerGroup = null），按游戏
        // "音乐音量"设置换算该声道音量：滑条拉满时游戏的 MusicVolume 混音参数为 -20 dB，
        // 以此为 100% 基准（与藏身处等模组声道满音量一致）；滑条降低时按相同的相对 dB 衰减。
        private const float GameMusicVolumeMaxDb = -20f;

        internal static float GetMenuMusicTargetVolume()
        {
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds == null || guiSounds.MasterMixer == null)
            {
                return 1f;
            }
            try
            {
                float db;
                if (!guiSounds.MasterMixer.GetFloat("MusicVolume", out db))
                {
                    return 1f;
                }
                if (db <= -79.9f)
                {
                    return 0f;
                }
                return Mathf.Clamp01(Mathf.Pow(10f, (db - GameMusicVolumeMaxDb) / 20f));
            }
            catch (Exception)
            {
                return 1f;
            }
        }

        // The game fades the menu music channel to 0 when entering a raid and only fades it back
        // to 1 when the menu screen is shown while the source is already playing. When the mod
        // starts or resumes playback on that channel, the channel can still be at volume 0.
        // While the game reports background music as active the channel target volume is the
        // volume derived from the game's Music volume slider.
        internal static void EnsureMenuMusicAudible(AudioSource source, string context)
        {
            if (source == null)
            {
                return;
            }
            GUISounds guiSounds = Singleton<GUISounds>.Instance;
            if (guiSounds == null || !guiSounds.BackgroundMusicActive)
            {
                return;
            }
            try
            {
                // 未启用自定义主菜单歌单（含藏身处内未启用自定义来源）时声道仍由游戏混音组控制，
                // 只修复残留的 0 音量，不套用自定义声道的滑条换算，避免与游戏混音器重复衰减。
                float target = MenuMusicPatch.IsCustomMenuAllowedNow ? GetMenuMusicTargetVolume() : 1f;
                float volume = source.volume;
                if (Mathf.Abs(volume - target) <= 0.001f)
                {
                    return;
                }
                DG.Tweening.DOTween.Kill(source);
                source.volume = target;
                LogInfo("主菜单音乐声道音量已同步为 " + target.ToString("F2")
                    + "（" + context + "，原音量 " + volume.ToString("F2") + "）");
            }
            catch (Exception e)
            {
                LogWarning("主菜单音乐声道音量恢复失败: " + e.Message);
            }
        }

        public override void Load()
        {
            LogSource = Log;
            LegacyConfigSnapshot legacyConfigSnapshot = CaptureLegacyConfigSnapshot(Config);

            #region LoadAudioPaths

            CreateFolderStructure();

            MenuMusicPatch.menuTrackList.AddRange(GetAudioFiles(MenuMusicDir));
            defaultTrackList.AddRange(GetAudioFiles(DefaultSoundtrackDir));
            combatMusicTrackList.AddRange(GetAudioFiles(CombatMusicDir));
            spawnTrackList.AddRange(GetAudioFiles(SpawnMusicDir));
            RaidEndMusicPatch.deathMusicList.AddRange(GetAudioFiles(DeathMusicDir));
            RaidEndMusicPatch.extractMusicList.AddRange(GetAudioFiles(ExtractMusicDir));
            hideoutTrackList.AddRange(GetAudioFiles(HideoutMusicDir));
            int counter = 0;
            foreach (var dir in UISoundsPatch.uiSoundsDir)
            {
                // Each element of uiSounds is a List of strings so that users can add as few or as many sounds as they want to a given folder
                UISoundsPatch.uiSounds[counter] = new List<string>();
                UISoundsPatch.uiSounds[counter].AddRange(GetAudioFiles(Path.Combine(UiSoundsDir, dir)));
                counter++;
            }

            #endregion

            string languageSettings = "0. Language Settings";
            string generalSettings = "1. General Settings";
            string customMenuMusicSettings = "2. Custom Menu Music Settings";
            string ambientSoundtrackSettings = "3. Ambient Soundtrack Settings";
            string dynamicSoundtrackSettings = "4. Dynamic Soundtrack Settings";
            string hideoutMusicSettings = "5. Hideout Music Settings";
            string uiSoundSettings = "6. UI Sound Settings";
            string languageSettingsZh = "0. 语言设置";
            string generalSettingsZh = "1. 通用设置";
            string customMenuMusicSettingsZh = "2. 自定义主菜单音乐设置";
            string ambientSoundtrackSettingsZh = "3. 环境音乐设置";
            string dynamicSoundtrackSettingsZh = "4. 战斗音乐设置";
            string hideoutMusicSettingsZh = "5. 藏身处音乐设置";
            string uiSoundSettingsZh = "6. UI 音效设置";

            const string enableDescEn = "When off, disables the custom sound and plays the game's vanilla sound.";
            const string enableDescZh = "关闭时停用该自定义音效，播放游戏原版音效";
            const string ambientFormulaEn = "Final volume = Ambient Soundtrack volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier.";
            const string ambientFormulaZh = "最终音量 = 环境音乐音量 × 戴耳机倍率 × 室内倍率 × 战斗中环境音乐倍率。";
            const string uiSoundFormulaEn = "Final volume = this sound's volume × Main interface volume in settings.";
            const string uiSoundFormulaZh = "最终音量 = 该音效音量 × 设置中的主界面音量。";
            const string uiSoundMaxLengthDescEn = "Maximum playback length of the UI sounds in seconds. 0 = unlimited. When a sound exceeds this length it fades out and stops at the limit. Changes apply immediately to subsequently triggered sounds.";
            const string uiSoundMaxLengthDescZh = "界面音效的最长播放时长（秒）。0 = 不限制。超过上限的音效会在到时自动淡出并停止。修改即时生效（对之后触发的音效生效）。";

            // ConfigurationManager orders categories by first bind, so the bind order must keep the
            // first appearance of sections 0 -> 1 -> 2 -> 3 -> 4 -> 5 -> 6. Section names are
            // persisted cfg keys and must not be renamed.
            Language = BindLocalized(languageSettings, languageSettingsZh, "Language", "Language / 语言",
                ELanguage.English,
                "Display language of this plugin's settings panel (English / 中文). Reopen the panel to see the change — no game restart needed.",
                "本插件设置面板的显示语言。切换后重新打开面板即可看到新语言，无需重启游戏。",
                enName: "Language / 语言");
            // Re-apply the persisted language to the language entry itself; its first bind ran
            // while Language was still null and therefore used the English texts.
            ApplyEntryLanguage(LocalizedEntries[LocalizedEntries.Count - 1]);
            Language.SettingChanged += (_, __) =>
            {
                foreach (var loc in LocalizedEntries)
                {
                    ApplyEntryLanguage(loc);
                }
                LogInfo("语言切换为 " + (Language.Value == ELanguage.Chinese ? "中文" : "English") + "，重新打开配置面板即可看到");
            };

            RestartTrack = BindLocalized(generalSettings, generalSettingsZh, "Restart track button", "重播当前曲目（快捷键）",
                new KeyboardShortcut(KeyCode.Keypad2), "Jukebox: restart the current track", "点唱机：重播当前曲目");
            SkipTrack = BindLocalized(generalSettings, generalSettingsZh, "Skip track button", "下一首（快捷键）",
                new KeyboardShortcut(KeyCode.Keypad6), "Jukebox: skip to the next track", "点唱机：跳到下一首");
            PreviousTrack = BindLocalized(generalSettings, generalSettingsZh, "Previous track button", "上一首（快捷键）",
                new KeyboardShortcut(KeyCode.Keypad4), "Jukebox: go back to the previous track", "点唱机：回到上一首");
            PauseTrack = BindLocalized(generalSettings, generalSettingsZh, "Pause track button", "暂停 / 继续（快捷键）",
                new KeyboardShortcut(KeyCode.Keypad5), "Jukebox: pause or resume", "点唱机：暂停 / 继续播放");
            IndoorMultiplier = BindLocalized(generalSettings, generalSettingsZh, "In-Raid Soundtrack volume - Indoor multiplier", "局内音乐音量 — 室内倍率",
                0.75f, "When indoors, all in-raid music volume will be multiplied by this value.\nI recommend setting this somewhere between 0 and 1, since the game is much noisier outdoors than indoors",
                "处于室内时，所有局内音乐音量会乘以此值。\n建议设在 0~1 之间：室外环境比室内嘈杂，室内时音乐可相应调低。",
                new AcceptableValueRange<float>(0f, 2f));
            HeadsetMultiplier = BindLocalized(generalSettings, generalSettingsZh, "In-Raid Soundtrack volume - Active headset multiplier", "局内音乐音量 — 戴耳机倍率",
                0.75f, "When wearing a headset, all in-raid music volume will be multiplied by this value.\nI recommend setting this somewhere between 0 and 1, since the game is much noisier without an active headset",
                "佩戴耳机时，所有局内音乐音量会乘以此值。\n建议设在 0~1 之间：不戴耳机时游戏声音更嘈杂。",
                new AcceptableValueRange<float>(0f, 2f));
            DetailedLogging = BindLocalized(generalSettings, generalSettingsZh, "Detailed logging", "更详细日志输出",
                false,
                "When off, minimal logging is used: only error-related logs are output. When on, normal full logging is output.",
                "关闭时精简日志输出，仅输出错误相关日志；开启时正常输出完整日志。",
                enName: "Detailed logging");
            DetailedLogging.SettingChanged += (_, __) =>
            {
                if (DetailedLogging.Value)
                {
                    LogInfo("详细日志输出已开启");
                }
            };
            // Subscribed after DetailedLogging is bound so the subscription log follows the setting.
            SubscribeAudioSystemEvents();
            // Section 2 is first bound here to keep the category order 0 -> 1 -> 2 -> 3 -> 4 -> 5 -> 6.
            MenuMusicEnabled = BindLocalized(customMenuMusicSettings, customMenuMusicSettingsZh, "Enable main menu music", "启用主菜单音乐",
                true, enableDescEn, enableDescZh, order: 10);
            MenuMusicPlaybackOrder = BindLocalized(customMenuMusicSettings, customMenuMusicSettingsZh, "Menu music playback order", "主菜单歌单播放方式",
                EPlaylistOrder.Random,
                "Playback order of the custom main menu playlist.\n- Sequential: files are played in file-name order (pure lexicographic, so 10 comes before 2).\n- Random: the whole playlist is shuffled once each time it is generated and loops in that order.\nApplies the next time the main menu playlist is generated (first menu after game start, or rebuilt after returning from a raid). The vanilla fallback menu music used when no custom tracks are configured is not affected.",
                "自定义主菜单歌单的播放顺序。\n- 顺序播放：按文件名排序播放（纯字典序，10 排在 2 前）。\n- 随机播放：每次生成歌单时把整份歌单随机排列一次，按该顺序循环。\n在下一次生成主菜单歌单时生效（本次启动首次进入主菜单，或从战局返回后重建）。未配置自定义主菜单音乐时的原版回退音乐不受此项影响。",
                order: 5);
            AmbientMusicEnabled = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Enable ambient soundtrack", "启用环境音乐",
                true, enableDescEn, enableDescZh, order: 100);
            SoundtrackPlaylist = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack playlist selection", "环境音乐歌单来源",
                ESoundtrackPlaylist.CombinedPlaylists,
                "- Map Specific Playlist Only: Playlist will only use music from the map's soundtrack folder. If it is empty, the default soundtrack folder will be used instead.\n- Combined Playlists: Playlist will combine music from the map's soundtrack folder and the default soundtrack folder.\n- Default Playlist Only: Playlist will only use music from the default soundtrack folder.",
                "- 仅地图专属歌单：只使用当前地图文件夹里的音乐；该文件夹为空时回退默认歌单。\n- 混合歌单（默认）：默认歌单与地图专属歌单合并为一个歌单（播放顺序见「环境音乐歌单播放方式」）。\n- 仅默认歌单：只使用默认歌单文件夹里的音乐。",
                order: 90);
            AmbientSoundtrackPlaybackOrder = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack playback order", "环境音乐歌单播放方式",
                EPlaylistOrder.Random,
                "Playback order of the ambient soundtrack playlist.\n- Sequential: files are played in file-name order (pure lexicographic, so 10 comes before 2). With Combined Playlists the default and map tracks are sorted together as one list.\n- Random: the whole playlist is shuffled once each time it is generated and loops in that order.\nApplies the next time the ambient playlist is generated (next raid).",
                "环境音乐歌单的播放顺序。\n- 顺序播放：按文件名排序播放（纯字典序，10 排在 2 前）；混合歌单模式下默认曲目与地图曲目合并后一起排序。\n- 随机播放：每次生成歌单时把整份歌单随机排列一次，按该顺序循环。\n在下一次进入战局生成环境歌单时生效。",
                order: 80);
            PerMapMusicEnabled = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Per-map music volume", "为每张地图单独设置音量",
                false, "Set individual music volume for each map.", "为每张地图单独设置音量",
                order: 70);
            SoundtrackVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack volume", "环境音乐音量",
                0.05f,
                "Volume of the Ambient Soundtrack.\n" + ambientFormulaEn,
                "局内环境音乐的音量。\n" + ambientFormulaZh,
                new AcceptableValueRange<float>(0f, 1f), order: 60);
            MapMusicVolumes = new Dictionary<string, ConfigEntry<float>>(StringComparer.OrdinalIgnoreCase);
            string[,] mapMusicTable =
            {
                { "customs", "海关", "Customs" },
                { "factory", "工厂", "Factory" },
                { "ground_zero", "中心区", "Ground Zero" },
                { "icebreaker", "破冰船", "Icebreaker" },
                { "interchange", "立交桥", "Interchange" },
                { "labs", "实验室", "Labs" },
                { "labyrinth", "迷宫", "Labyrinth" },
                { "lighthouse", "灯塔", "Lighthouse" },
                { "reserve", "储备站", "Reserve" },
                { "shoreline", "海岸线", "Shoreline" },
                { "streets", "塔科夫街区", "Streets" },
                { "woods", "森林", "Woods" },
                { "terminal", "终点站", "Terminal" }
            };
            for (int i = 0; i < mapMusicTable.GetLength(0); i++)
            {
                string folder = mapMusicTable[i, 0];
                string zhName = mapMusicTable[i, 1];
                string enName = mapMusicTable[i, 2];
                MapMusicVolumes[folder] = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh,
                    enName + " ambient music volume", zhName + "环境音乐音量",
                    0.05f, ambientFormulaEn, ambientFormulaZh,
                    new AcceptableValueRange<float>(0f, 1f), order: 58 - i);
            }
            SpawnMusicEnabled = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Enable spawn music", "启用出生音乐",
                true, enableDescEn, enableDescZh, order: 40);
            SpawnMusicVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Spawn music volume", "出生音乐音量",
                0.05f, "Volume of the music played on spawn\nFinal volume = Spawn music volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier.",
                "每次进图出生时播放音乐的音量。\n最终音量 = 出生音乐音量 × 戴耳机倍率 × 室内倍率 × 战斗中环境音乐倍率。",
                new AcceptableValueRange<float>(0f, 1f), order: 39);
            SpawnMusicMaxLength = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Spawn music max length (Seconds)", "出生音乐最长时长（秒）",
                0f, "Maximum playback length of the spawn music in seconds. 0 = unlimited. When a track exceeds this length it fades out and stops at the limit, so the ambient soundtrack starts earlier.",
                "出生音乐的最长播放时长（秒）。0 = 不限制。超过上限的曲目会在到时自动淡出并停止，环境音乐随之更早开始。",
                new AcceptableValueRange<float>(0f, 3600f), order: 38);
            DeathMusicEnabled = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Enable death music", "启用死亡音乐",
                true, enableDescEn, enableDescZh, order: 30);
            DeathMusicVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Death music volume", "死亡音乐音量",
                1f,
                "Volume of the music played when the death results screen is shown. Plays together with the death notification sound. Final volume = Death music volume × Main interface volume in settings.",
                "进入死亡结算页面时播放音乐的音量。会与死亡提示音同时播放。最终音量 = 死亡音乐音量 × 设置中的主界面音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 29);
            DeathMusicMaxLength = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Death music max length (Seconds)", "死亡音乐最长时长（秒）",
                0f, "Maximum playback length of the death music in seconds. 0 = unlimited. When a track exceeds this length it fades out and stops at the limit.",
                "死亡音乐的最长播放时长（秒）。0 = 不限制。超过上限的曲目会在到时自动淡出并停止。",
                new AcceptableValueRange<float>(0f, 3600f), order: 28);
            ExtractMusicEnabled = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Enable extract music", "启用撤离音乐",
                true, enableDescEn, enableDescZh, order: 20);
            ExtractMusicVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Extract music volume", "撤离音乐音量",
                1f,
                "Volume of the music played on successful extraction. Final volume = Extract music volume × Main interface volume in settings.",
                "成功撤离的音乐的音量。最终音量 = 撤离音乐音量 × 设置中的主界面音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 19);
            ExtractMusicMaxLength = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Extract music max length (Seconds)", "撤离音乐最长时长（秒）",
                0f, "Maximum playback length of the extract music in seconds. 0 = unlimited. When a track exceeds this length it fades out and stops at the limit.",
                "撤离音乐的最长播放时长（秒）。0 = 不限制。超过上限的曲目会在到时自动淡出并停止。",
                new AcceptableValueRange<float>(0f, 3600f), order: 18);
            CombatMusicEnabled = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Enable combat music", "启用战斗音乐",
                true, enableDescEn, enableDescZh, order: 20);
            CombatAttackedEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when shot at (Seconds)", "被射击时战斗状态时长（秒）",
                12f, "The duration of the combat state when the player is shot at\nMake sure this is set less than \"Combat duration when hit (Seconds)\"",
                "被子弹射击（子弹从身边掠过）时战斗状态的持续秒数。\n请确保此值小于「被击中时战斗状态时长（秒）」。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatDangerEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when a shot is fired closeby (Seconds)", "附近开枪时战斗状态时长（秒）",
                12f, "The duration of the combat state when a gun is fired within the distance set by \"Shot distance combat trigger (meters)\"",
                "敌人在「枪声触发战斗的距离（米）」内开枪时，战斗状态的持续秒数。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatGrenadeEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when a grenade explodes closeby (Seconds)", "附近手雷爆炸时战斗状态时长（秒）",
                12f, "The duration of the combat state when a grenade explodes within the distance set by \"Explosion distance combat trigger (meters)\"",
                "手雷在「爆炸触发战斗的距离（米）」内爆炸时，战斗状态的持续秒数。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatHitEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when hit (Seconds)", "被击中时战斗状态时长（秒）",
                20f, "The duration of the combat state when the player is hit\nMake sure this is greater than \"Combat duration when shot at (Seconds)\"",
                "被子弹/爆炸/近战等伤害命中时战斗状态的持续秒数。\n请确保此值大于「被射击时战斗状态时长（秒）」。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatFireEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when firing (Seconds)", "自己开枪时战斗状态时长（秒）",
                8f, "The duration of the combat state when the player fires their gun\nIf using a door breaching mod, consider reducing this value potentially down to 0",
                "自己开枪时战斗状态的持续秒数。\n如果使用了破门类 mod，可考虑降低此值，甚至设为 0。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatMusicVolume = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat music volume", "战斗音乐音量",
                0.05f, "Volume of the music played in combat", "战斗音乐的音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 10);
            CombatInFader = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat entry fader", "战斗音乐淡入时间（秒）",
                4f, "The transition time from normal soundtrack to combat music", "从环境音乐过渡到战斗音乐所需的淡入时间（秒）。",
                new AcceptableValueRange<float>(0.1f, 30f), isAdvanced: true);
            CombatOutFader = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat exit fader", "战斗音乐淡出时间（秒）",
                8f, "The transition time from combat music to normal soundtrack\nNote: This transition begins after the combat state ends",
                "战斗状态结束后，从战斗音乐淡出回到环境音乐所需的时间（秒）。",
                new AcceptableValueRange<float>(0.1f, 120f), isAdvanced: true);
            ShotNearCutoff = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Shot distance combat trigger (meters)", "枪声触发战斗的距离（米）",
                15f, "If an enemy fires within this distance, it will trigger a combat state", "敌人在此距离（米）内开枪会触发战斗状态。",
                new AcceptableValueRange<float>(0f, 150f));
            GrenadeNearCutoff = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Explosion distance combat trigger (meters)", "爆炸触发战斗的距离（米）",
                20f, "If a grenade explodes within this distance, it will trigger a combat state", "手雷在此距离（米）内爆炸会触发战斗状态。",
                new AcceptableValueRange<float>(0f, 150f));
            AmbientCombatMultiplier = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Ambient Soundtrack volume multiplier during combat", "战斗中环境音乐音量倍率",
                0f, "During combat, the Ambient Soundtrack's volume will be multiplied by this value\nSetting this to 0 means your Ambient Soundtrack will be muted in combat.\nSetting this to 1 means that your Ambient Soundtrack volume is independent of your combat state.\nSpawn music volume is also affected",
                "战斗期间，环境音乐音量会乘以此值。\n设为 0 = 战斗中环境音乐静音；设为 1 = 环境音乐音量不受战斗影响。\n出生音乐同样受此倍率影响。",
                new AcceptableValueRange<float>(0f, 2f), order: 9);
            CombatMusicOffDisablesCombatEffect = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Disable combat state effect when combat music is off", "战斗音乐关闭时停用战斗状态对环境/出生音量的影响",
                false,
                "On: when combat music is off, the combat state no longer affects ambient/spawn music volume (the combat ambient volume multiplier does not apply). Off (default): even when combat music is off, the combat state still affects ambient/spawn music volume using the combat ambient volume multiplier.",
                "开启：战斗音乐关闭时，战斗状态不再影响环境音乐与出生音乐的音量（「战斗中环境音乐音量倍率」不生效）。关闭（默认）：即使战斗音乐关闭，战斗状态仍按「战斗中环境音乐音量倍率」影响环境音乐与出生音乐的音量。",
                order: 8);
            // Section 5 is first bound after section 4 to preserve the 0..6 category order.
            HideoutMusicEnabled = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Enable hideout music", "启用藏身处音乐",
                false, enableDescEn, enableDescZh, order: 4);
            HideoutMusicPlaybackOrder = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music playback order", "藏身处歌单播放方式",
                EPlaylistOrder.Random,
                "Playback order of the dedicated Hideout Playlist (used when the hideout music playlist source is \"Hideout Playlist\").\n- Sequential: files are played in file-name order (pure lexicographic, so 10 comes before 2).\n- Random: the whole playlist is shuffled once each time it is generated and loops in that order.\nApplies the next time the hideout playlist is generated. If changed while the hideout playlist is playing, the current track keeps playing and the old playlist is discarded on exit or when switching the source, so the new order applies on the next hideout visit.",
                "独立藏身处歌单的播放顺序（藏身处音乐歌单来源为「藏身处歌单」时使用）。\n- 顺序播放：按文件名排序播放（纯字典序，10 排在 2 前）。\n- 随机播放：每次生成歌单时把整份歌单随机排列一次，按该顺序循环。\n在下一次生成藏身处歌单时生效。在藏身处歌单播放中修改时不打断当前曲目，离开藏身处或切换来源时丢弃旧歌单，新顺序在下次进入藏身处时生效。",
                order: 3);
            // Main-thread UI event: no-op until the behaviour and hideout state exist.
            HideoutMusicPlaybackOrder.SettingChanged += (_, __) => MusicPlayerBehaviour.OnHideoutPlaybackOrderChanged();
            HideoutMusicVolume = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music volume", "藏身处音乐音量",
                0.5f, "Volume of the music played inside the hideout. 0 = off. Changes apply immediately.\nNote: with the \"Menu Music Playlist\" source this scales the resuming main menu music; with the \"Hideout Playlist\" source it is the dedicated hideout source's volume.",
                "藏身处内播放音乐的音量。0 = 关闭。修改即时生效。\n注意：「主菜单歌单」来源时缩放藏身处内续播的主菜单音乐；「藏身处歌单」来源时为独立藏身处声道音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 2);
            HideoutMusicPlaylist = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music playlist source", "藏身处音乐歌单来源",
                EHideoutMusicPlaylist.MenuMusicPlaylist,
                "- Menu Music Playlist: entering the hideout pauses the main menu playlist; after loading finishes it resumes from the pause point at the Hideout music volume. Leaving the hideout returns to the menu music naturally.\n- Hideout Playlist: the main menu playlist is paused for the whole hideout visit while a separate HideoutMusic folder playlist plays (playback order follows \"Hideout music playback order\"); on leaving, it is parked and resumes from the same point on the next hideout visit.",
                "- 主菜单歌单：进入藏身处时暂停主菜单歌单，加载完成后从暂停处按藏身处音乐音量继续播放；退出藏身处后主菜单音乐自然延续。\n- 藏身处歌单：藏身处期间主菜单歌单保持暂停，改播 HideoutMusic 文件夹的独立歌单（播放顺序见「藏身处歌单播放方式」）；退出时停靠，下次进入藏身处从暂停处继续。",
                order: 1);

            // Section 6 is first bound after section 5. UI sounds volume applies to every custom
            // UI sound folder (ordinary quest sounds and main quest sounds).
            MainQuestUseCommonQuestSounds = BindLocalized(uiSoundSettings, uiSoundSettingsZh, "Main quests use common quest sounds", "主线章节与主线任务使用普通任务音效",
                true,
                "Whether the ordinary quest sounds also apply to all main quest chapter and task sounds.",
                "普通任务音效是否同时作用于全部主线章节与主线任务音效。",
                order: 100);
            PerUiSoundVolumeEnabled = BindLocalized(uiSoundSettings, uiSoundSettingsZh, "Per-UI sound volume", "为每个UI单独设置音效音量",
                false, "Set individual volume for each UI sound.", "为每个UI单独设置音效音量",
                order: 90);
            PerUiSoundDurationEnabled = BindLocalized(uiSoundSettings, uiSoundSettingsZh, "Per-UI sound duration", "为每个UI单独设置音效时长",
                false,
                "When off, all UI sounds use the global \"UI sounds max length (Seconds)\"; when on, each of the 13 UI sounds has its own max length (Seconds). 0 = unlimited.",
                "关闭时所有 UI 音效使用全局「UI 音效最长时长（秒）」；开启时为 13 个 UI 音效分别设置最长时长（秒）。0 = 不限制。",
                order: 75, enName: "Per-UI sound duration");
            UISoundsVolume = BindLocalized(uiSoundSettings, uiSoundSettingsZh, "UI sounds volume", "UI 音效音量",
                1f,
                "Sets the volume of custom UI sounds. Final volume = UI sounds volume × Main interface volume in settings.",
                "设置自定义 UI 音效的音量。最终音量 = UI音效音量 × 设置中的主界面音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 70);
            string[] uiSoundNamesZh =
            {
                "任务完成音效", "任务失败音效", "任务全部完成音效", "接受任务音效", "任务子目标完成音效",
                "死亡提示音", "错误提示音", "交易完成音效",
                "主线章节开始音效", "主线章节完成音效", "主线章节失败音效", "主线任务完成音效", "主线任务失败音效"
            };
            string[] uiSoundNamesEn =
            {
                "Quest completed sound", "Quest failed sound", "All quests completed sound", "Quest accepted sound",
                "Quest objective completed sound", "Death notification sound", "Error notification sound", "Trade complete sound",
                "Main quest chapter started sound", "Main quest chapter completed sound", "Main quest chapter failed sound",
                "Main quest task completed sound", "Main quest task failed sound"
            };
            UiSoundVolumes = new ConfigEntry<float>[UiSoundRouting.SlotCount];
            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                UiSoundVolumes[i] = BindLocalized(uiSoundSettings, uiSoundSettingsZh,
                    uiSoundNamesEn[i] + " volume", uiSoundNamesZh[i] + "音量",
                    1f, uiSoundFormulaEn, uiSoundFormulaZh,
                    new AcceptableValueRange<float>(0f, 1f), order: 89 - i);
            }
            UiSoundMaxLengths = new ConfigEntry<float>[UiSoundRouting.SlotCount];
            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                string slotZhName = uiSoundNamesZh[i] + "最长时长（秒）";
                string slotEnName = uiSoundNamesEn[i] + " max length (Seconds)";
                UiSoundMaxLengths[i] = BindLocalized(uiSoundSettings, uiSoundSettingsZh,
                    slotEnName, slotZhName,
                    0f, uiSoundMaxLengthDescEn, uiSoundMaxLengthDescZh,
                    new AcceptableValueRange<float>(0f, 3600f), order: 59 - i, enName: slotEnName);
                int slot = i;
                UiSoundMaxLengths[i].SettingChanged += (_, __) =>
                    LogUiSoundLimitChanged(uiSoundNamesZh[slot], UiSoundMaxLengths[slot].Value);
            }
            UISoundsMaxLength = BindLocalized(uiSoundSettings, uiSoundSettingsZh, "UI sounds max length (Seconds)", "UI 音效最长时长（秒）",
                0f, uiSoundMaxLengthDescEn, uiSoundMaxLengthDescZh,
                new AcceptableValueRange<float>(0f, 3600f), order: 60);
            UISoundsMaxLength.SettingChanged += (_, __) => ReregisterUiSoundLimits();
            UISoundsEnabled = new ConfigEntry<bool>[UiSoundRouting.SlotCount];
            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                string folder = UiSoundRouting.FolderNames[i];
                string enTitle = "Enable " + char.ToLowerInvariant(uiSoundNamesEn[i][0]) + uiSoundNamesEn[i].Substring(1);
                UISoundsEnabled[i] = BindLocalized(uiSoundSettings, uiSoundSettingsZh,
                    "Enable " + folder + " sound", "启用" + uiSoundNamesZh[i],
                    true, enableDescEn, enableDescZh, order: 40 - i, enName: enTitle);
            }

            MigrateLegacyConfig(Config, legacyConfigSnapshot);
            ApplyConditionalVisibility();

            Behaviour = AddComponent<MusicPlayerBehaviour>();

            // A single patch failing to enable (e.g. a game update changed its target) is logged and
            // skipped so the remaining patches and audio loading still run.
            ModulePatch[] patches =
            {
                new MenuMusicPatch(),
                new MenuMusicStopCoroutinePatch(),
                new UISoundsPatch(),
                new RaidEndMusicPatch(),
                new RaidResultScreenPatch(),
                new ShotAtPatch(),
                new PlayerFiringPatch(),
                new DamageTakenPatch(),
                new ShotFiredNearPatch(),
                new GrenadePatch(),
                new OnGameWorldStartPatch(),
                new OnGameWorldDisposePatch(),
                new HideoutStartPatch(),
                new HideoutScreenShownPatch(),
                new HideoutExitLoaderPatch(),
                new HideoutExitControllerPatch(),
                new HideoutUnloadPatch()
            };
            // ModulePatch logs enable/summary lines through its static Logger; while detailed
            // logging is off it is swapped for a silent log source so only plugin errors appear.
            PropertyInfo modulePatchLoggerProperty = null;
            object originalPatchLogger = null;
            bool patchLoggerSwapped = false;
            if (!DetailedLogging.Value)
            {
                try
                {
                    modulePatchLoggerProperty = typeof(ModulePatch).GetProperty(
                        "Logger", BindingFlags.Static | BindingFlags.NonPublic);
                    if (modulePatchLoggerProperty != null
                        && modulePatchLoggerProperty.CanRead && modulePatchLoggerProperty.CanWrite)
                    {
                        originalPatchLogger = modulePatchLoggerProperty.GetValue(null, null);
                        modulePatchLoggerProperty.SetValue(null, new ManualLogSource("FavoriteMusicPlayer"), null);
                        patchLoggerSwapped = true;
                    }
                }
                catch (Exception e)
                {
                    LogWarning("屏蔽补丁日志失败: " + e.Message);
                }
            }
            try
            {
                foreach (ModulePatch patch in patches)
                {
                    try
                    {
                        patch.Enable();
                    }
                    catch (Exception e)
                    {
                        LogSource.LogError("补丁 " + patch.GetType().Name + " 启用失败（该功能不生效，其余不受影响）: " + e.Message);
                    }
                }
                StreamingAudio.LoadPersistentCache();
                MenuMusicPatch.LoadAudioClips();
                UISoundsPatch.LoadUIClips();

                LogInfo("plugin loaded!");
                LogInfo("音乐文件夹位置: " + PluginDir);
                if (DetailedLogging.Value)
                {
                    ModulePatch.Summarise("FavoriteMusicPlayer");
                }
            }
            finally
            {
                if (patchLoggerSwapped)
                {
                    try
                    {
                        modulePatchLoggerProperty.SetValue(null, originalPatchLogger, null);
                    }
                    catch (Exception e)
                    {
                        LogWarning("恢复补丁日志记录器失败: " + e.Message);
                    }
                }
            }
        }
    }
}
