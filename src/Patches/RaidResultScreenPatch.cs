using EFT.UI.SessionEnd;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using System.Reflection;

namespace FavoriteMusicPlayer.Patches
{
    // 死亡/撤离结算界面显示时开始结算音乐的时长限制倒计时。
    // PlayEndGameSound 在过场黑屏期间就已播放结算音乐，结算界面数秒后才真正显示。
    public class RaidResultScreenPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(SessionResultExitStatus), "Show",
                new[] { typeof(SessionResultExitStatus.ExitStatusScreenController) });
            if (method == null)
            {
                Plugin.LogSource.LogError("RaidResultScreenPatch: 找不到 SessionResultExitStatus.Show(ExitStatusScreenController)，结算音乐限时补丁未生效");
            }
            return method;
        }

        [PatchPostfix]
        static void Postfix()
        {
            RaidEndMusicPatch.OnResultsScreenShown();
        }
    }
}
