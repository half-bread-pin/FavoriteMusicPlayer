using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;

namespace FavoriteMusicPlayer.Patches
{
    // 出图（raid 世界销毁）时置 InRaid = false。
    public class OnGameWorldDisposePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = typeof(GameWorld).GetMethod(
                "Dispose",
                BindingFlags.Instance | BindingFlags.Public);
            if (method == null)
            {
                Plugin.LogSource.LogError("OnGameWorldDisposePatch: 找不到 GameWorld.Dispose，出图检测补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        static void Prefix()
        {
            bool wasInRaid = Plugin.InRaid;
            Plugin.InRaid = false;
            if (wasInRaid)
            {
                // Leaving the raid: stop and reset all raid playback state before the results/menu screen.
                MusicPlayerBehaviour.OnRaidWorldDisposed();
            }
        }
    }
}
