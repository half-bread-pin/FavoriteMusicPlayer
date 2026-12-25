# FavoriteMusicPlayer（塔科夫离线版自定义音乐播放器）

> 根据原 [Bobby's Music Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player) 项目（作者 BobbyRenzobbi）由 ZCode（AI 编程助手）编写移植。
> 特别感谢原作者 BobbyRenzobbi 的开源分享，以及 SPT 社区编写的客户端 mod 开发文档——没有这些基础就没有本项目。原项目基于 SPT 3.11.x，本项目将其完整移植到 **SPT 5.0.0（EFT 1.3.5.1.48982，IL2CPP / BepInXDX 6 / .NET 10）** 并新增多项改进；4.x 版本线（SPT 4.0.13 / 4.1.6-4.1.7）保留在 `spt-4.1` 分支与 `v1.1.0-spt4.1` 标签。

[English version](README_EN.md)

## 简介

BepInEx 客户端插件（非服务器 mod），把游戏里的各类音乐/音效替换成你自己的音乐文件，适用于 **SPT 5.0.0**（EFT 1.3.5.1.48982，自带 BepInXDX / BepInEx 6）。

> SPT 4.0.13 / 4.1.6-4.1.7 用户请使用 `spt-4.1` 分支或对应的 4.x Release（`v1.1.0-spt4.1`）。5.0 与 4.x 两条版本线独立维护，互不合并。

| 功能 | 说明 |
|---|---|
| 主菜单音乐 | 顺序或随机播放主菜单音乐 |
| 藏身处音乐 | 在藏身处播放音乐，可选择来源和播放顺序 |
| 局内环境音乐 | 在战局中播放背景音乐；支持所有图通用音乐 + 13 张地图各自专属音乐 |
| 出生音乐 | 在每局出生时随机播放一首音乐 |
| 战斗音乐 | 开枪/被击中/近距枪声/手雷爆炸触发，自动淡入淡出 |
| 死亡/撤离音乐 | 结算界面音乐 |
| UI 音效 | 任务、交易、错误提示、主线章节/任务等 13 种界面音效；其它游戏音效沿用游戏原版音效 |
| 启用开关 | 主菜单、环境、出生、战斗、藏身处、死亡/撤离及 13 种 UI 音效各有一个启用开关：关闭 = 跳过自定义音频，游戏原版有对应音频时播放原版 |
| 点唱机 | 小键盘 2/4/5/6：重播/上一首/下一首/暂停（菜单、局内与藏身处通用，藏身处按歌单来源切换控制对象） |
| 时长限制 | 出生/死亡/撤离/UI 音效可分别设置最长播放时长（死亡与撤离分开设置），到时自动淡出停止 |
| 双语配置面板 | ConfigurationManager 中英文切换（Language / 语言） |
| 元数据缓存 | 音频探测元数据持久化到 `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat`（可删除自动重建；上限 10,000 条，超出时只写前 10,000 条并记录一次汇总警告） |

## 安装

1. **前置要求**：SPT 5.0.0 游戏安装（自带 BepInXDX / BepInEx 6；SPT 4.0.13 / 4.1.6-4.1.7 请使用 4.x 版本）
2. **卸载旧版**：如果你装过原版 Bobby's Music Player 或其它名称的音乐替换 mod，请先删除其插件文件夹——两个音乐 mod 同时运行会导致补丁冲突/双重播放
3. **下载并解压**：从本仓库的 **Releases** 页面下载 **SPT 5.0 对应的压缩包**（例如 `FavoriteMusicPlayer-2.0.0-5.0.0.zip`），把压缩包内的**全部内容**解压到 SPT 游戏根目录（包含 `EscapeFromTarkov.exe` 的文件夹）。4.x 的压缩包保留在 `spt-4.1` 分支及其 tag/Release
4. **放音乐**：把音频文件放进对应文件夹（对照下面的表格，或看每个文件夹里的 aboutThisFolder.txt）
5. **启动游戏**：主菜单按 F1（部分安装为 F12）打开 ConfigurationManager，能看到 "FavoriteMusicPlayer 2.0.0" 面板及其配置分组（如 "0. 语言设置 / Language"）即安装成功

解压后的目录结构：

```
BepInEx\plugins\FavoriteMusicPlayer\
├── FavoriteMusicPlayer.dll
├── LICENSE
├── THIRD-PARTY-NOTICES.txt
├── CustomMenuMusic\
├── DeathMusic\
├── ExtractMusic\
├── HideoutMusic\
├── Soundtrack\
└── UISounds\
```

> 提示：mod 首次启动会自动创建全部音乐文件夹（即使只解压了 DLL），之后直接往里放文件即可。
> 压缩包内包含 LICENSE（MIT）与 THIRD-PARTY-NOTICES.txt（第三方许可与归属声明）。
> 卸载：删除 `BepInEx\plugins\FavoriteMusicPlayer\` 文件夹与 `BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg`（可选删除 `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat`）。
> 从 4.x 升级：插件 GUID 未变，但配置分组与键已调整（详见"配置"）；旧 cfg 会在升级后首次加载时自动迁移到新分组/新键（已存在的新键不会被覆盖，迁移后清理旧键并保存 cfg），无需手动删除 cfg。支持的音频格式有变化（见下）。

## 音乐文件夹对照表

安装后音乐放在 `BepInEx\plugins\FavoriteMusicPlayer\` 下（完整说明见 [docs/音乐文件夹说明.md](docs/音乐文件夹说明.md)）：

```
FavoriteMusicPlayer\
├── CustomMenuMusic\sounds\          ← 主菜单背景音乐
├── Soundtrack\
│   ├── default_soundtrack\          ← 局内环境音乐（所有地图通用）
│   ├── combat_music\                ← 战斗音乐
│   ├── spawn_music\                 ← 出生音乐
│   └── map_specific_soundtrack\     ← 地图专属环境音乐
│       ├── customs\ 海关    ├── factory\ 工厂   ├── ground_zero\ 街区中心
│       ├── icebreaker\ 破冰船 ├── interchange\ 立交桥 ├── labs\ 实验室
│       ├── labyrinth\ 迷宫  ├── lighthouse\ 灯塔  ├── reserve\ 储备站
│       ├── shoreline\ 海岸线 ├── streets\ 街区   ├── terminal\ 终点站
│       └── woods\ 森林
├── DeathMusic\                      ← 死亡结算音乐
├── ExtractMusic\                    ← 撤离成功结算音乐
├── HideoutMusic\                    ← 藏身处音乐（藏身处歌单来源时使用）
└── UISounds\                        ← 界面音效（每个子文件夹一种：8 种原任务/交易等 + 5 种 MainQuest* 主线章节/任务）
```

**支持的音频格式**：`.wav` `.ogg` `.mp2` `.mp3` `.aiff` `.flac`。SPT 5.0 的游戏构建移除了 Unity 的音频加载模块，本 mod 改为在托管代码中解码（WAV/AIFF 自解析、OGG 用 NVorbis、MP2/MP3 用 NLayer、FLAC 用 PureFlac）并创建 AudioClip，因此 4.x 的 `.s3m` `.it` `.mod` `.xm` `.xma` `.vag` 不再加载。所有声道都采用流式播放：播放时才在后台按需解码当前曲目（环形缓冲交给 Unity 音频回调），不会把整份歌单预先解码进内存；主菜单/环境/藏身处歌单只把文件夹内全部音频按各自播放方式排列成路径列表（随机=生成时洗牌一次并循环该顺序；顺序=按文件名纯字典序如 `10` 在 `2` 前），按需为当前曲目与下一首创建流式 AudioClip（下一首后台预取预热，损坏或加载失败的曲目自动跳过），不会预先探测整份歌单；UI 音效按文件复用流式实例（叠播超出池上限时才临时创建），死亡/撤离结算每次触发创建流式实例。探测得到的元数据（声道、采样率、总帧数、文件长度与修改时间）会缓存到 `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat`（仅元数据、不含音频内容，可随时删除并自动重建；上限 10,000 条，超出时只写前 10,000 条并记录一次汇总警告；每 3 秒检查一次，脏数据落盘防抖 10 秒并在后台保存，后台增量清理每 20 分钟校验最多 200 条），下次启动或文件未变化时跳过探测。主菜单/环境/藏身处三个声道各自在单次游戏进程内最多自动重试 3 次（首轮全失败后每次间隔 5 秒）；达到上限后本次游戏期间不再自动重试（主菜单回退原版音乐，环境与藏身处保持静音），重启游戏恢复。

## 配置

游戏内按 F1（或 F12）打开 ConfigurationManager：

- "0. 语言设置 / Language"：切换中英文显示。
- "1. 通用设置"：点唱机快捷键、室内/耳机音乐音量倍率（"戴耳机倍率"在游戏角色佩戴耳机时生效）、更详细日志输出（默认关；关闭时仅输出错误相关日志，开启时输出完整日志）。
- 各类音量、音效启用开关、歌单来源、音效长度、战斗触发条件与时长、室内/耳机音量倍率、点唱机快捷键等设置。

**高级设置**（勾选面板顶部的 "Advanced settings" 开关后显示，位于各自分组内）：

| 设置 | 默认 | 范围 | 生效时机 |
|---|---|---|---|
| 战斗音乐淡入时间（秒） | 4 | 0.1–30 | 即时（淡入进行中实时生效） |
| 战斗音乐淡出时间（秒） | 8 | 0.1–120 | 即时（淡出进行中实时生效） |

配置文件：`BepInEx\config\com.halfbreadpin.favoritemusicplayer.cfg`。

## 编译

SPT 5.0 单项目（`src/FavoriteMusicPlayer.csproj`，目标框架 net10.0）：

```powershell
cd src
dotnet build FavoriteMusicPlayer.csproj -c Release       # SPT 5.0.0 → dist\5.0.0\BepInEx\plugins\FavoriteMusicPlayer\
```

- 需 .NET 10 SDK；无 NuGet 依赖（`src/ThirdParty` 内置 NVorbis 与 NLayer 源码，离线可构建）
- 默认引用 `E:\ETF_5`（本机 5.0 游戏目录），可用 `-p:GameDir="..."` 覆盖；游戏目录需已运行过一次游戏以生成 `BepInEx\interop` 程序集；构建只读取游戏目录 DLL，绝不写入
- 发布 Release 压缩包时按版本线命名（如 `FavoriteMusicPlayer-2.0.0-5.0.0.zip`）；4.x 版本线（双 csproj）保留在 `spt-4.1` 分支
- 项目无游戏文件，游戏更新后请先按 AGENTS.md 的核验流程比对补丁目标签名（5.0 为 IL2CPP，需查看 interop 的 `[InlinedInto]` / `[CallerCount]`）
- 从 4.x 分支切换过来后如构建报残留产物，清理 `src\bin` 与 `src\obj`（netstandard2.1 与 net10.0 产物不通用）

## 故障排查

日志位于 `游戏目录\BepInEx\LogOutput.log`，本插件日志源为 `FavoriteMusicPlayer`；`tushonka.log` 为 SPT 自身日志。默认关闭"更详细日志输出"（"1. 通用设置"），此时只输出错误相关日志（info/warning 日志被抑制）；排查问题时请在 F12 中开启"更详细日志输出"后重现，即可看到完整日志（错误日志始终输出；开启该开关时会记录一条开启确认）：

| 现象 | 排查 |
|---|---|
| 完全没有自定义音乐 | 开启"更详细日志输出"后，在日志中确认 `FavoriteMusicPlayer` 的 `plugin loaded!` 与 `FavoriteMusicPlayer: N patch(es) applied`；搜 `找不到` 查看未生效的补丁 |
| 任务完成时"我的音乐+系统提示音"同时响 | 正常现象：游戏同时触发子目标与任务完成两个音效；往 `UISounds\QuestSubtaskComplete\` 也放音乐或静音文件即可 |
| 某文件加载失败 / 不播放 | 查看日志中该文件的加载/解码错误，通常是文件损坏或格式不支持；歌单会自动跳过失败曲目；声道全部失败时每 5 秒重试、最多 3 次，之后本次游戏不再重试（重启恢复） |
| 藏身处歌单音频重置/失效后从头播放 | 独立藏身处歌单在音频系统重置或 clip 失效时保留当前曲目并从 0:00 重播；暂停/停靠状态下不自动出声；重载期间手动切歌会清除待恢复状态；日志关键字 `音频系统重置`、`藏身处歌单` |
| 需要清理探测缓存 | 删除 `BepInEx\cache\FavoriteMusicPlayer\stream-info-cache.dat` 即可自动重建 |
| 环境音乐音量太小 | 默认 0.05 是刻意压低的，在 F1 面板调大；开启"为每张地图单独设置音量"时需调对应地图的环境音乐音量 |
| 进图没有地图专属音乐 | 确认歌单来源配置 + 对应地图文件夹有音频文件 |
| 藏身处没有音乐 | 确认"启用藏身处音乐"已开启（默认关）且"藏身处音乐音量"不为 0（默认 0.5）；来源为"藏身处歌单"时确认 `HideoutMusic\` 有音频，来源为"主菜单歌单"时确认 `CustomMenuMusic\` 有音频（为空时回退游戏原版菜单音乐） |
| 设置面板里找不到某个选项 | 部分选项按条件显示：关闭声道启用开关、开启分项音量/时长或切换到主菜单歌单来源时会隐藏或替代相关设置；隐藏项仍在 cfg 中生效；修改控制项后 F12 面板会自动刷新 |
| 关闭启用开关后听到原版声音 | 正常：主菜单/死亡/撤离/UI 关闭启用开关后播放游戏原版音效；环境/出生/战斗/藏身处没有原版对应音频，关闭时直接跳过；关闭"启用战斗音乐"时战斗状态压低声道的效果默认保留 |
| 藏身处里和收音机音乐同时响 | 原版休息区收音机是独立声道，与模组互不干扰；对着收音机互动关闭即可 |

## 致谢与许可

- 原项目：[BobbyRenzobbi/Bobbys-Music-Player](https://github.com/BobbyRenzobbi/Bobbys-Music-Player)（v1.2.4，SPT 3.11.x）——本项目的全部核心机制源自它
- 音频解码：NVorbis（MIT，© 2020 Andrew Ward；其中 `Floor0.cs`/`Residue0.cs` 部分源自 Xiph.Org libvorbis，BSD-3-Clause）用于 OGG，NLayer（MIT，© 2018 Mark Heath, Andrew Ward & Contributors；`LayerDecoderBase.cs`/`LayerIIIDecoder.cs` 含 Fluendo S.A. 双许可部分，本项目按 MIT 使用）用于 MPEG 音频，PureFlac（MIT，© 2026 JohnShu；移植自 David Reid 的 dr_flac，MIT-0/公有领域）用于 FLAC；源码内置于 `src/ThirdParty/`，完整声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)
- [SPT 官方 mod 开发文档](https://wiki.sp-tushonka.com/modding/Modding_Resources) 与 Jehree 的客户端 mod 模板
- 许可：MIT（见 [LICENSE](LICENSE)）。原项目未附带开源协议，本项目出于社区共享精神以 MIT 发布并完整署名；如原作者提出异议，本仓库将应要求下架或调整
