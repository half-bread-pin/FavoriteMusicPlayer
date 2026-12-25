namespace FavoriteMusicPlayer
{
    // UI 音效槽位，顺序与 UISounds 子文件夹、每项启用开关一一对应。
    internal enum UiSoundSlot
    {
        QuestCompleted = 0,
        QuestFailed,
        QuestFinished,
        QuestStarted,
        QuestSubtaskComplete,
        DeathSting,
        ErrorSound,
        TradeSound,
        MainQuestChapterStarted,
        MainQuestChapterFinished,
        MainQuestChapterFailed,
        MainQuestTaskFinished,
        MainQuestTaskFailed
    }

    // UI 音效路由规则（纯托管，供游戏补丁与单元测试共用）。
    internal static class UiSoundRouting
    {
        internal const int SlotCount = 13;

        // UISounds 下的子文件夹名，按 UiSoundSlot 顺序排列。
        internal static readonly string[] FolderNames =
        {
            "QuestCompleted", "QuestFailed", "QuestFinished", "QuestStarted", "QuestSubtaskComplete",
            "DeathSting", "ErrorSound", "TradeSound",
            "MainQuestChapterStarted", "MainQuestChapterFinished", "MainQuestChapterFailed",
            "MainQuestTaskFinished", "MainQuestTaskFailed"
        };

        internal static bool IsMainQuestSlot(UiSoundSlot slot)
        {
            return slot == UiSoundSlot.MainQuestChapterStarted
                || slot == UiSoundSlot.MainQuestChapterFinished
                || slot == UiSoundSlot.MainQuestChapterFailed
                || slot == UiSoundSlot.MainQuestTaskFinished
                || slot == UiSoundSlot.MainQuestTaskFailed;
        }

        // 开启"主线使用普通任务音效"时，主线章节与主线任务槽位映射到对应的普通任务文件夹；
        // 关闭时各槽位保持使用自身文件夹。
        internal static UiSoundSlot ResolveSlot(UiSoundSlot slot, bool mainQuestUsesCommonQuestSounds)
        {
            if (!mainQuestUsesCommonQuestSounds)
            {
                return slot;
            }
            switch (slot)
            {
                case UiSoundSlot.MainQuestChapterStarted:
                    return UiSoundSlot.QuestStarted;
                case UiSoundSlot.MainQuestChapterFinished:
                    return UiSoundSlot.QuestFinished;
                case UiSoundSlot.MainQuestChapterFailed:
                    return UiSoundSlot.QuestFailed;
                case UiSoundSlot.MainQuestTaskFinished:
                    return UiSoundSlot.QuestCompleted;
                case UiSoundSlot.MainQuestTaskFailed:
                    return UiSoundSlot.QuestFailed;
                default:
                    return slot;
            }
        }
    }
}
