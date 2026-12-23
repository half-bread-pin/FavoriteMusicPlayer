# AGENTS.md — AI 编程助手指南

> 根据原 [Bobby's Music Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) 项目（作者 BobbyRenzobbi）由 ZCode（AI 编程助手）编写移植。感谢原作者的开源分享与 SPT 社区的开发文档，本项目得以完成向 SPT 5.0.0（EFT 1.3.5.1.48982，IL2CPP）的移植。

本仓库是 FavoriteMusicPlayer（BepInEx 客户端插件，原 Bobby's Music Player 的 SPT 5.0.0 移植版）。给在此仓库工作的 AI 助手（或新工程师）的上下文。4.x（SPT 4.0.13 / 4.1.6-4.1.7）冻结线在 `spt-4.1` 分支，不在本分支维护。

## 硬性约束

- **游戏安装目录（默认 `E:\ETF_5`）绝对只读**。构建时从中只读引用 DLL（csproj 的 `GameDir` 属性可覆盖），绝不写入；需要游戏目录已运行过一次以生成 `BepInEx\interop` 程序集。发布物由用户手动复制进游戏。
- 目标框架是 **net10.0**（SPT 5.0.0 平台：EFT 1.3.5.1.48982，IL2CPP + BepInXDX/BepInEx 6 + .NET 10）。构建需 .NET 10 SDK。切换分支后如构建报残留产物，清理 `src/bin`、`src/obj`（4.x 的 netstandard2.1 产物不通用）。
- 插件 GUID `com.halfbreadpin.favoritemusicplayer` **不可更改**（cfg 配置文件按 GUID 命名，改了会导致用户配置失效；与原版 mod 冲突检测也靠 GUID——不得改回原作者 GUID）；GUID 未变，4.x 的 cfg 可直接沿用。插件名（BepInPlugin Name）为 `FavoriteMusicPlayer`（ConfigurationManager 面板标题 = Name+Version，即 "FavoriteMusicPlayer 2.0.0"，版本号升级自动跟随——升版本只改 `Plugin.cs` 的 BepInPlugin Version 与 `Common.props` 的 Version/AssemblyVersion/FileVersion 三处，cfg 不受影响）。BepInEx 日志源随插件名变为 `FavoriteMusicPlayer`。发布压缩包命名沿用 `Username-ModName` 规范（与游戏内标题无关），当前线为 `FavoriteMusicPlayer-2.0.0-5.0.0.zip`。
- **分支**：`main` = SPT 5.0 线（v2.0.0，产物 `dist/5.0.0/`）；`spt-4.1` 分支 + tag `v1.1.0-spt4.1` = 冻结的 4.x 线（4.0.13 / 4.1.6-4.1.7 双 csproj，产物 `dist/4.0.13/`、`dist/4.1.6/`）。两条线独立维护、**不互相合并**；4.x 压缩包留在 `spt-4.1` 分支及其 tag/Release。
- 与原版 Bobby's Music Player **互斥**（补丁目标相同，同时安装会双重播放）。
- **IL2CPP / SPT 5.0 编码约束**：
  - 插件基类是 `BasePlugin`（只有 `Load()`，不是 MonoBehaviour）；每帧逻辑放在通过 `AddComponent<MusicPlayerBehaviour>()` 添加的 MonoBehaviour 里，自定义 MonoBehaviour 必须提供 `public X(IntPtr pointer) : base(pointer)` 构造。
  - 补丁统一走 `SPTushonka.Reflection.Patching.ModulePatch` + `[PatchPrefix]`/`[PatchPostfix]` + `Enable()`；禁止直接 `[HarmonyPatch]`/`PatchAll`（SPT0014），没有 transpiler / IL 修改。
  - 游戏字段在 interop 中是属性：Harmony 的 `___字段` 注入失效，直接通过 `__instance._xxx` 访问。
  - 被内联的方法（SPT0001/SPT0002）与共享方法（SPT0003）补丁不生效或误触发；选目标前先看 interop 的 `[CallerCount]` / `[InlinedInto]` 属性。
  - 不要引用 `BepInEx\unity-libs\UnityEngine.*.dll`（未包装的 Unity 程序集，`MonoBehaviour` 没有 `IntPtr` 构造）；UnityEngine 类型同样从 `BepInEx\interop` 引用。
  - IL2CPP 集合/委托按 interop 类型使用：`Il2CppReferenceArray<T>`、`Il2CppSystem.Action`、`.TryCast<T>()`、`.AsManaged()` 等；主线程约束依赖 `[BepInDependency("com.sptushonka.core")]`。

## 仓库结构

```
src/                          源码（在此开发）
  ├─ FavoriteMusicPlayer.csproj   5.0 单项目（net10.0，GameDir=E:\ETF_5，DistLine=5.0.0）
  ├─ Common.props                 公共构建配置（net10.0 引用 / CopyToDist）
  ├─ Plugin.cs                    BasePlugin 入口 + Load() + 配置绑定 + 音频加载 + 时长限制
  ├─ MusicPlayerBehaviour.cs      MonoBehaviour（IntPtr 构造）：Update 状态机 + 自建 AudioSource + 藏身处逻辑
  ├─ Scheduler.cs                 帧驱动定时队列（替代 4.x 的 StaticManager.WaitSeconds）
  ├─ Audio.cs                     静态 AudioSource 持有（5 个声道）
  ├─ Jukeboxes.cs                 MenuMusicJukebox / SoundtrackJukebox / HideoutMusicJukebox
  ├─ AudioDecoder.cs              纯托管音频解码（WAV/AIFF/OGG/MPEG → AudioClip）
  ├─ Patches/                     按 5.0 目标重写的补丁（9 个文件、18 个 ModulePatch 类：17 个启用 + 未启用的 HeadsetPatch）
  └─ ThirdParty/                  NVorbis（MIT © 2020 Andrew Ward；Floor0/Residue0 部分源自 Xiph.Org libvorbis，BSD-3-Clause）、NLayer（MIT © 2018 Mark Heath, Andrew Ward & Contributors；LayerDecoderBase/LayerIIIDecoder 含 Fluendo S.A. 双许可部分）
dist/5.0.0/BepInEx/plugins/FavoriteMusicPlayer/  构建产物（已 gitignore，不入库；经 Releases 分发，压缩包解压即入 SPT 根目录）
docs/                          音乐文件夹对照文档（中/英）
tools/create_dist_tree.sh      重新生成 dist/5.0.0 文件夹树（仅 5.0.0 版本线）
README.md / README_EN.md       面向用户的说明（中/英）
```

## 构建与验证

```powershell
cd src
dotnet build FavoriteMusicPlayer.csproj -c Release       # SPT 5.0.0 → dist\5.0.0\BepInEx\plugins\FavoriteMusicPlayer\
```

- .NET 10 SDK，无需 Visual Studio，无 NuGet 包依赖（离线可构建）；`src/ThirdParty` 内置 NVorbis/NLayer 源码
- 所有引用来自 `$(GameDir)`（默认 `E:\ETF_5`，`-p:GameDir="..."` 覆盖），全部 `<Private>false</Private>` 只读引用：`BepInEx\core\*.dll`（`BepInEx.Core`、`BepInEx.Unity.Common`、`BepInEx.Unity.IL2CPP`、`0Harmony`、`Il2CppInterop.*`）、`BepInEx\interop\*.dll`（排除 `__Generated.dll`）、`BepInEx\plugins\sptushonka\SPTushonka.*.dll`
- **发布流程**：`dotnet build`（CopyToDist 复制 DLL、LICENSE 与 THIRD-PARTY-NOTICES.txt）→ 运行 `tools/create_dist_tree.sh` 生成 `dist/5.0.0` 的完整音乐文件夹树与各文件夹的双语 `aboutThisFolder.txt`（脚本从 `FavoriteMusicPlayer.csproj` 的 `<DistLine>` 读取版本线，也可用参数或 `DIST_VERSION` 覆盖；新增音乐文件夹必须同步加进该脚本）→ 打压缩包（如 `FavoriteMusicPlayer-2.0.0-5.0.0.zip`）。漏跑脚本会发布出"只有 DLL"的残缺压缩包
- `Common.props` 的 `DefaultItemExcludes` 已排除 `obj/**;bin/**`，防止构建产物混入源码通配；`src/bin`、`src/obj` 已 gitignore
- 5.0 处于 Bleeding Edge：引用版本固定；`BepInEx\interop` 只有 Il2CppInterop 包装（无方法体），补丁目标是否可钩靠 interop 的 `[CallerCount]`/`[InlinedInto]` 属性判断，方法体逻辑用 REA 或工作区的 `..\tools\isildump`、`..\tools\interopinfo`（不属于仓库）查看
- 日志排障：`<游戏目录>\BepInEx\LogOutput.log`（插件日志源 `FavoriteMusicPlayer`，含 `plugin loaded!`、`ModulePatch.Summarise("FavoriteMusicPlayer")` 输出的 `FavoriteMusicPlayer: N patch(es) applied` 行、补丁失败时的 `找不到 ...` 错误）；SPT 自身日志在 `tushonka.log`；`LogOutput.log` 含 NUL 字节，git-bash 的 grep 需 `-a`

## 架构

**Plugin.cs**（`BasePlugin`，`[BepInPlugin("com.halfbreadpin.favoritemusicplayer", "FavoriteMusicPlayer", "2.0.0")]`、`[BepInDependency("com.sptushonka.core")]`）
- `Load()`：创建音乐文件夹 → 枚举音频（白名单扩展名）→ 绑定配置（BindLocalized 双语，顺序 0→6）→ `AddComponent<MusicPlayerBehaviour>()` → 逐个 try/catch 启用 17 个 `ModulePatch` → `MenuMusicPatch.LoadAudioClips()` / `UISoundsPatch.LoadUIClips()` → `ModulePatch.Summarise("FavoriteMusicPlayer")`
- 音频加载：`Plugin.AsyncRequestAudioClip`（唯一的异步加载入口）→ `AudioDecoder.Decode(path)`：后台任务纯托管解码（WAV/AIFF 自解析、OGG 用 NVorbis、MP2/MP3 用 NLayer）→ 主线程 `AudioClip.Create(name, lengthSamples, channels, frequency, false)` + `SetData`，并设置 `hideFlags = HideFlags.DontUnloadUnusedAsset` 仅防止 `Resources.UnloadUnusedAssets` 卸载运行时音频数据（不保证抵抗场景切换/音频引擎重置，失效恢复依赖校验/重载）。运行时校验助手 `Plugin.IsClipUsable`（`clip != null && samples > 0 && channels > 0 && length > 0`，异常返回不可用）与 `AnyClipUnusable` 供所有加载/选曲/播放路径检测失效 clip。死亡/撤离曲目在 raid 开始时由 `RaidEndMusicPatch.PrepareForRaid` 在后台预先异步加载，触发时若尚未就绪则回退原版结算音效。SPT 5.0 的游戏构建移除了 Unity 的音频加载模块（`UnityWebRequestMultimedia.GetAudioClip` 不可用），因此不再走 Unity 解码
- 白名单 `Plugin.AudioExtensions`：`.wav` `.ogg` `.mp2` `.mp3` `.aiff`（4.x 的 `.s3m/.it/.mod/.xm/.xma/.vag` 不再加载；`.flac` 不支持）
- `Plugin.PlayMenuMusic()` = `GUISounds.PlayNextMenuTrack()`（由 `MenuMusicPatch` prefix 接管）
- **音乐文件夹映射**（`Plugin.MapFolderNames`，大小写不敏感，未知 ID 回退默认歌单）：
  `bigmap→customs, factory4_day|factory4_night|factory_event→factory, Icebreaker→icebreaker, Interchange→interchange, laboratory|laboratory_dark|laboratory_event→labs, Labyrinth→labyrinth, Lighthouse|Lighthouse2→lighthouse, RezervBase→reserve, Sandbox|Sandbox_high|Sandbox_start→ground_zero, Shoreline→shoreline, TarkovStreets→streets, Terminal|Terminal_ui→terminal, Woods→woods`

**MusicPlayerBehaviour.cs**（MonoBehaviour，`public MusicPlayerBehaviour(IntPtr pointer) : base(pointer)`）
- `Update()`：`Scheduler.Tick()` → 藏身处检测（公式见藏身处章节）→ 进出边沿 → `MenuMusicJukebox.MenuMusicControls()` → 分支：藏身处（`UpdateHideoutMusic`）/ `!InRaid`（菜单：重载菜单歌单与 UI 音效、重置 raid 状态、`ProcessDucks`）/ raid（懒建 3 个自建 AudioSource：`gameObject.AddComponent<AudioSource>()`；`PrepareRaidAudioClips`；`CombatMusic` 淡入淡出 lerp；`VolumeSetter` 室内 × 耳机倍率，耳机每帧读取装备槽位/头盔内耳机判断；`PlaySpawnMusic` / `ProcessSpawnFade`；点唱机；`ProcessDucks`）

**Scheduler.cs**：帧驱动定时队列，替代 4.x 的 `StaticManager.WaitSeconds`（5.0 已不存在）。`Schedule(delay, callback)` 返回 `ScheduledTimer` 令牌，`Cancel(token)` 取消，`Tick()` 在 `Update()` 主线程推进并按到期时间回调（先移除到期项再回调，回调异常只记日志）。

**Audio.cs**：静态 AudioSource 持有：`soundtrackAudioSource`、`spawnAudioSource`、`combatAudioSource`、`menuMusicAudioSource`、`hideoutAudioSource`；`SetClip` / `AdjustVolume` 辅助。

**Jukeboxes.cs**：`MenuMusicJukebox` / `SoundtrackJukebox` / `HideoutMusicJukebox`（语义同 4.x：小键盘 2/4/5/6 = 重播/上一首/下一首/暂停；所有曲目计时用 `Scheduler`）。`MenuMusicJukebox.menuMusicTimer` 保存主菜单曲目计时，`CancelTimer()` 取消。

**Patches/**：9 个文件共 18 个 `ModulePatch` 类（17 个启用，另有未启用的 `HeadsetPatch`），见下表。

**AudioDecoder.cs / ThirdParty/**：纯托管解码器（WAV/AIFF 解析器 + NVorbis + NLayer），把 PCM 转成 `AudioClip`。

## 补丁目标清单（SPT 5.0.0 / EFT 1.3.5.1.48982，已按 5.0 interop 与 GameAssembly 核验）

| 补丁类 | 目标方法（5.0） | 要点 |
|---|---|---|
| MenuMusicPatch | `GUISounds.PlayNextMenuTrack()` Prefix | 接管主菜单每曲选择：自定义歌单来自 `CustomMenuMusic\sounds`；文件夹为空时使用当前活动菜单歌单（`_menuPlaylist` 合并 base 与 overlay 后的活跃曲目，即 `Rebuild()` 后的 `_activeTracks`，含游戏默认与 overlay/替换音乐）并洗牌（点唱机同样覆盖默认音乐）；每次播放前 `StopMenuBackgroundMusic()`，用 `Scheduler` 排下一首（回调 `Plugin.PlayMenuMusic()` → `GUISounds.PlayNextMenuTrack()`）；自定义歌单异步加载完成前放行原版；加载跳过不可用 clip，选中 clip 不可用时回退原版并重新加载歌单 |
| MenuMusicStopCoroutinePatch | `GUISounds.StopAudioCallbackCoroutine()` Postfix | 游戏取消自身播完等待时同步 `MenuMusicJukebox.CancelTimer()` |
| UISoundsPatch | `GUISounds.PlayUISound(EUISoundType)` Prefix | 8 个 `UISounds\<文件夹>` ↔ 原 8 个 `EUISoundType`：QuestCompleted / QuestFailed / QuestFinished / QuestStarted / QuestSubTrackComplete / PlayerIsDead / ErrorMessage / TradeOperationComplete；经 `TryPlaySound(clip, out source)` 一次性播放（`RegisterOneShotPlayback(clip, clip.length)`）并 `ScheduleDuck(source, maxSeconds, clip)` 限时；加载跳过不可用 clip，选中 clip 不可用时（无进行中重载时）回退原版并触发 `LoadUIClips()` 重载。5.0 `EUISoundType` 由 44 个扩到 89 个（新增 MainQuest*/Season*/Passcode*/Shop*/GenericPopup* 等），未映射的新槽位回退原版 |
| RaidEndMusicPatch | `GUISounds.PlayEndGameSound(EEndGameSoundType)` Prefix | 死亡 = `ArenaLose`（DeathMusic），撤离 = `ArenaWin`（ExtractMusic）；曲目在后台预先异步加载（校验可用性），就绪时 `TryPlaySound` 一次性播放（`RegisterOneShotPlayback`）并登记待启动时长限制（`Time.unscaledTime`），由 `RaidResultScreenPatch` 在结算界面显示时启动 `ScheduleDuck(source, maxSeconds, clip)`，未就绪/已失效则回退原版结算音效 |
| RaidResultScreenPatch | `EFT.UI.SessionEnd.SessionResultExitStatus.Show(ExitStatusScreenController)` Postfix | 死亡/撤离结算界面真正显示时调用 `RaidEndMusicPatch.OnResultsScreenShown()`：用 `Time.unscaledTime` 计算已播放时长，曲子已自然播完（`elapsed >= clip.length`）直接返回；若结算音乐仍在播放且剩余时长超过 `RaidEndMusicMaxLength`，从此刻开始限时倒计时 |
| ShotAtPatch | `FlyingBulletSoundPlayer.PlaySound(Shot, Vector3, Vector3)` Postfix | 被射击（子弹从身边掠过）触发战斗 |
| PlayerFiringPatch | `Player.OnMakingShot(IWeapon, Vector3)` Prefix | 自己开枪触发；只处理 `__instance == MainPlayer` |
| DamageTakenPatch | `EFT.HealthSystem.ActiveHealthController.ApplyDamage(EBodyPart, float, DamageInfo)` Prefix | 过滤 `__instance.Player == MainPlayer` 与伤害类型：Explosion、Blunt、Sniper、Bullet、Melee、Landmine、GrenadeFragment、ThermobaricExplosion（5.0 的 `Player.ReceiveDamage` 已无调用点，改用此入口） |
| ShotFiredNearPatch | `WeaponSoundPlayer.FireBullet(Ammo, Vector3 shotPosition, Vector3 shotDirection, bool multiShot = false)` Prefix | 近距枪声触发 |
| GrenadePatch | `Grenade.Explosion` 静态重载（按 `IsStatic` 选取） | 手雷爆炸触发（仍有同名无参实例重载，按名查找会选错） |
| OnGameWorldStartPatch | `GameWorld.OnGameStarted()` Postfix | `Plugin.InRaid = true`（仅 raid 路径调用）；并调用 `RaidEndMusicPatch.OnNewRaidStarted()` 清除上一局残留的待启动限制 |
| OnGameWorldDisposePatch | `GameWorld.Dispose()` Prefix | `Plugin.InRaid = false`（raid 世界销毁，不用于藏身处退出） |
| HideoutStartPatch | `HideoutGameLoader.OnHideoutStart()` Postfix | `Plugin.HideoutShown = true`（首次加载藏身处） |
| HideoutScreenShownPatch | `HideoutEntrance.ShowHideoutScreen(...)` Postfix | `Plugin.HideoutShown = true`（含缓存世界的快速重进） |
| HideoutExitLoaderPatch | `HideoutGameLoader.HideHideout()` Prefix | `Plugin.HideoutShown = false`（该路径内联进 `HideoutController.HideHideout`，作为后备） |
| HideoutExitControllerPatch | `HideoutController.HideHideout()` Prefix | `Plugin.HideoutShown = false`（返回主菜单的退出入口） |
| HideoutUnloadPatch | `HideoutController.UnloadHideout()` Prefix | `Plugin.HideoutShown = false`（登出/重连/进 raid/档案重载的完整卸载） |

未启用：`HeadsetPatch`（源码保留，目标 `Player.UpdatePhones`；耳机倍率由 `VolumeSetter` 每帧读取装备状态判断）。
5.0 移除：`PlaySoundDuckPatch`（`GUISounds.PlaySound` 已无运行时调用路径/被内联，时长任务改由 `UISoundsPatch` / `RaidEndMusicPatch` 在 `TryPlaySound(..., out source)` 后直接 `ScheduleDuck`）；`StopMenuMusicPatch` 不再需要（5.0 的 `StopMenuAudio(float, Action)` 内部调用 `StopAudioCallbackCoroutine`，由 `MenuMusicStopCoroutinePatch` 统一取消模组计时）。

## 游戏更新到新 SPT 版本时的核验流程

1. `dotnet build` — 公共 API 改名编译期即可发现（interop 程序集）
2. 编译过不代表运行时对：`BepInEx\interop` 只有包装（无方法体）。用 interop 的 `[CallerCount]` / `[InlinedInto]` 属性确认补丁目标仍可钩（`CallerCount 0` 且被内联的方法不要作为目标）；方法体逻辑用 REA 或 `..\tools\isildump` 查看 `GameAssembly.dll`。Harmony 按方法名/签名绑定——注意参数名（`Prefix(Vector3 shotPosition)` 等按名注入）与新增同类重载（`Grenade.Explosion` 已按 `IsStatic` 选取）
3. 让用户跑一次游戏，读 `<游戏目录>\BepInEx\LogOutput.log`（只读）：`ModulePatch.Summarise` 输出 `FavoriteMusicPlayer: N patch(es) applied`；内联/共享方法有 SPT0001/SPT0002/SPT0003 提示；补丁 `GetTargetMethod` 找不到目标时打 `找不到 ...` 错误；SPT 侧日志看 `tushonka.log`

## 本地化机制

- 配置键名与 cfg Section **一律英文且不可改**；中文只经 `ConfigurationManagerAttributes` 的 `DispName`/`Description`/`Category` 覆盖显示层
- 所有配置绑定走 `Plugin.BindLocalized`；新增配置必须用它，并保持绑定顺序满足 0→1→2→3→4→5→6 首次出现（ConfigurationManager 分类显示顺序 = 首次绑定顺序）
- **枚举下拉本地化**：ConfigurationManager 19 的枚举下拉框（`SettingFieldDrawer.ObjectToGuiContent`）仍读取成员上的 `System.ComponentModel.DescriptionAttribute` 并显示其 `Description` 文本。模组用 `Plugin.LocalizedDescriptionAttribute`（DescriptionAttribute 子类，`override Description` 按当前语言返回 en/zh）挂在枚举成员上即可——零自绘、零反射。显示时机：下拉按钮标签逐帧重算（切语言立即生效）；弹出列表项由 CM 的 `_comboBoxCache` 缓存，重开 CM 窗口后重新本地化（与"切换语言后重新打开面板"提示一致）。成员名仍持久化进 cfg 不可改名（显示与持久化解耦）
- `KeyboardShortcut` 类型为 `BepInEx.Unity.IL2CPP.Configuration.KeyboardShortcut`（基于 `UnityEngine.KeyCode`）；配置键/默认值/分组与 4.x 一致，GUID 未变使旧 cfg 兼容

## 时长限制机制（定时淡出）

- 设计不变：只在播放期控制时长，不改动硬盘文件/音频数据；主菜单、环境、战斗音乐**故意不加**（用户决策）
- 出生音乐：`ProcessSpawnFade` 计时，最后 2s 乘性淡出 → Stop
- UI/死亡撤离：`UISoundsPatch.LoadUIClips` 加载完全部 UI 音效后原子发布 `uiSoundsClips` 并调用 `Plugin.RebuildLimitedClips()` 从已加载的 UI 音效重建 `LimitedClips` 登记表（跳过不可用 clip）；`UISoundsPatch` 在 `TryPlaySound` 成功后登记一次性播放 `RegisterOneShotPlayback(clip, clip.length)` 并按 clip 上限 `ScheduleDuck(source, maxSeconds, clip)`。死亡/撤离由 `RaidEndMusicPatch` 在 `PlayEndGameSound` 的 `TryPlaySound` 成功后登记一次性播放并**不立即** `ScheduleDuck`，只登记待启动状态（`source`、`clip`、`maxSeconds`、`clip.length`、播放开始 `Time.unscaledTime`）；`RaidResultScreenPatch` 在 `SessionResultExitStatus.Show(ExitStatusScreenController)` 的 Postfix 调用 `RaidEndMusicPatch.OnResultsScreenShown()`：用 `Time.unscaledTime` 计算 `elapsed`，`elapsed >= clipLength` 视为曲子已自然播完直接返回；若该 one-shot 仍在播放且 `remaining = clipLength - elapsed > maxSeconds`，才 `ScheduleDuck(source, maxSeconds, clip)`（倒计时从结算界面真正显示时开始，不依赖 `LimitedClips`）；配置为 0 或剩余不超过上限则不限时。待启动状态由下一次 `PlayEndGameSound` 覆盖、新 raid 真正开始时 `OnGameWorldStartPatch` 调用 `OnNewRaidStarted()` 清除；`PrepareForRaid` 不再清除（局内失效恢复重载不丢结算音乐限时），`ResetCache()` 不清除（`GameWorld.Dispose`/回菜单可能先于结算界面显示）。`ProcessDucks` 每帧（unscaled 时间）：`source == null` 移除；带 clip 的任务在 `Time.unscaledTime - StartTime >= clip.length`（一次性播放已自然结束）时只恢复基准音量、不 Stop；`!source.isPlaying` 同样只恢复并移除；剩余 <= 0 时 Stop、恢复音量并移除；最后 2s 按 `OriginalVolume * (remaining / 2f)` 淡出。5.0 的 `GUISounds.PlaySound` 已无运行时调用路径（被内联/死代码），不再用 4.x 的 `PlaySoundDuckPatch`
- **同声道单任务制（勿改回可叠加）**：`ScheduleDuck` 对已有任务的声道先移除旧任务、**继承最初基准音量**并立即恢复，再以新触发重置计时窗口——避免旧任务 `Stop()` 掐死新音效，以及把淡出音量误当基准导致后续音效逐单变哑
- **一次性播放（PlayOneShot）与退休 clip**：`GUISounds.TryPlaySound` 使用 `AudioSource.PlayOneShot(source, clip, volume)`，不会设置 `source.clip`；`Plugin` 维护 `activeOneShots` 注册表（`RegisterOneShotPlayback(clip, duration)`，同一 clip 取较大到期时间，`Time.unscaledTime` 计时）并在 `ProcessRetiredClips` 先清理过期条目；retired clip 若仍在未过期的一次性播放中则视为 inUse 延迟销毁，销毁时同步移除其 one-shot 条目。死亡/撤离音乐在 `!InRaid` 分支 `ResetCache()` 后仍能播到曲终或被限时停止，UI 音效重载时同理
- 配置（"5. Duration Limits"）：出生/死亡撤离/UI，0=不限；0 时不登记/不计时，零干预
- **UI 音效时长即时生效**：`UISoundsMaxLength.SettingChanged → Plugin.ReregisterUiSoundLimits()` 调用 `RebuildLimitedClips()` 从当前已加载的 UI 音效 clip 集合重建 `LimitedClips`（仅对之后触发的音效生效，不追溯正在播放的——用户决策不做追溯掐短；重新加载 UI 音效或改配置时整表按当前 clip 集合重建，旧一轮加载的 clip 自动清除，死亡/撤离不依赖该表）

## 藏身处音乐机制

游戏侧事实（5.0 反编译 + 二进制核验，改动前必读）：
- **`GameWorld.OnGameStarted()` 在藏身处仍从不被调用**（仅 raid 路径）→ `Plugin.InRaid` 在藏身处恒为 false。藏身处分支必须放在 `!InRaid` 分支之前；`GameWorld.Dispose()` 也不用于正常藏身处退出
- **正常退出藏身处仍不卸载/缓存世界**：`HideoutController.HideHideout`（内联 `HideoutGameLoader.DeInit`）只隐藏界面/清相机，不销毁 `HideoutGame` / `GameWorld`；`LocationId == "hideout"` 在回到主菜单后仍为 true，不能单独作为进出信号。只有 `HideoutController.UnloadHideout`（登出/重连/进 raid/档案重载）才完整卸载并释放单例
- **`GUISounds.HideoutSoundActive` 在 5.0 已不存在**（无替代属性）
- **5.0 进出检测公式**（`MusicPlayerBehaviour.Update()`）：
  - `worldInHideout = GameWorld.LocationId == "hideout"`
  - `hideoutLoading = worldInHideout && AbstractGame.Instance is HideoutGame && Status == GameStatus.Running`
  - `inHideout = worldInHideout && (hideoutLoading || Plugin.HideoutShown)`
  - `Plugin.HideoutShown` 由补丁维护：`HideoutStartPatch` / `HideoutScreenShownPatch` 置 true；`HideoutExitControllerPatch` / `HideoutExitLoaderPatch` / `HideoutUnloadPatch` 置 false
- **5.0 菜单音乐 API 与生命周期**：
  - `GUISounds.PlayNextMenuTrack()` 是每曲核心（私有；被 `PlayMenuAudio`、`PlayScheduledMenuTrack`、`RestartMenuTrackIfPlaying` 调用）：`_menuPlaylist.Next()` 取曲 → `StopMenuBackgroundMusic()` → 设置 `_backgroundMusicAudioSource.clip` 并 `Play()` → 用 `Utils.WaitSeconds(clip.length, PlayScheduledMenuTrack)` 排下一曲。模组 `MenuMusicPatch` prefix 接管它，因此环境切换/音频引擎重置触发的 `RestartMenuTrackIfPlaying()` 也走模组歌单
  - `StopAudioCallbackCoroutine()` 取消待执行的播完等待（被 `StopMenuBackgroundMusic`、`StopMenuAudio` 调用）；`StopMenuAudio(float transitionTime, Action callback)` 是公开的延迟停止（raid 入口等调用）；`FadeBackgroundMusic(bool)` 是藏身处/切界面用的音量渐变（2s，`BACKGROUND_AUDIO_FADE_TIME`）
  - `MenuMusicPlaylist`（`_baseTracks` / `_overlayTracks` / `_activeTracks`，`Rebuild()` / `Next()`）；`MenuEnvironmentAudioController.ApplyMusic` 写 overlay / `_replaceBase` 后 `Rebuild()` 并调用 `RestartMenuTrackIfPlaying()`（选下一首，不是重播当前曲）
  - `GUISounds` 字段更名为 `_uiAudioSource`、`_commonAudioSource`、`_backgroundMusicAudioSource`、`_singleAudioSource`、`_shopMusicAudioSource`、`_menuPlaylist`、`_delayedAudioCallbackCoroutine`（旧 `audioSource_0/1/3/4`、`audioClip_0` 已不存在）
  - 进入藏身处：`GUISounds.FadeBackgroundMusic(false)` 把 `_backgroundMusicAudioSource` 音量 DOTween 到 0（2s）并停环境音；**不停止/不暂停播放链**，`Utils.WaitSeconds(clip.length, PlayScheduledMenuTrack)` 继续运行并在藏身处内切下一首（音量 0）
  - 返回主菜单：`HideoutController.HideHideout()` 后主菜单界面显示时 `FadeBackgroundMusic(true)` 把音量渐回 1（2s，仅在声道播放中时）；**游戏不会重启菜单音乐**（raid 部署才 `StopMenuAudio`）→ 模组暂停的菜单歌单必须由模组自己恢复
  - 音量 0 残留：进 raid 时 `FadeBackgroundMusic(false)` 把菜单声道音量渐到 0；回菜单时若 `FadeBackgroundMusic(true)` 执行时声道未在播放（例如回到主菜单的延迟、从藏身处返回时模组仍处于 Pause），它只设 `BackgroundMusicActive=true` 而不渐变，音量停在 0，声道 `isPlaying` 正常但无声。`Plugin.EnsureMenuMusicAudible(source, context)` 在 `MenuMusicPatch.TryPlayNextTrack` 播放后、`MenuMusicJukebox.ResumeForHideout` / 用户取消暂停 `UnPause` 后调用：仅当 `Singleton<GUISounds>.Instance.BackgroundMusicActive == true` 且声道音量与 `Plugin.GetMenuMusicTargetVolume()` 不一致时 `DOTween.Kill(source)` 并把音量同步为目标值（`GetMenuMusicTargetVolume` 读取 MasterMixer 的 `MusicVolume` 参数（dB），以游戏滑条拉满时的 -20 dB 为 100% 基准归一化为 0–1 线性增益；藏身处/商店等 `BackgroundMusicActive=false` 时不干预）；`MenuMusicPatch.TickMenuMusicRecovery` 每帧在播放自定义曲目时也同步该目标音量，使游戏内"音乐音量"滑条对旁路后的菜单声道实时生效
  - 旧 `StaticManager.WaitSeconds` 不存在（只剩 `BeginCoroutine` / `KillCoroutine`）；模组所有曲目计时走 `Scheduler`
  - 休息区收音机 = 场景 `Appliance` + `EFT.Hideout.AudioAmbiance`，走自己的 3D 声道——与模组所有声道零交集，技术上互不干扰，仅"同时可听"（不自动处理，README 说明手动开关）

模组实现（`MusicPlayerBehaviour.cs` + `Jukeboxes.cs`；`Update()` 顶部检测 + 进出边沿 + `UpdateHideoutMusic` 不变式）：
- 配置分组 "6. Hideout Music Settings / 6. 藏身处音乐设置"：来源枚举 `EHideoutMusicPlaylist{MenuMusicPlaylist, HideoutPlaylist}`、音量 float 0–1 **默认 0（=关闭）**、歌单长度 int 0–600 默认 60（isAdvanced，**仅对藏身处歌单来源生效**）。文件夹 `HideoutMusic\`，加载镜像主菜单加载器（do-while 至少 1 首）
- **进出边沿（一次性动作）**：`OnHideoutEntered` = `MenuMusicJukebox.PauseForHideout()`（暂停主菜单歌单：Pause + `CancelTimer()` + 记剩余；未在播/用户已自暂停时 no-op）；`OnHideoutLeft` = `ParkHideoutPlaylist()`（停靠藏身处歌单）+ `MenuMusicJukebox.ResumeForHideout()`（恢复主菜单歌单）+ 重置 `hideoutMenuTweenKilled` / `hideoutMenuVolumeWarned`
- **藏身处内每帧（`UpdateHideoutMusic`，`Status == Started` 之后）**：藏身处歌单来源 = 菜单歌单保持暂停 + 懒建 `Audio.hideoutAudioSource`（不进游戏 mixer）+ `PrepareHideoutAudioClips` 随机填充 + 音量直连配置值（**刻意不乘室内/耳机倍率**）+ `ResumeIfParked`（重进续播）+ `Scheduler` 链播放；主菜单歌单来源 = `ParkHideoutPlaylist()` + `ResumeForHideout`（加载完成后从暂停处续播，幂等）+ `FadeMenuMusicInHideout`（一次性 `DOTween.Kill(Audio.menuMusicAudioSource)` 终止游戏音量渐隐 + 每帧 `MoveTowards` 到藏身处音量）。加载期（`Running`）维持静音（用户规格）
- **停靠语义**：`ParkHideoutPlaylist` 暂停声道 + `CancelTimer()` + 记剩余，曲目数组/游标/AudioClip 全保留（AudioSource 挂在组件 GameObject 上跨场景存活）——再次进入（含开过 raid 再回来）从暂停处续播；用户快捷键暂停的也按停靠吸收。`HideoutMusicLength.SettingChanged → MusicPlayerBehaviour.ResetHideoutPlaylist()` 丢弃停靠歌单按新长度重建
- 点唱机路由：`Plugin.HideoutMusicActive`（在藏身处且来源=藏身处歌单）时 `MenuMusicJukebox.MenuMusicControls` 让位给 `HideoutMusicJukebox`；主菜单来源时快捷键控制续播中的主菜单音乐。手动点唱机操作会清掉藏身处暂停态（用户接管播放）
- `ProcessDucks` 在藏身处也运行（UI 音效时长限制在藏身处实际生效）
- **内存驻留（刻意，非泄露）**：藏身处歌单 AudioClip 跨进出停靠驻留（受歌单长度约束、与主菜单歌单同量级有界复用）；`Scheduler` 计时先取消再重排，无悬空宿主

## 已知行为细节（改动前必读）

- 环境音乐默认音量 0.05 是刻意压低的
- 藏身处音乐音量默认 0（=关闭，与原版藏身处静音一致）是刻意保守的；藏身处歌单长度 0 = 随机播 1 首（与主菜单歌单长度语义一致）；改歌单长度会丢弃停靠的歌单（下次进入重建，非 bug）
- **游戏系统设置"音乐音量"的路由与主菜单声道旁路**：游戏 "音乐音量" 只调 MasterMixer 的 "MusicVolume" 参数 → 只作用于 "Music" 混音器组；该组里唯一的游戏声道是 `GUISounds._backgroundMusicAudioSource`。实测 `MusicVolume` 滑条最大值（Sound.ini=10）时该参数仍为 -20 dB（衰减约 10 倍），导致挂在该组的自定义菜单音乐在同 `volume=1` 下明显比模组自建声道小。`MenuMusicPatch.TryPlayNextTrack` 仅在**配置了自定义主菜单歌单**（`menuTrackList` 非空）播放自定义曲目前将该声道的 `outputAudioMixerGroup` 置空（与藏身处/出生/环境/战斗等模组声道一样直达 AudioListener），使菜单音乐与藏身处音乐响度一致；原混音组在 `Prefix` 首次捕获（`CaptureMenuMixerGroup`），未配置自定义歌单或回退到原版菜单音乐时通过 `HandBackMenuChannelToGame` 恢复原混音组和基准音量 1，原版菜单音乐仍受游戏混音器/“音乐音量”控制，且 `EnsureMenuMusicAudible` 对未配置自定义歌单的情况只修复残留 0 音量、不套用滑条换算避免二次衰减；同时 `Plugin.GetMenuMusicTargetVolume()` 读取 MasterMixer 的 `MusicVolume` 参数（滑条拉满实测 -20 dB），以 -20 dB 作为 100% 基准换算成 0–1 线性增益写入 `AudioSource.volume`，使游戏内"音乐音量"滑条仍按相对百分比控制直达输出的菜单音乐（滑条拉满=与藏身处一致的满音量，调低按相同相对 dB 衰减；滑条设为最低/-80 dB 时输出 0）；`EnsureMenuMusicAudible` 与 `TickMenuMusicRecovery` 每帧/播放/恢复时同步该目标音量。`Playing ...` 日志附带 `volume`、`previousMixerGroup`、`mixerMusicVolume` 便于核对。死亡/撤离音乐仍走 `GUISounds.TryPlaySound` 的游戏声道（受游戏音效类设置控制）
- 出生音乐播完（或限时停止）才允许环境音乐开始（`PlaySoundtrack` 检查 `spawnAudioSource.isPlaying`）
- 菜单歌单在 raid 结束返回菜单时重建；UI 音效在此时重新加载（`MusicPlayerBehaviour` 的 `!InRaid` 分支）
- 音乐枚举只认 `Plugin.AudioExtensions` 白名单（`.wav .ogg .mp2 .mp3 .aiff`），文件夹里的 txt 与 4.x 旧格式（`.s3m/.it/.mod/.xm/.xma/.vag`）被忽略
- 任务完成同时触发 QuestSubTrackComplete + QuestCompleted 两个独立音效事件（各文件夹独立"有音乐才替换"）
- 5.0 `EUISoundType` 扩到 89 个（原 44）；模组仍只映射原来的 8 个枚举值与 `UISounds\` 子文件夹，新槽位回退原版
- **运行时 AudioClip 失效与恢复**：`AudioClip.Create` + `SetData` 创建的 clip 在场景切换/音频引擎重置/资源清理后可能变成 `samples=0 / channels=0 / length=0`（对象仍在、`loadState` 仍为 Loaded），若用 0 长度排计时器会每帧触发切歌风暴。两层防护：(A) `Plugin.CreateClip` 设置 `hideFlags = HideFlags.DontUnloadUnusedAsset`，仅防止 `Resources.UnloadUnusedAssets` 卸载运行时音频数据，不保证抵抗场景切换/音频引擎重置（失效后依赖 B 的校验/重载）；(B) `Plugin.IsClipUsable` / `AnyClipUnusable` 在所有加载、选曲、播放路径校验：主菜单 `MenuMusicPatch.MarkPlaylistStaleForRecovery()`（`menuTrackList` 非空且无进行中重载时置 `recoveryPending=true`、`HasReloadedAudio=false` 并重载）在加载跳过不可用 clip/选中 clip 不可用/`trackArray` 为空且无重载时触发，`nextReloadAllowedTime` 5 秒冷却覆盖失败、取消与 `menuTrackList` 非空但加载后 `trackArray.Count == 0` 的情况（成功加载 >0 clip 时清零），`MenuMusicPatch.TickMenuMusicRecovery()` 每帧在 `Update()` 的 `!InRaid` 菜单分支及每次歌单重载结束后调用：仅在 `!loadCts`、`!Plugin.InRaid`、`!Plugin.InHideout`、`Singleton<GUISounds>.Instance != null`、`guiSounds.BackgroundMusicActive == true` 且 `!MenuMusicJukebox.IsAnyPaused` 时工作——选曲可用且声道未在播放自定义歌单（含 `recoveryPending` 重载后、声道静音、或正在播放原版曲目）时调用 `Plugin.PlayMenuMusic()` 切回/开始自定义主菜单音乐；选曲不可用或歌单为空且冷却结束时触发 `MarkPlaylistStaleForRecovery()` 并停止声道保持静音。这样不依赖重载完成瞬间 `BackgroundMusicActive`/`InRaid` 的时序（回菜单与菜单界面显示存在竞态，也兼容游戏清空 clip 后不再调用 `PlayNextMenuTrack` 的情况）；主菜单选中 clip 不可用且重载已启动（`loadCts != null`）时 `TryPlayNextTrack` 会 `StopMenuBackgroundMusic()` + `CancelTimer()` 并返回 `false`（`__result=false`）保持声道静音，不播放原版菜单音乐，仅在无法启动重载（冷却中/未配置自定义歌单）时才放行原版回退；`UISoundsPatch` 加载跳过不可用 clip、触发时不可用且无进行中重载（`loadCts == null`）则调用 `LoadUIClips()` 重载并回退原版，`Plugin.RebuildLimitedClips` 跳过不可用 clip；`RaidEndMusicPatch` 预加载/缓存要求 clip 可用；藏身处 `UpdateHideoutMusic` 检测 `hideoutTrackArray` 不可用则丢弃歌单与停靠/暂停状态并重载；`MenuMusicJukebox.ResumeForHideout` 与用户暂停恢复分支在 `Audio.menuMusicAudioSource.clip` 不可用时清除暂停态/计时、Stop 并 `PlayMenuMusic()` 触发失效重载/回退；`LoadHideoutMusicClips` / `LoadAmbientSoundtrackClips` / `PrepareRaidAudioClips`（出生与战斗曲目逐个）加载时校验，不可用 clip 销毁并跳过、不进入歌单/缓存，`HideoutMusicJukebox.PlayHideoutMusic` 校验选曲；局内 `RecoverInvalidRaidAudioIfNeeded` 检测 `ambientTrackArray` / `combatMusicClipList` / `spawnTrackClip` 不可用则取消加载、`SoundtrackJukebox.ResetState()`、停止并清理各声道、重置状态让 `PrepareRaidAudioClips` 重新加载；`PlaySpawnMusic` / `SoundtrackJukebox.PlaySoundtrack` / `CombatMusic` 选曲播放前校验，0 长度 clip 不进入播放或计时
- 排障：`LogOutput.log` 含 NUL 字节，git-bash 的 grep 需 `-a`；插件日志源为 `FavoriteMusicPlayer`；`tushonka.log` 为 SPT 自身日志
