using System;

namespace FavoriteMusicPlayer.Tests
{
    internal static class AllFailedRetryTrackerTests
    {
        public static void RunAll()
        {
            Run("retry waits 5s, retries at most 3 times, exhausts once", RetryLifecycle);
            Run("timing boundary 4.9s vs 5.0s and waiting stays silent", TimingBoundary);
            Run("successful playback keeps used retry budget", SuccessKeepsBudget);
            Run("third successful retry then all failed exhausts immediately", ThirdSuccessThenExhausts);
            Run("exhausted reset recovery stays silent", ExhaustedResetRecovery);
            Run("begin new generation cancels wait and preserves budget", BeginNewGenerationPreservesBudget);
            Run("notify playback started cancels pending wait", NotifyClearsWaiting);
            Run("exhausted is reported only once across repeated calls", ExhaustedOnce);
            Run("separate trackers are independent", SeparateTrackers);
            Run("negative timestamps behave consistently", NegativeTime);
        }

        private static void Run(string name, Action test)
        {
            Program.Run("retry: " + name, test);
        }

        private static float ExhaustTracker(AllFailedRetryTracker tracker, float startTime)
        {
            float now = startTime;
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(now), "exhaust setup: first all-failed waits");
            for (int i = 0; i < AllFailedRetryTracker.MaxRetries; i++)
            {
                now += AllFailedRetryTracker.RetryDelaySeconds;
                Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(now), "exhaust setup: retry " + (i + 1));
                now += 0.1f;
                RetryAction action = tracker.OnAllFailed(now);
                if (i < AllFailedRetryTracker.MaxRetries - 1)
                {
                    Assert.Equal(RetryAction.WaitStarted, action, "exhaust setup: failed retry waits");
                }
                else
                {
                    Assert.Equal(RetryAction.ExhaustedNow, action, "exhaust setup: final failure exhausts");
                }
            }
            Assert.True(tracker.IsExhausted, "exhaust setup: tracker must be exhausted");
            return now;
        }

        private static void RetryLifecycle()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(3, AllFailedRetryTracker.MaxRetries, "MaxRetries constant");
            Assert.Equal(5f, AllFailedRetryTracker.RetryDelaySeconds, "RetryDelaySeconds constant");
            Assert.False(tracker.IsExhausted, "new tracker is not exhausted");
            Assert.Equal(0, tracker.RetriesUsed, "new tracker has no retries used");

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(0f), "first all-failed starts wait");
            Assert.Equal(0, tracker.RetriesUsed, "first wait does not consume retry");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(0f), "waiting same frame is silent");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(4.9f), "still waiting at 4.9s");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(5f), "first retry at 5.0s");
            Assert.Equal(1, tracker.RetriesUsed, "first retry counted");
            Assert.False(tracker.IsExhausted, "not exhausted after first retry");
        }

        private static void TimingBoundary()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(10f), "wait starts at 10s");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(14.9f), "14.9s is still waiting");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(MathF.BitDecrement(15f)), "just below 15s is still waiting");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(15f), "15.0s starts retry");
            Assert.Equal(1, tracker.RetriesUsed, "one retry used");

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(15f), "failed retry starts a new wait");
            Assert.Equal(1, tracker.RetriesUsed, "new wait does not consume retry");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(19.999f), "waiting before next deadline");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(20f), "second retry at 20s");
            Assert.Equal(2, tracker.RetriesUsed, "two retries used");

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(20.1f), "failed retry starts new wait");
            int silentCalls = 0;
            for (int i = 0; i < 20; i++)
            {
                if (tracker.OnAllFailed(20.2f + i * 0.05f) == RetryAction.None)
                {
                    silentCalls++;
                }
            }
            Assert.Equal(20, silentCalls, "repeated waiting calls must return None");
            Assert.Equal(2, tracker.RetriesUsed, "waiting calls never consume retries");
        }

        private static void SuccessKeepsBudget()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(0f), "first wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(5f), "first retry");
            tracker.NotifyPlaybackStarted();
            Assert.Equal(1, tracker.RetriesUsed, "success keeps used retries");
            Assert.False(tracker.IsExhausted, "success does not exhaust");

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(20f), "later all-failed waits again");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(24.9f), "later wait still enforced");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(25f), "second retry");
            Assert.Equal(2, tracker.RetriesUsed, "second retry counted");
            tracker.NotifyPlaybackStarted();

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(40f), "third wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(45f), "third retry");
            Assert.Equal(3, tracker.RetriesUsed, "third retry counted");
            tracker.NotifyPlaybackStarted();
            Assert.False(tracker.IsExhausted, "third successful retry is not exhausted yet");
        }

        private static void ThirdSuccessThenExhausts()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(0f), "first wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(5f), "retry 1");
            tracker.NotifyPlaybackStarted();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(20f), "second wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(25f), "retry 2");
            tracker.NotifyPlaybackStarted();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(40f), "third wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(45f), "retry 3");
            tracker.NotifyPlaybackStarted();
            Assert.Equal(3, tracker.RetriesUsed, "three retries used");
            Assert.False(tracker.IsExhausted, "third success is not exhausted");

            Assert.Equal(RetryAction.ExhaustedNow, tracker.OnAllFailed(60f), "all failed after budget used exhausts immediately");
            Assert.True(tracker.IsExhausted, "tracker now exhausted");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(60f), "exhausted stays silent");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(100f), "exhausted stays silent later");
            Assert.Equal(3, tracker.RetriesUsed, "exhaustion does not change retry count");
        }

        private static void ExhaustedResetRecovery()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            float now = ExhaustTracker(tracker, 0f);
            Assert.Equal(3, tracker.RetriesUsed, "exhausted after three retries");
            Assert.True(tracker.IsExhausted, "tracker exhausted");

            tracker.BeginNewGeneration();
            Assert.True(tracker.IsExhausted, "new generation preserves exhausted");
            Assert.Equal(3, tracker.RetriesUsed, "new generation preserves retry count");

            float t = now;
            for (int i = 0; i < 10; i++)
            {
                Assert.Equal(RetryAction.None, tracker.OnAllFailed(t + i * 10f), "exhausted reset recovery never retries");
            }
            tracker.NotifyPlaybackStarted();
            Assert.True(tracker.IsExhausted, "notify keeps exhausted");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(t + 200f), "still silent after notify");
        }

        private static void BeginNewGenerationPreservesBudget()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(0f), "initial wait");
            tracker.BeginNewGeneration();
            Assert.Equal(0, tracker.RetriesUsed, "new generation does not consume retry");
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(1f), "new generation starts fresh wait");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(5f), "old wait canceled");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(5.9f), "still waiting before new deadline");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(6f), "retry at new deadline");
            Assert.Equal(1, tracker.RetriesUsed, "first retry counted");
            tracker.NotifyPlaybackStarted();

            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(20f), "second wait");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(25f), "second retry");
            Assert.Equal(2, tracker.RetriesUsed, "two retries used");
            tracker.BeginNewGeneration();
            Assert.Equal(2, tracker.RetriesUsed, "begin generation keeps used retries");
            Assert.False(tracker.IsExhausted, "begin generation does not exhaust");
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(100f), "new generation all-failed waits full delay");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(104.9f), "wait before last retry");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(105f), "last retry after fresh wait");
            Assert.Equal(3, tracker.RetriesUsed, "third retry counted");
        }

        private static void NotifyClearsWaiting()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(0f), "initial wait");
            tracker.NotifyPlaybackStarted();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(1f), "notify cancels wait, next all-failed waits again");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(5f), "old wait deadline no longer fires");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(5.9f), "still waiting before new deadline");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(6f), "new wait deadline fires");
            Assert.Equal(1, tracker.RetriesUsed, "first retry counted");

            tracker.NotifyPlaybackStarted();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(7f), "subsequent all-failed waits again");
            Assert.Equal(1, tracker.RetriesUsed, "waiting does not consume retry");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(12f), "next retry at 12s");
            Assert.Equal(2, tracker.RetriesUsed, "second retry counted");
        }

        private static void ExhaustedOnce()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            float now = 0f;
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(now), "first wait");
            int retryNowCount = 0;
            int exhaustedCount = 0;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                now += AllFailedRetryTracker.RetryDelaySeconds;
                RetryAction action = tracker.OnAllFailed(now);
                Assert.Equal(RetryAction.RetryNow, action, "retry " + attempt + " should start");
                retryNowCount++;
                Assert.Equal(attempt, tracker.RetriesUsed, "retry count after attempt " + attempt);
                Assert.False(tracker.IsExhausted, "not exhausted before attempt result " + attempt);
                now += 0.1f;
                action = tracker.OnAllFailed(now);
                if (attempt < 3)
                {
                    Assert.Equal(RetryAction.WaitStarted, action, "failed retry " + attempt + " waits");
                    Assert.False(tracker.IsExhausted, "not exhausted after failed retry " + attempt);
                }
                else
                {
                    Assert.Equal(RetryAction.ExhaustedNow, action, "third failed retry exhausts");
                    Assert.True(tracker.IsExhausted, "exhausted after third failed retry");
                    exhaustedCount++;
                }
            }
            Assert.Equal(3, retryNowCount, "three retries were started");
            Assert.Equal(1, exhaustedCount, "exhausted reported once");

            for (int i = 0; i < 50; i++)
            {
                Assert.Equal(RetryAction.None, tracker.OnAllFailed(now + i), "post-exhausted call is silent");
            }
            Assert.Equal(3, tracker.RetriesUsed, "post-exhausted calls never add retries");
        }

        private static void SeparateTrackers()
        {
            AllFailedRetryTracker first = new AllFailedRetryTracker();
            AllFailedRetryTracker second = new AllFailedRetryTracker();
            ExhaustTracker(first, 0f);
            Assert.True(first.IsExhausted, "first exhausted");
            Assert.False(second.IsExhausted, "second not affected");
            Assert.Equal(0, second.RetriesUsed, "second retry count untouched");
            Assert.Equal(RetryAction.WaitStarted, second.OnAllFailed(0f), "second starts its own wait");
            Assert.Equal(RetryAction.RetryNow, second.OnAllFailed(5f), "second retries independently");
            Assert.Equal(1, second.RetriesUsed, "second used one retry");
            Assert.Equal(RetryAction.None, first.OnAllFailed(100f), "first remains silent");
        }

        private static void NegativeTime()
        {
            AllFailedRetryTracker tracker = new AllFailedRetryTracker();
            Assert.Equal(RetryAction.WaitStarted, tracker.OnAllFailed(-10f), "wait starts at negative time");
            Assert.Equal(RetryAction.None, tracker.OnAllFailed(-5.1f), "still waiting before deadline");
            Assert.Equal(RetryAction.RetryNow, tracker.OnAllFailed(-5f), "retry at deadline");
            Assert.Equal(1, tracker.RetriesUsed, "retry counted");
        }
    }
}
