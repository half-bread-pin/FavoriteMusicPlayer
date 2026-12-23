using System;
using System.Linq;
using Comfort.Common;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace FavoriteMusicPlayer.Patches
{
    // 每个补丁对应一种战斗状态触发源；任何触发只会延长 combatTimer，不会缩短。
    public class ShotAtPatch : ModulePatch
    {
        // 5.0 中 BodyPartCollider 位于全局命名空间；用其原生类指针做精确类型比较，
        // 避免托管包装对象按声明基类缓存时 GetType() 失真。
        private static readonly IntPtr BodyPartColliderClass =
            Il2CppInterop.Runtime.IL2CPP.GetIl2CppClass("Assembly-CSharp.dll", "", "BodyPartCollider");

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(FlyingBulletSoundPlayer), "PlaySound",
                new[] { typeof(EFT.Ballistics.Shot), typeof(Vector3), typeof(Vector3) });
            if (method == null)
            {
                Plugin.LogSource.LogError("ShotAtPatch: 找不到 FlyingBulletSoundPlayer.PlaySound，被击中音效战斗触发补丁未生效");
            }
            return method;
        }

        // PlaySound 对超出 _minMaxRadius.y 的远处枪声提前返回，且子弹命中玩家身体部位碰撞体时
        // 也直接 InsertId 后返回、不启动掠过声协程；Postfix 仍会执行，因此镜像这两处提前返回条件，
        // 只让实际进入掠过播放流程的枪声触发战斗。
        [PatchPostfix]
        private static void Postfix(FlyingBulletSoundPlayer __instance, Vector3 normal, EFT.Ballistics.Shot shot)
        {
            if (__instance == null || normal.magnitude > __instance._minMaxRadius.y)
            {
                return;
            }
            if (shot != null)
            {
                EFT.Ballistics.BallisticCollider hit = shot.HittedBallisticCollider;
                // 与原生一致按精确运行时类比较（不是 is/TryCast）：仅 BodyPartCollider 命中会跳过协程。
                if (hit != null && hit.ObjectClass == BodyPartColliderClass)
                {
                    return;
                }
            }
            if (Plugin.combatTimer < Plugin.CombatAttackedEntryTime.Value)
            {
                Plugin.combatTimer = Plugin.CombatAttackedEntryTime.Value;
                Plugin.LogSource.LogInfo("Player shot at. Combat Timer set to " + Plugin.combatTimer);
            }
            else
            {
                Plugin.LogSource.LogInfo("Player shot at");
            }
        }
    }

    public class PlayerFiringPatch : ModulePatch
    {
        internal static bool playerFired = false;

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(Player), nameof(Player.OnMakingShot));
            if (method == null)
            {
                Plugin.LogSource.LogError("PlayerFiringPatch: 找不到 Player.OnMakingShot，开枪战斗触发补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        private static bool Prefix(Player __instance)
        {
            Player player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || __instance != player)
            {
                return true;
            }
            playerFired = true;
            if (Plugin.combatTimer < Plugin.CombatFireEntryTime.Value)
            {
                Plugin.combatTimer = Plugin.CombatFireEntryTime.Value;
                Plugin.LogSource.LogInfo("Player fired. Combat timer set to " + Plugin.CombatFireEntryTime.Value);
            }
            else
            {
                Plugin.LogSource.LogInfo("Player fired");
            }
            return true;
        }
    }

    // 受击触发：所有经过 ActiveHealthController.ApplyDamage 的伤害（含环境/流血等 DoT）都经过此入口，
    // 按伤害类型过滤后延长战斗计时。
    public class DamageTakenPatch : ModulePatch
    {
        // 爆炸破片（GrenadeFragment）与温压爆炸（ThermobaricExplosion）同样视为爆炸命中。
        private static readonly List<string> damageTypeList = new List<string>()
        {
            "Explosion", "Blunt", "Sniper", "Bullet", "Melee", "Landmine", "GrenadeFragment", "ThermobaricExplosion"
        };

        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(EFT.HealthSystem.ActiveHealthController), "ApplyDamage",
                new[] { typeof(EBodyPart), typeof(float), typeof(EFT.Ballistics.DamageInfo) });
            if (method == null)
            {
                Plugin.LogSource.LogError("DamageTakenPatch: 找不到 ActiveHealthController.ApplyDamage，受击战斗触发补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        private static void Prefix(EFT.HealthSystem.ActiveHealthController __instance, EFT.Ballistics.DamageInfo damageInfo)
        {
            Player player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || __instance.Player != player)
            {
                return;
            }
            if (damageTypeList.Contains(damageInfo.DamageType.ToString()))
            {
                if (Plugin.combatTimer < Plugin.CombatHitEntryTime.Value)
                {
                    Plugin.combatTimer = Plugin.CombatHitEntryTime.Value;
                    Plugin.LogSource.LogInfo("Player hit. Combat timer set to " + Plugin.CombatHitEntryTime.Value);
                }
                else
                {
                    Plugin.LogSource.LogInfo("Player hit");
                }
            }
        }
    }

    public class ShotFiredNearPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            var method = AccessTools.Method(typeof(WeaponSoundPlayer), nameof(WeaponSoundPlayer.FireBullet));
            if (method == null)
            {
                Plugin.LogSource.LogError("ShotFiredNearPatch: 找不到 WeaponSoundPlayer.FireBullet，近距枪声战斗触发补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        private static bool Prefix(Vector3 shotPosition)
        {
            Player player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || player.PlayerBones == null)
            {
                return true;
            }
            float distance = Vector3.Distance(player.PlayerBones.BodyTransform.position, shotPosition);
            if (distance < Plugin.ShotNearCutoff.Value)
            {
                if (PlayerFiringPatch.playerFired == true)
                {
                    PlayerFiringPatch.playerFired = false;
                    return true;
                }
                if (Plugin.combatTimer < Plugin.CombatDangerEntryTime.Value)
                {
                    Plugin.combatTimer = Plugin.CombatDangerEntryTime.Value;
                    Plugin.LogSource.LogInfo("Player shot near. Combat Timer set to " + Plugin.combatTimer);
                }
            }
            else
            {
                Plugin.LogSource.LogInfo("Enemy shot fired past cutoff distance");
            }
            return true;
        }
    }

    public class GrenadePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            // Grenade 同时有同名无参实例方法 Explosion()（内部调用静态版）；
            // 按名查找会先匹配无参版本导致 Prefix 的 grenadePosition 绑定失败，
            // 因此按 IsStatic 选取带 Vector3 参数的静态重载。
            var method = typeof(Grenade).GetMethods()
                .FirstOrDefault(m => m.Name == nameof(Grenade.Explosion) && m.IsStatic);
            if (method == null)
            {
                Plugin.LogSource.LogError("GrenadePatch: 找不到 Grenade.Explosion（static），手雷爆炸战斗触发补丁未生效");
            }
            return method;
        }

        [PatchPrefix]
        private static bool Prefix(Vector3 grenadePosition)
        {
            Player player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || player.PlayerBones == null)
            {
                return true;
            }
            float distance = Vector3.Distance(player.PlayerBones.BodyTransform.position, grenadePosition);
            if (distance < Plugin.GrenadeNearCutoff.Value)
            {
                if (PlayerFiringPatch.playerFired == true)
                {
                    PlayerFiringPatch.playerFired = false;
                    return true;
                }
                if (Plugin.combatTimer < Plugin.CombatGrenadeEntryTime.Value)
                {
                    Plugin.combatTimer = Plugin.CombatGrenadeEntryTime.Value;
                    Plugin.LogSource.LogInfo("Grenade explosion near. Combat timer set to " + Plugin.combatTimer);
                }
            }
            else
            {
                Plugin.LogSource.LogInfo("Grenade explosion past cutoff distance");
            }
            return true;
        }
    }
}
