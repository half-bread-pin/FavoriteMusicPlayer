using System.Reflection;
using EFT;
using SPTushonka.Reflection.Patching;

namespace FavoriteMusicPlayer.Patches
{
    // 进图（raid 世界开始）时置 InRaid = true。
    public class OnGameWorldStartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = typeof(GameWorld).GetMethod(
                "OnGameStarted",
                BindingFlags.Instance | BindingFlags.Public);
            if (method == null)
            {
                Plugin.LogSource.LogError("OnGameWorldStartPatch: 找不到 GameWorld.OnGameStarted，进图检测补丁未生效");
            }
            return method;
        }

        [PatchPostfix]
        static void Postfix(GameWorld __instance)
        {
            // 商人拜访/对话场景的 NarrateGameWorld 也会调用 GameWorld.OnGameStarted，但它不是 raid，
            // 且世界销毁时不经过 GameWorld.Dispose；若标记为 raid，InRaid 会永久残留并跳过主菜单音乐音量恢复。
            if (__instance != null && __instance.TryCast<NarrateGameWorld>() != null)
            {
                return;
            }
            // 非藏身处世界开始时清除可能残留的藏身处界面标记（藏身处加载中止/切换场景时兜底）。
            if (__instance != null && __instance.LocationId != "hideout")
            {
                Plugin.HideoutShown = false;
            }
            Plugin.InRaid = true;
            RaidEndMusicPatch.OnNewRaidStarted();
        }
    }
}
