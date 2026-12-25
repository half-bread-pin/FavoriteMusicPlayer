#!/bin/bash
# 为 dist/<版本线>（SPT 5.0）生成完整音乐文件夹树，每个文件夹放一个双语 aboutThisFolder.txt
# 版本线默认从 src/FavoriteMusicPlayer.csproj 的 <DistLine> 读取（其次 Common.props 的 <Version>），
# 也可用第一个参数或环境变量 DIST_VERSION 覆盖。
set -e
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CSPROJ="$REPO_ROOT/src/FavoriteMusicPlayer.csproj"
PROPS="$REPO_ROOT/src/Common.props"
DEFAULT_VERSION="5.0.0"

read_version() {
  local v=""
  if [ -f "$CSPROJ" ]; then
    v="$(sed -n 's:.*<DistLine>\([^<]*\)</DistLine>.*:\1:p' "$CSPROJ" | head -n 1 | tr -d '\r[:space:]')"
  fi
  if [ -z "$v" ] && [ -f "$PROPS" ]; then
    v="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' "$PROPS" | head -n 1 | tr -d '\r[:space:]')"
  fi
  if [ -z "$v" ]; then
    v="$DEFAULT_VERSION"
  fi
  printf '%s\n' "$v"
}

VERSION="${1:-${DIST_VERSION:-$(read_version)}}"
DIST_ROOT="$REPO_ROOT/dist"
for VER in "$VERSION"; do
DIST="$DIST_ROOT/$VER/BepInEx/plugins/FavoriteMusicPlayer"
mkdir -p "$DIST"

write_note() {
  local dir="$1"; local zh="$2"; local en="$3"
  mkdir -p "$dir"
  printf '%s\n' \
    "[中文] $zh" \
    "" \
    "[English] $en" \
    "" \
    "支持的音频格式 / Supported formats: .wav .ogg .mp2 .mp3 .aiff .flac" \
    "本说明文件不会被当作音乐加载 / This note file is ignored by the mod." \
    > "$dir/aboutThisFolder.txt"
}

write_note "$DIST/CustomMenuMusic/sounds" \
  '【主菜单背景音乐】游戏主菜单循环播放的音乐。文件夹为空时使用游戏原版菜单音乐。' \
  '[Main menu music] Loops in the main menu. Falls back to the vanilla tracks when empty.'

write_note "$DIST/Soundtrack/default_soundtrack" \
  '【默认环境音乐】所有地图通用的局内背景音乐，进图后随机组成歌单，与"地图专属音乐"按配置组合。' \
  '[Default ambient soundtrack] Global in-raid background music, shuffled into a per-raid playlist and combined with map-specific music per the setting.'

write_note "$DIST/Soundtrack/combat_music" \
  '【战斗音乐】进入战斗状态时循环播放（开枪/被击中/近距离枪声/手雷爆炸触发），战斗结束后淡出；关闭"启用战斗音乐"时跳过自定义战斗曲，但默认仍保留战斗状态对环境/出生音量的影响（可用"战斗音乐关闭时停用战斗状态对环境/出生音量的影响"停用）。' \
  '[Combat music] Loops while in combat (triggered by firing / being hit / nearby shots / explosions), fades out after combat; when "Enable combat music" is off, the custom combat clip is skipped, but the combat state still affects ambient/spawn volumes by default (disable with "Disable combat state effect when combat music is off").'

write_note "$DIST/Soundtrack/spawn_music" \
  '【出生音乐】每次进入战局出生时随机播放一首；最终音量 = 出生音乐音量 × 戴耳机倍率 × 室内倍率 × 战斗中环境音乐倍率。' \
  '[Spawn music] One random track plays on each raid spawn; final volume = Spawn music volume × Headset multiplier × Indoor multiplier × Ambient combat multiplier.'

write_note "$DIST/Soundtrack/map_specific_soundtrack/customs" \
  '【海关 Customs 专属环境音乐】游戏内地图 ID: bigmap' \
  '[Customs map music] In-game Location ID: bigmap'
write_note "$DIST/Soundtrack/map_specific_soundtrack/factory" \
  '【工厂 Factory 专属环境音乐】游戏内地图 ID: factory4_day / factory4_night / factory_event' \
  '[Factory map music] In-game Location ID: factory4_day / factory4_night / factory_event'
write_note "$DIST/Soundtrack/map_specific_soundtrack/ground_zero" \
  '【街区中心 Ground Zero 专属环境音乐】游戏内地图 ID: Sandbox / Sandbox_high / Sandbox_start' \
  '[Ground Zero map music] In-game Location ID: Sandbox / Sandbox_high / Sandbox_start'
write_note "$DIST/Soundtrack/map_specific_soundtrack/icebreaker" \
  '【破冰船 Icebreaker 专属环境音乐】游戏内地图 ID: Icebreaker' \
  '[Icebreaker map music] In-game Location ID: Icebreaker'
write_note "$DIST/Soundtrack/map_specific_soundtrack/interchange" \
  '【立交桥 Interchange 专属环境音乐】游戏内地图 ID: Interchange' \
  '[Interchange map music] In-game Location ID: Interchange'
write_note "$DIST/Soundtrack/map_specific_soundtrack/labs" \
  '【实验室 The Lab 专属环境音乐】游戏内地图 ID: laboratory / laboratory_dark / laboratory_event' \
  '[The Lab map music] In-game Location ID: laboratory / laboratory_dark / laboratory_event'
write_note "$DIST/Soundtrack/map_specific_soundtrack/labyrinth" \
  '【迷宫 Labyrinth 专属环境音乐】游戏内地图 ID: Labyrinth' \
  '[Labyrinth map music] In-game Location ID: Labyrinth'
write_note "$DIST/Soundtrack/map_specific_soundtrack/lighthouse" \
  '【灯塔 Lighthouse 专属环境音乐】游戏内地图 ID: Lighthouse / Lighthouse2' \
  '[Lighthouse map music] In-game Location ID: Lighthouse / Lighthouse2'
write_note "$DIST/Soundtrack/map_specific_soundtrack/reserve" \
  '【储备站 Reserve 专属环境音乐】游戏内地图 ID: RezervBase' \
  '[Reserve map music] In-game Location ID: RezervBase'
write_note "$DIST/Soundtrack/map_specific_soundtrack/shoreline" \
  '【海岸线 Shoreline 专属环境音乐】游戏内地图 ID: Shoreline' \
  '[Shoreline map music] In-game Location ID: Shoreline'
write_note "$DIST/Soundtrack/map_specific_soundtrack/streets" \
  '【街区 Streets of Tarkov 专属环境音乐】游戏内地图 ID: TarkovStreets' \
  '[Streets of Tarkov map music] In-game Location ID: TarkovStreets'
write_note "$DIST/Soundtrack/map_specific_soundtrack/terminal" \
  '【终点站 Terminal 专属环境音乐】游戏内地图 ID: Terminal / Terminal_ui' \
  '[Terminal map music] In-game Location ID: Terminal / Terminal_ui'
write_note "$DIST/Soundtrack/map_specific_soundtrack/woods" \
  '【森林 Woods 专属环境音乐】游戏内地图 ID: Woods' \
  '[Woods map music] In-game Location ID: Woods'

write_note "$DIST/DeathMusic" \
  '【死亡音乐】角色死亡后的结算界面音乐（对应游戏内 ArenaLose 音效类型）。启用开关、音量与最长时长见"3. 环境音乐设置"中的"启用死亡音乐""死亡音乐音量"与"死亡音乐最长时长（秒）"（音量 0–1，默认 1；0 = 静音：仅本文件夹自定义音乐静音并抑制原版，自定义不可用时的原版回退不受音量影响；最终音量 = 死亡音乐音量 × 设置中的主界面音量）。' \
  '[Death music] Results-screen music on death (the game ArenaLose sound slot). The enable switch, volume and max length are in "3. Ambient Soundtrack Settings": "Enable death music", "Death music volume" and "Death music max length (seconds)" (volume 0–1, default 1; 0 = silent: only this folder'"'"'s custom music is silent and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume; final volume = Death music volume × Main interface volume in settings).'

write_note "$DIST/ExtractMusic" \
  '【撤离成功音乐】成功撤离后的结算界面音乐（对应游戏内 ArenaWin 音效类型）。启用开关、音量与最长时长见"3. 环境音乐设置"中的"启用撤离音乐""撤离音乐音量"与"撤离音乐最长时长（秒）"（音量 0–1，默认 1；0 = 静音：仅本文件夹自定义音乐静音并抑制原版，自定义不可用时的原版回退不受音量影响；最终音量 = 撤离音乐音量 × 设置中的主界面音量）。' \
  '[Extraction music] Results-screen music on a successful extraction (the game ArenaWin sound slot). The enable switch, volume and max length are in "3. Ambient Soundtrack Settings": "Enable extract music", "Extract music volume" and "Extract music max length (seconds)" (volume 0–1, default 1; 0 = silent: only the custom music in this folder is silent and suppresses vanilla; the vanilla fallback when the custom sound is unavailable is not affected by the volume; final volume = Extract music volume × Main interface volume in settings).'

write_note "$DIST/HideoutMusic" \
  '【藏身处音乐】进入藏身处时播放（"启用藏身处音乐"默认关；"5. 藏身处音乐设置"的"藏身处音乐歌单来源"始终按用户配置值生效，选"藏身处歌单"时使用本文件夹，选"主菜单歌单"时不读本文件夹，藏身处内会续播自定义主菜单歌单：CustomMenuMusic 文件夹，与主菜单音乐开关无关；该文件夹为空时回退游戏原版菜单音乐；来源不会自动切换或隐藏）。首次进入藏身处时按"藏身处歌单播放方式"组成歌单（顺序/随机，默认随机），退出时停靠并保留播放进度，再次进入从暂停处续播；"藏身处音乐音量"默认 0.5（50%），0 = 关闭；关闭"启用藏身处音乐"时跳过自定义藏身处音乐（游戏原版藏身处音效不受影响）。' \
  '[Hideout music] Plays inside the hideout ("Enable hideout music" defaults off; the "Hideout music playlist source" in "5. Hideout Music Settings" always follows the user setting: with Hideout Playlist this folder is used; with Menu Music Playlist this folder is unused and the custom main-menu playlist (CustomMenuMusic folder) keeps playing inside the hideout regardless of the main menu music toggle — the game'"'"'s vanilla menu tracks are used as fallback when CustomMenuMusic is empty; the source is never auto-switched or hidden). The playlist is built on first entry using "Hideout music playback order" (Sequential/Random, default Random); on exit it is parked with playback progress retained and resumes from the pause point on re-entry; "Hideout music volume" defaults to 0.5 (50%), 0 = off; when "Enable hideout music" is off, custom hideout music is skipped (the game'"'"'s vanilla hideout audio is unaffected).'

write_note "$DIST/UISounds/QuestCompleted" \
  '【UI 音效：任务完成】任务完成时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: quest completed] Fires when a quest completes. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/QuestFailed" \
  '【UI 音效：任务失败】任务失败时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: quest failed] Fires when a quest fails. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/QuestFinished" \
  '【UI 音效：任务全部完成】任务整条完成时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: quest fully finished] Fires when a quest is fully finished. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/QuestStarted" \
  '【UI 音效：接受任务】接受任务时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: quest accepted] Fires when a quest is accepted. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/QuestSubtaskComplete" \
  '【UI 音效：任务子目标完成】任务子目标完成时触发（完成最后一个目标时会同时触发"任务完成"音效）。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: quest subtask complete] Fires when a quest objective completes (the quest-completed sound fires too when the last objective completes). In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/DeathSting" \
  '【UI 音效：死亡提示音】死亡结算界面出现时触发（独立于 DeathMusic 文件夹）。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: death sting] Fires when the death results screen appears (independent of the DeathMusic folder). In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/ErrorSound" \
  '【UI 音效：错误提示音】错误提示时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: error] Fires on error popups. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/TradeSound" \
  '【UI 音效：交易完成音】交易/购买完成时触发。"6. UI 音效设置"中可调 UI 音效音量（或开启"为每个UI单独设置音效音量"后调本音效的单独音量）并单独启用本音效（启用开关不带文件夹名；关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量）。' \
  '[UI sound: trade complete] Fires when a trade/purchase completes. In "6. UI Sound Settings" you can set the UI sounds volume (or enable "Per-UI sound volume" and adjust its individual volume) and enable this sound individually (toggle title without folder name; when disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings).'
write_note "$DIST/UISounds/MainQuestChapterStarted" \
  '【UI 音效：主线章节开始】主线章节开始时触发（对应 EUISoundType.MainQuestChapterStarted）。默认使用 QuestStarted 文件夹（"6. UI 音效设置"中的"主线章节与主线任务使用普通任务音效"默认开；开启"为每个UI单独设置音效音量"时使用 QuestStarted 的单独音量）；关闭该开关时改用本文件夹。当前生效文件夹的启用开关关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量。' \
  '[UI sound: main quest chapter started] Fires when a main quest chapter starts (EUISoundType.MainQuestChapterStarted). Uses the QuestStarted folder by default ("Main quests use common quest sounds" in "6. UI Sound Settings" defaults on; with "Per-UI sound volume" on, the QuestStarted per-UI volume is used); when that switch is off, this folder is used. When the active folder is disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings.'
write_note "$DIST/UISounds/MainQuestChapterFinished" \
  '【UI 音效：主线章节完成】主线章节完成时触发（对应 EUISoundType.MainQuestChapterFinished）。默认使用 QuestFinished 文件夹（"6. UI 音效设置"中的"主线章节与主线任务使用普通任务音效"默认开；开启"为每个UI单独设置音效音量"时使用 QuestFinished 的单独音量）；关闭该开关时改用本文件夹。当前生效文件夹的启用开关关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量。' \
  '[UI sound: main quest chapter finished] Fires when a main quest chapter finishes (EUISoundType.MainQuestChapterFinished). Uses the QuestFinished folder by default ("Main quests use common quest sounds" in "6. UI Sound Settings" defaults on; with "Per-UI sound volume" on, the QuestFinished per-UI volume is used); when that switch is off, this folder is used. When the active folder is disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings.'
write_note "$DIST/UISounds/MainQuestChapterFailed" \
  '【UI 音效：主线章节失败】主线章节失败时触发（对应 EUISoundType.MainQuestChapterFailed；与原版"任务失败"共用原版音效片段，但作为独立槽位拦截）。默认使用 QuestFailed 文件夹（"6. UI 音效设置"中的"主线章节与主线任务使用普通任务音效"默认开；开启"为每个UI单独设置音效音量"时使用 QuestFailed 的单独音量）；关闭该开关时改用本文件夹。当前生效文件夹的启用开关关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量。' \
  '[UI sound: main quest chapter failed] Fires when a main quest chapter fails (EUISoundType.MainQuestChapterFailed; it shares the vanilla failed-quest clip but is intercepted as its own slot). Uses the QuestFailed folder by default ("Main quests use common quest sounds" in "6. UI Sound Settings" defaults on; with "Per-UI sound volume" on, the QuestFailed per-UI volume is used); when that switch is off, this folder is used. When the active folder is disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings.'
write_note "$DIST/UISounds/MainQuestTaskFinished" \
  '【UI 音效：主线任务完成】主线任务完成时触发（对应 EUISoundType.MainQuestTaskFinished）。默认使用 QuestCompleted 文件夹（"6. UI 音效设置"中的"主线章节与主线任务使用普通任务音效"默认开；开启"为每个UI单独设置音效音量"时使用 QuestCompleted 的单独音量）；关闭该开关时改用本文件夹。当前生效文件夹的启用开关关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量。' \
  '[UI sound: main quest task finished] Fires when a main quest task finishes (EUISoundType.MainQuestTaskFinished). Uses the QuestCompleted folder by default ("Main quests use common quest sounds" in "6. UI Sound Settings" defaults on; with "Per-UI sound volume" on, the QuestCompleted per-UI volume is used); when that switch is off, this folder is used. When the active folder is disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings.'
write_note "$DIST/UISounds/MainQuestTaskFailed" \
  '【UI 音效：主线任务失败】主线任务失败时触发（对应 EUISoundType.MainQuestTaskFailed）。默认使用 QuestFailed 文件夹（"6. UI 音效设置"中的"主线章节与主线任务使用普通任务音效"默认开；开启"为每个UI单独设置音效音量"时使用 QuestFailed 的单独音量）；关闭该开关时改用本文件夹。当前生效文件夹的启用开关关闭时跳过自定义音效、播放游戏原版音效；开启时文件夹有音频则替换原版，为空或加载失败时回退原版；音量为 0 时自定义音效静音并抑制原版，回退使用的原版音效不受音量影响；最终音量 = 该音效音量 × 设置中的主界面音量。' \
  '[UI sound: main quest task failed] Fires when a main quest task fails (EUISoundType.MainQuestTaskFailed). Uses the QuestFailed folder by default ("Main quests use common quest sounds" in "6. UI Sound Settings" defaults on; with "Per-UI sound volume" on, the QuestFailed per-UI volume is used); when that switch is off, this folder is used. When the active folder is disabled, the custom sound is skipped and the vanilla game sound plays; when enabled, audio in the folder replaces vanilla, and an empty or failed folder falls back to vanilla; a volume of 0 makes only the custom sound silent and still suppresses vanilla, while the vanilla fallback sound is not affected by the volume; final volume = this sound volume × Main interface volume in settings.'

echo "文件夹树创建完成 / Folder tree created:"
find "$DIST" -type d | sort

done
