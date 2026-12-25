using System;

namespace FavoriteMusicPlayer.Tests
{
    internal static class UiSoundRoutingTests
    {
        private static readonly string[] ExpectedFolders =
        {
            "QuestCompleted", "QuestFailed", "QuestFinished", "QuestStarted", "QuestSubtaskComplete",
            "DeathSting", "ErrorSound", "TradeSound",
            "MainQuestChapterStarted", "MainQuestChapterFinished", "MainQuestChapterFailed",
            "MainQuestTaskFinished", "MainQuestTaskFailed"
        };

        private static readonly UiSoundSlot[] ExpectedSlots =
        {
            UiSoundSlot.QuestCompleted, UiSoundSlot.QuestFailed, UiSoundSlot.QuestFinished,
            UiSoundSlot.QuestStarted, UiSoundSlot.QuestSubtaskComplete, UiSoundSlot.DeathSting,
            UiSoundSlot.ErrorSound, UiSoundSlot.TradeSound,
            UiSoundSlot.MainQuestChapterStarted, UiSoundSlot.MainQuestChapterFinished,
            UiSoundSlot.MainQuestChapterFailed, UiSoundSlot.MainQuestTaskFinished,
            UiSoundSlot.MainQuestTaskFailed
        };

        public static void RunAll()
        {
            Run("slot count and folder names order", SlotCountAndFolderOrder);
            Run("dedicated mode keeps every slot unchanged", DedicatedModeIdentity);
            Run("common mode maps all main quest slots to ordinary slots", CommonModeMapsMainQuestSlots);
            Run("non-main slots are unaffected in both modes", NonMainSlotsUnaffected);
            Run("IsMainQuestSlot boundaries", MainQuestSlotBoundaries);
        }

        private static void Run(string name, Action test)
        {
            Program.Run("ui sound routing: " + name, test);
        }

        private static void SlotCountAndFolderOrder()
        {
            Assert.Equal(13, UiSoundRouting.SlotCount, "SlotCount");
            Assert.Equal(UiSoundRouting.SlotCount, UiSoundRouting.FolderNames.Length, "FolderNames length");
            Assert.Equal(UiSoundRouting.SlotCount, ExpectedFolders.Length, "ExpectedFolders length");
            Assert.Equal(UiSoundRouting.SlotCount, ExpectedSlots.Length, "ExpectedSlots length");

            Array values = Enum.GetValues(typeof(UiSoundSlot));
            Assert.Equal(UiSoundRouting.SlotCount, values.Length, "UiSoundSlot member count");

            bool[] seenValues = new bool[UiSoundRouting.SlotCount];
            foreach (UiSoundSlot value in values)
            {
                int raw = (int)value;
                Assert.True(raw >= 0 && raw < UiSoundRouting.SlotCount,
                    "UiSoundSlot value out of range: " + value + " = " + raw);
                Assert.False(seenValues[raw], "duplicate UiSoundSlot value " + raw);
                seenValues[raw] = true;
            }
            for (int i = 0; i < seenValues.Length; i++)
            {
                Assert.True(seenValues[i], "UiSoundSlot missing value " + i);
            }

            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                UiSoundSlot expectedSlot = ExpectedSlots[i];
                Assert.Equal(ExpectedFolders[i], UiSoundRouting.FolderNames[i], "FolderNames[" + i + "]");
                Assert.True(Enum.IsDefined(typeof(UiSoundSlot), expectedSlot),
                    "UiSoundSlot member defined: " + expectedSlot);
                Assert.Equal(i, (int)expectedSlot, "UiSoundSlot value of " + expectedSlot);
                Assert.True(Enum.IsDefined(typeof(UiSoundSlot), i),
                    "UiSoundSlot defined for index " + i);
                Assert.Equal(expectedSlot, (UiSoundSlot)i, "index " + i + " maps to " + expectedSlot);
                Assert.Equal(ExpectedFolders[i], Enum.GetName(typeof(UiSoundSlot), i),
                    "UiSoundSlot name at " + i);
            }
        }

        private static void DedicatedModeIdentity()
        {
            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                UiSoundSlot slot = (UiSoundSlot)i;
                Assert.Equal(slot, UiSoundRouting.ResolveSlot(slot, false), "dedicated mode keeps " + slot);
            }
        }

        private static void CommonModeMapsMainQuestSlots()
        {
            Assert.Equal(UiSoundSlot.QuestStarted,
                UiSoundRouting.ResolveSlot(UiSoundSlot.MainQuestChapterStarted, true),
                "MainQuestChapterStarted -> QuestStarted");
            Assert.Equal(UiSoundSlot.QuestFinished,
                UiSoundRouting.ResolveSlot(UiSoundSlot.MainQuestChapterFinished, true),
                "MainQuestChapterFinished -> QuestFinished");
            Assert.Equal(UiSoundSlot.QuestFailed,
                UiSoundRouting.ResolveSlot(UiSoundSlot.MainQuestChapterFailed, true),
                "MainQuestChapterFailed -> QuestFailed");
            Assert.Equal(UiSoundSlot.QuestCompleted,
                UiSoundRouting.ResolveSlot(UiSoundSlot.MainQuestTaskFinished, true),
                "MainQuestTaskFinished -> QuestCompleted");
            Assert.Equal(UiSoundSlot.QuestFailed,
                UiSoundRouting.ResolveSlot(UiSoundSlot.MainQuestTaskFailed, true),
                "MainQuestTaskFailed -> QuestFailed");

            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                UiSoundSlot slot = (UiSoundSlot)i;
                if (!UiSoundRouting.IsMainQuestSlot(slot))
                {
                    continue;
                }
                UiSoundSlot resolved = UiSoundRouting.ResolveSlot(slot, true);
                Assert.False(UiSoundRouting.IsMainQuestSlot(resolved),
                    "common mode resolved slot is not a main quest slot: " + slot + " -> " + resolved);
            }
        }

        private static void NonMainSlotsUnaffected()
        {
            for (int i = 0; i < UiSoundRouting.SlotCount; i++)
            {
                UiSoundSlot slot = (UiSoundSlot)i;
                if (UiSoundRouting.IsMainQuestSlot(slot))
                {
                    continue;
                }
                Assert.Equal(slot, UiSoundRouting.ResolveSlot(slot, false), "dedicated " + slot);
                Assert.Equal(slot, UiSoundRouting.ResolveSlot(slot, true), "common " + slot);
            }
        }

        private static void MainQuestSlotBoundaries()
        {
            Assert.False(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.QuestCompleted), "QuestCompleted");
            Assert.False(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.TradeSound), "TradeSound");
            Assert.True(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.MainQuestChapterStarted), "MainQuestChapterStarted");
            Assert.True(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.MainQuestChapterFinished), "MainQuestChapterFinished");
            Assert.True(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.MainQuestChapterFailed), "MainQuestChapterFailed");
            Assert.True(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.MainQuestTaskFinished), "MainQuestTaskFinished");
            Assert.True(UiSoundRouting.IsMainQuestSlot(UiSoundSlot.MainQuestTaskFailed), "MainQuestTaskFailed");
            Assert.False(UiSoundRouting.IsMainQuestSlot((UiSoundSlot)(-1)), "negative index");
            Assert.False(UiSoundRouting.IsMainQuestSlot((UiSoundSlot)UiSoundRouting.SlotCount), "out of range index");
        }
    }
}
