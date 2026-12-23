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
        public static ConfigEntry<int> SoundtrackLength { get; set; }
        public static ConfigEntry<int> CustomMenuMusicLength { get; set; }
        public static ConfigEntry<ESoundtrackPlaylist> SoundtrackPlaylist;
        public static ConfigEntry<KeyboardShortcut> RestartTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> SkipTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> PreviousTrack { get; set; }
        public static ConfigEntry<KeyboardShortcut> PauseTrack { get; set; }
        public static ConfigEntry<float> AmbientCombatMultiplier { get; set; }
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
        public static ConfigEntry<float> RaidEndMusicMaxLength { get; set; }
        public static ConfigEntry<float> UISoundsMaxLength { get; set; }
        public static ConfigEntry<EHideoutMusicPlaylist> HideoutMusicPlaylist { get; set; }
        public static ConfigEntry<float> HideoutMusicVolume { get; set; }
        public static ConfigEntry<int> HideoutMusicLength { get; set; }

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
            // Hideout playlist: a separate HideoutMusic folder playlist filled randomly up to the playlist
            // length; it parks on exit and resumes from the pause point on the next hideout visit.
            [LocalizedDescription("Hideout Playlist", "藏身处歌单")]
            HideoutPlaylist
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
            ".wav", ".ogg", ".mp2", ".mp3", ".aiff"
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
        // - Game channels (UI sounds): clips are registered in LimitedClips by the UI sound loader;
        //   the UI sound patch schedules a DuckTask when such a clip starts playing, and ProcessDucks
        //   fades out, stops and restores the source volume each frame.

        // Limited clip registry: clip reference -> maximum playback seconds. Rebuilt from the
        // currently loaded UI sound clips whenever they are (re)loaded or the setting changes.
        private static readonly Dictionary<AudioClip, float> LimitedClips = new Dictionary<AudioClip, float>();

        internal static bool TryGetClipLimit(AudioClip clip, out float maxSeconds)
        {
            maxSeconds = 0f;
            return clip != null && LimitedClips.TryGetValue(clip, out maxSeconds);
        }

        // Rebuilds the registry from the current UI sound clips so stale clips from previous
        // reloads disappear while every loaded UI clip keeps its limit.
        internal static void RebuildLimitedClips()
        {
            LimitedClips.Clear();
            float maxSeconds = UISoundsMaxLength.Value;
            if (maxSeconds <= 0f)
            {
                return;
            }
            foreach (List<AudioClip> clips in UISoundsPatch.uiSoundsClips)
            {
                if (clips == null)
                {
                    continue;
                }
                foreach (AudioClip clip in clips)
                {
                    // Only clips whose audio data is still usable take part in duration limiting.
                    if (IsClipUsable(clip))
                    {
                        LimitedClips[clip] = maxSeconds;
                    }
                }
            }
        }

        // UI sound clips are preloaded, so their registered limit follows the config value at load
        // time. This re-registers every loaded UI clip with the current value when the setting
        // changes so subsequently triggered sounds use the new limit immediately (sounds already
        // playing are not cut).
        internal static void ReregisterUiSoundLimits()
        {
            RebuildLimitedClips();
            float maxSeconds = UISoundsMaxLength.Value;
            if (maxSeconds <= 0f)
            {
                LogSource.LogInfo("UI 音效时长限制已关闭（0=不限），已清除全部登记");
                return;
            }
            LogSource.LogInfo("UI 音效时长限制已更新为 " + maxSeconds.ToString("F0") + "s，对之后触发的音效即时生效");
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
        }

        private static readonly List<DuckTask> duckTasks = new List<DuckTask>();

        // One task per channel: a new trigger on the same channel removes the old task, inherits the
        // original baseline volume, restores it immediately and restarts the timing window. This keeps
        // the old task's Stop() from cutting the new sound and prevents a fading volume from becoming
        // the baseline for the next task.
        internal static void ScheduleDuck(AudioSource source, float maxSeconds, AudioClip clip = null)
        {
            if (source == null)
            {
                return;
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
                EndTime = now + maxSeconds
            });
            LogSource.LogInfo("限时播放登记: 音效将在 " + maxSeconds.ToString("F0") + "s 后淡出停止");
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
                        LogSource.LogInfo("限时任务曲目已播完: 已恢复该声道音量");
                        continue;
                    }
                }
                if (!task.Source.isPlaying)
                {
                    task.Source.volume = task.OriginalVolume;
                    duckTasks.RemoveAt(i);
                    LogSource.LogInfo("限时任务声道已停止播放: 已恢复该声道音量");
                    continue;
                }
                float remaining = task.EndTime - now;
                if (remaining <= 0f)
                {
                    task.Source.Stop();
                    task.Source.volume = task.OriginalVolume;
                    duckTasks.RemoveAt(i);
                    LogSource.LogInfo("限时播放结束: 已停止并恢复该声道音量");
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
            internal float EndTime;
        }

        private static readonly List<OneShotPlayback> activeOneShots = new List<OneShotPlayback>();

        // Registers a one-shot playback for the clip's full duration so retired clips stay alive
        // until the playback finishes naturally or is stopped by the duration limit.
        internal static void RegisterOneShotPlayback(AudioClip clip, float durationSeconds)
        {
            if (clip == null)
            {
                return;
            }
            float endTime = Time.unscaledTime + Mathf.Max(0f, durationSeconds);
            for (int i = 0; i < activeOneShots.Count; i++)
            {
                if (activeOneShots[i].Clip == clip)
                {
                    if (endTime > activeOneShots[i].EndTime)
                    {
                        activeOneShots[i].EndTime = endTime;
                    }
                    return;
                }
            }
            activeOneShots.Add(new OneShotPlayback { Clip = clip, EndTime = endTime });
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
                if (activeOneShots[i].Clip == null || activeOneShots[i].EndTime <= now)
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
                        if (activeOneShots[o].Clip == clip && activeOneShots[o].EndTime > now)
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
                LimitedClips.Remove(clip);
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
            public string ZhDesc;
            public string ZhSection;
        }

        private static readonly List<LocalizedEntry> LocalizedEntries = new List<LocalizedEntry>();

        private ConfigEntry<T> BindLocalized<T>(string enSection, string zhSection, string key, string zhName,
            T defaultValue, string enDesc, string zhDesc,
            AcceptableValueBase acceptable = null, int? order = null, bool? isAdvanced = null)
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
            LocalizedEntries.Add(new LocalizedEntry { Attrs = attrs, ZhName = zhName, ZhDesc = zhDesc, ZhSection = zhSection });
            ApplyEntryLanguage(LocalizedEntries[LocalizedEntries.Count - 1]);
            return entry;
        }

        private static void ApplyEntryLanguage(LocalizedEntry loc)
        {
            bool zh = Language != null && Language.Value == ELanguage.Chinese;
            loc.Attrs.DispName = zh ? loc.ZhName : null;
            loc.Attrs.Description = zh ? loc.ZhDesc : null;
            loc.Attrs.Category = zh ? loc.ZhSection : null;
        }

        #endregion

        internal static List<AudioClip> ambientTrackArray = new List<AudioClip>();
        internal static ManualLogSource LogSource;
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
        internal static List<string> ambientTrackNamesArray = new List<string>();
        internal static List<AudioClip> hideoutTrackArray = new List<AudioClip>();
        internal static List<string> hideoutTrackNamesArray = new List<string>();
        internal static bool HasFinishedLoadingHideoutAudio = false;
        internal static MusicPlayerBehaviour Behaviour;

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
                // 未配置自定义主菜单音乐时，声道仍由游戏混音组控制，只修复残留的 0 音量，
                // 不套用自定义声道的滑条换算，避免与游戏混音器重复衰减。
                float target = Plugin.IsNullOrEmpty(MenuMusicPatch.menuTrackList) ? 1f : GetMenuMusicTargetVolume();
                float volume = source.volume;
                if (Mathf.Abs(volume - target) <= 0.001f)
                {
                    return;
                }
                DG.Tweening.DOTween.Kill(source);
                source.volume = target;
                LogSource?.LogInfo("主菜单音乐声道音量已同步为 " + target.ToString("F2")
                    + "（" + context + "，原音量 " + volume.ToString("F2") + "）");
            }
            catch (Exception e)
            {
                LogSource?.LogWarning("主菜单音乐声道音量恢复失败: " + e.Message);
            }
        }

        public override void Load()
        {
            LogSource = Log;

            #region LoadAudioPaths

            CreateFolderStructure();

            MenuMusicPatch.menuTrackList.AddRange(GetAudioFiles(MenuMusicDir));
            // Fallback folders: BepInEx\plugins\CustomMenuMusic\sounds is scanned when the plugin's
            // own menu music folder has no audio files.
            string legacyMenuMusicDir = Path.Combine(BepInEx.Paths.PluginPath, "CustomMenuMusic", "sounds");
            if (IsNullOrEmpty(MenuMusicPatch.menuTrackList)
                && Directory.Exists(legacyMenuMusicDir))
            {
                MenuMusicPatch.menuTrackList.AddRange(GetAudioFiles(legacyMenuMusicDir));
            }
            // Fallback folder: BepInEx\plugins\Soundtrack\sounds is scanned when the plugin's own
            // default soundtrack folder has no audio files.
            defaultTrackList.AddRange(GetAudioFiles(DefaultSoundtrackDir));
            string legacySoundtrackDir = Path.Combine(BepInEx.Paths.PluginPath, "Soundtrack", "sounds");
            if (IsNullOrEmpty(defaultTrackList)
                && Directory.Exists(legacySoundtrackDir))
            {
                defaultTrackList.AddRange(GetAudioFiles(legacySoundtrackDir));
            }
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
            string ambientSoundtrackSettings = "3. Ambient Soundtrack Settings";
            string customMenuMusicSettings = "2. Custom Menu Music Settings";
            string dynamicSoundtrackSettings = "4. Dynamic Soundtrack Settings";
            string durationLimitsSettings = "5. Duration Limits";
            string languageSettingsZh = "0. 语言设置";
            string generalSettingsZh = "1. 通用设置";
            string ambientSoundtrackSettingsZh = "3. 环境音乐设置";
            string customMenuMusicSettingsZh = "2. 主菜单音乐设置";
            string dynamicSoundtrackSettingsZh = "4. 战斗音乐设置";
            string durationLimitsSettingsZh = "5. 时长限制设置";
            string hideoutMusicSettings = "6. Hideout Music Settings";
            string hideoutMusicSettingsZh = "6. 藏身处音乐设置";

            // ConfigurationManager orders categories by first bind, so the bind order must keep the
            // first appearance of sections 0 -> 1 -> 2 -> 3 -> 4 -> 5 -> 6.
            Language = BindLocalized(languageSettings, languageSettingsZh, "Language", "Language / 语言",
                ELanguage.English,
                "Display language of this plugin's settings panel (English / 中文). Reopen the panel to see the change — no game restart needed.",
                "本插件设置面板的显示语言。切换后重新打开面板即可看到新语言，无需重启游戏。");
            Language.SettingChanged += (_, __) =>
            {
                foreach (var loc in LocalizedEntries)
                {
                    ApplyEntryLanguage(loc);
                }
                LogSource.LogInfo("语言切换为 " + (Language.Value == ELanguage.Chinese ? "中文" : "English") + "，重新打开配置面板即可看到");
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
                0.75f, "When wearing an active headset, all in-raid music volume will be multiplied by this value.\nI recommend setting this somewhere between 0 and 1, since the game is much noisier without an active headset",
                "佩戴已开启的耳机时，所有局内音乐音量会乘以此值。\n建议设在 0~1 之间：不戴耳机时游戏声音更嘈杂。",
                new AcceptableValueRange<float>(0f, 2f));
            CustomMenuMusicLength = BindLocalized(customMenuMusicSettings, customMenuMusicSettingsZh, "Menu Music playlist length (Minutes)", "主菜单歌单长度（分钟）",
                60, "The length of the playlist created for the main menu.\nNote: This setting's changes will take place either on game restart, or after a raid.",
                "为主菜单生成的歌单总长度（分钟）。\n注意：此设置在重启游戏或完成一局对战后生效。",
                new AcceptableValueRange<int>(0, 600), order: 0, isAdvanced: true);
            SoundtrackVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack volume", "环境音乐音量",
                0.05f, "Volume of the Ambient Soundtrack", "局内环境音乐的音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 3);
            SpawnMusicVolume = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Spawn music volume", "出生音乐音量",
                0.05f, "Volume of the music played on spawn", "每次进图出生时播放音乐的音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 2);
            SoundtrackPlaylist = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack playlist selection", "环境音乐歌单来源",
                ESoundtrackPlaylist.CombinedPlaylists,
                "- Map Specific Playlist Only: Playlist will only use music from the map's soundtrack folder. If it is empty, the default soundtrack folder will be used instead.\n- Combined Playlists: Playlist will combine music from the map's soundtrack folder and the default soundtrack folder.\n- Default Playlist Only: Playlist will only use music from the default soundtrack folder.",
                "- 仅地图专属歌单：只使用当前地图文件夹里的音乐；该文件夹为空时回退默认歌单。\n- 混合歌单（默认）：默认歌单与地图专属歌单一起随机。\n- 仅默认歌单：只使用默认歌单文件夹里的音乐。",
                order: 1);
            SoundtrackLength = BindLocalized(ambientSoundtrackSettings, ambientSoundtrackSettingsZh, "Ambient Soundtrack playlist length (Minutes)", "环境音乐歌单长度（分钟）",
                50, "The length of the Ambient playlist created for each raid.\nYou should keep this around 50 unless you have modified raid times.",
                "每局为环境音乐生成的歌单长度（分钟）。\n除非修改过对局时间，否则保持 50 左右即可。",
                new AcceptableValueRange<int>(0, 600), order: 0, isAdvanced: true);
            CombatAttackedEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when shot at (Seconds)", "被射击时战斗状态时长（秒）",
                12f, "The duration of the combat state when the player is shot at\nMake sure this is set less than \"Combat duration when hit (Seconds)\"",
                "被子弹射击（子弹从身边掠过）时战斗状态的持续秒数。\n请确保此值小于「被击中时战斗状态时长（秒）」。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatDangerEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when a shot is fired closeby (Seconds)", "附近开枪时战斗状态时长（秒）",
                12f, "The duration of the combat state when a gun is fired within the distance set by \"Shot distance combat trigger (meters)\"",
                "敌人在「枪声触发战斗的距离（米）」内开枪时，战斗状态的持续秒数。",
                new AcceptableValueRange<float>(0f, 600f));
            CombatGrenadeEntryTime = BindLocalized(dynamicSoundtrackSettings, dynamicSoundtrackSettingsZh, "Combat duration when a grenade explodes closeby (Seconds)", "附近手雷爆炸时战斗状态时长（秒）",
                12f, "The duration of the combat state when a gun is fired within the distance set by \"Shot distance combat trigger (meters)\"",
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
                new AcceptableValueRange<float>(0f, 1f), order: 8);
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
                new AcceptableValueRange<float>(0f, 2f), order: 0);
            SpawnMusicMaxLength = BindLocalized(durationLimitsSettings, durationLimitsSettingsZh, "Spawn music max length (Seconds)", "出生音乐最长时长（秒）",
                0f, "Maximum playback length of the spawn music in seconds. 0 = unlimited. When a track exceeds this length it fades out and stops at the limit, so the ambient soundtrack starts earlier.",
                "出生音乐的最长播放时长（秒）。0 = 不限制。超过上限的曲目会在到时自动淡出并停止，环境音乐随之更早开始。",
                new AcceptableValueRange<float>(0f, 3600f));
            RaidEndMusicMaxLength = BindLocalized(durationLimitsSettings, durationLimitsSettingsZh, "Death and Extract music max length (Seconds)", "死亡/撤离音乐最长时长（秒）",
                0f, "Maximum playback length of the death / extract results music in seconds. 0 = unlimited. When a track exceeds this length it fades out and stops at the limit.",
                "死亡/撤离结算音乐的最长播放时长（秒）。0 = 不限制。超过上限的曲目会在到时自动淡出并停止。",
                new AcceptableValueRange<float>(0f, 3600f));
            UISoundsMaxLength = BindLocalized(durationLimitsSettings, durationLimitsSettingsZh, "UI sounds max length (Seconds)", "UI 音效最长时长（秒）",
                0f, "Maximum playback length of the UI sounds in seconds. 0 = unlimited. When a sound exceeds this length it fades out and stops at the limit. Changes apply immediately to subsequently triggered sounds.",
                "界面音效的最长播放时长（秒）。0 = 不限制。超过上限的音效会在到时自动淡出并停止。修改即时生效（对之后触发的音效生效）。",
                new AcceptableValueRange<float>(0f, 3600f));
            UISoundsMaxLength.SettingChanged += (_, __) => ReregisterUiSoundLimits();

            // Section 6 is first bound after section 5 to preserve the 0..6 category order.
            // Default volume 0 = off, matching the vanilla silent hideout.
            HideoutMusicPlaylist = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music playlist source", "藏身处音乐歌单来源",
                EHideoutMusicPlaylist.MenuMusicPlaylist,
                "- Menu Music Playlist: entering the hideout pauses the main menu playlist; after loading finishes it resumes from the pause point at the Hideout music volume. Leaving the hideout returns to the menu music naturally.\n- Hideout Playlist: the main menu playlist is paused for the whole hideout visit while a separate HideoutMusic folder playlist (randomly filled up to the playlist length) plays; on leaving, it is parked and resumes from the same point on the next hideout visit.",
                "- 主菜单歌单：进入藏身处时暂停主菜单歌单，加载完成后从暂停处按藏身处音乐音量继续播放；退出藏身处后主菜单音乐自然延续。\n- 藏身处歌单：藏身处期间主菜单歌单保持暂停，改播 HideoutMusic 文件夹的独立歌单（按歌单长度随机填充）；退出时停靠，下次进入藏身处从暂停处继续。",
                order: 1);
            HideoutMusicVolume = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music volume", "藏身处音乐音量",
                0f, "Volume of the music played inside the hideout. 0 = off (default). Changes apply immediately.\nNote: with the \"Menu Music Playlist\" source this scales the resuming main menu music; with the \"Hideout Playlist\" source it is the dedicated hideout source's volume.",
                "藏身处内播放音乐的音量。0 = 关闭（默认）。修改即时生效。\n注意：「主菜单歌单」来源时缩放藏身处内续播的主菜单音乐；「藏身处歌单」来源时为独立藏身处声道音量。",
                new AcceptableValueRange<float>(0f, 1f), order: 2);
            HideoutMusicLength = BindLocalized(hideoutMusicSettings, hideoutMusicSettingsZh, "Hideout music playlist length (Minutes)", "藏身处音乐歌单长度（分钟）",
                60, "The length of the playlist created for the hideout (HideoutMusic folder). Changing it discards the current parked hideout playlist; the new one is built on the next hideout visit.\nOnly applies to the \"Hideout Playlist\" source; the \"Menu Music Playlist\" source keeps using the main menu playlist and its own length setting.",
                "为藏身处生成的歌单总长度（分钟）。修改会丢弃当前停靠的藏身处歌单，下次进入藏身处按新长度重建。\n仅对「藏身处歌单」来源生效；「主菜单歌单」来源沿用主菜单歌单及其长度设置。",
                new AcceptableValueRange<int>(0, 600), order: 0, isAdvanced: true);
            // Changing the hideout playlist length discards the parked hideout playlist and load state.
            HideoutMusicLength.SettingChanged += (_, __) => MusicPlayerBehaviour.ResetHideoutPlaylist();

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
            MenuMusicPatch.LoadAudioClips();
            UISoundsPatch.LoadUIClips();

            LogSource.LogInfo("plugin loaded!");
            LogSource.LogInfo("音乐文件夹位置: " + PluginDir);
            ModulePatch.Summarise("FavoriteMusicPlayer");
        }
    }
}
