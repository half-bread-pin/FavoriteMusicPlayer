using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using System.Reflection;
using HeadsetClass = EFT.InventoryLogic.Headphones;

namespace FavoriteMusicPlayer.Patches
{
    // 未在 Plugin.Load 中启用：耳机倍率由 MusicPlayerBehaviour.VolumeSetter 每帧按装备计算。
    public class HeadsetPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(Player), nameof(Player.UpdatePhones));
        }

        [PatchPostfix]
        private static void Postfix(Player __instance)
        {
            if (__instance == Singleton<GameWorld>.Instance?.MainPlayer)
            {
                InventoryEquipment equipment = __instance.Equipment;
                if (equipment == null)
                {
                    Plugin.headsetMultiplier = 1f;
                    return;
                }
                CompoundItem headwear = equipment.GetSlot(EquipmentSlot.Headwear)?.ContainedItem?.TryCast<CompoundItem>();
                HeadsetClass headset = equipment.GetSlot(EquipmentSlot.Earpiece)?.ContainedItem?.TryCast<HeadsetClass>();
                if (headset == null && headwear != null)
                {
                    var items = ItemExtensions.GetAllItemsFromCollection(headwear);
                    if (items != null)
                    {
                        foreach (Item item in items)
                        {
                            HeadsetClass candidate = item != null ? item.TryCast<HeadsetClass>() : null;
                            if (candidate != null)
                            {
                                headset = candidate;
                                break;
                            }
                        }
                    }
                }
                if (headset != null)
                {
                    Plugin.headsetMultiplier = Plugin.HeadsetMultiplier.Value;
                }
                else
                {
                    Plugin.headsetMultiplier = 1f;
                }
            }
        }
    }
}
