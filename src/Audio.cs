using UnityEngine;

namespace FavoriteMusicPlayer
{
    // Shared AudioSource references for the plugin's own playback channels.
    public static class Audio
    {
        public static AudioSource soundtrackAudioSource;
        public static AudioSource spawnAudioSource;
        public static AudioSource combatAudioSource;
        public static AudioSource menuMusicAudioSource;
        public static AudioSource hideoutAudioSource;

        public static void SetClip(AudioSource audiosource, AudioClip clip)
        {
            audiosource.clip = clip;
        }

        public static void AdjustVolume(AudioSource audiosource, float volume)
        {
            audiosource.volume = volume;
        }
    }
}
