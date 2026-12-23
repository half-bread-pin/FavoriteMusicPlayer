using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using System.Reflection;

namespace FavoriteMusicPlayer.Patches
{
    // 藏身处界面/世界显示与退出检测：维护 Plugin.HideoutShown。
    // 正常退出藏身处只隐藏界面、不卸载缓存的世界，因此显示与退出需分别由进出路径置位/清零。

    // 首次加载藏身处：HideoutGame 与藏身处世界已创建。
    public class HideoutStartPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(TarkovApplication.HideoutController.HideoutGameLoader), "OnHideoutStart");
            if (method == null)
            {
                Plugin.LogSource.LogError("HideoutStartPatch: 找不到 HideoutGameLoader.OnHideoutStart，藏身处检测补丁未生效");
            }
            return method;
        }

        [PatchPostfix]
        static void Postfix()
        {
            Plugin.HideoutShown = true;
        }
    }

    // 藏身处界面显示（含缓存世界的快速重进）。
    public class HideoutScreenShownPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(TarkovApplication.HideoutController.HideoutEntrance), "ShowHideoutScreen");
            if (method == null)
            {
                Plugin.LogSource.LogError("HideoutScreenShownPatch: 找不到 HideoutEntrance.ShowHideoutScreen，藏身处界面检测补丁未生效");
            }
            return method;
        }

        [PatchPostfix]
        static void Postfix()
        {
            Plugin.HideoutShown = true;
        }
    }

    // 藏身处加载器自身的退出路径：返回主菜单按钮（HideoutScreenOverlay.OnReturnToHomeScreen）绑定的委托目标。
    // 该方法体同时被内联进 HideoutController.HideHideout，因此两处退出补丁都需保留。
    public class HideoutExitLoaderPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(TarkovApplication.HideoutController.HideoutGameLoader), "HideHideout");
            if (method == null)
            {
                Plugin.LogSource.LogError("HideoutExitLoaderPatch: 找不到 HideoutGameLoader.HideHideout，藏身处退出检测补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        static void Prefix()
        {
            Plugin.HideoutShown = false;
        }
    }

    // 返回主菜单时游戏的藏身处退出入口。
    public class HideoutExitControllerPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(TarkovApplication.HideoutController), "HideHideout");
            if (method == null)
            {
                Plugin.LogSource.LogError("HideoutExitControllerPatch: 找不到 HideoutController.HideHideout，藏身处退出检测补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        static void Prefix()
        {
            Plugin.HideoutShown = false;
        }
    }

    // 完整卸载藏身处（登出/重连/进 raid/重初始化）。
    public class HideoutUnloadPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(TarkovApplication.HideoutController), "UnloadHideout");
            if (method == null)
            {
                Plugin.LogSource.LogError("HideoutUnloadPatch: 找不到 HideoutController.UnloadHideout，藏身处卸载检测补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        static void Prefix()
        {
            Plugin.HideoutShown = false;
        }
    }
}
