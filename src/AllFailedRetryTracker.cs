namespace FavoriteMusicPlayer
{
    internal enum RetryAction
    {
        None,
        WaitStarted,
        RetryNow,
        ExhaustedNow
    }

    // Per-channel "all tracks failed" retry state machine.
    // Allows at most MaxRetries automatic retries spaced by RetryDelaySeconds;
    // once exhausted, automatic retries stop for the rest of the process.
    internal sealed class AllFailedRetryTracker
    {
        public const int MaxRetries = 3;
        public const float RetryDelaySeconds = 5f;

        private int retriesUsed;
        private bool waiting;
        private float retryAt;
        private bool retryInProgress;
        private bool exhausted;

        public int RetriesUsed
        {
            get { return retriesUsed; }
        }

        public bool IsExhausted
        {
            get { return exhausted; }
        }

        // Called on every frame where the channel scan finds no playable track.
        // RetryNow requires the caller to perform one synchronous retry (clear failed
        // markers and reload) and report its outcome on the next call.
        public RetryAction OnAllFailed(float now)
        {
            if (exhausted)
            {
                return RetryAction.None;
            }
            if (retryInProgress)
            {
                retryInProgress = false;
                if (retriesUsed >= MaxRetries)
                {
                    MarkExhausted();
                    return RetryAction.ExhaustedNow;
                }
                waiting = true;
                retryAt = now + RetryDelaySeconds;
                return RetryAction.WaitStarted;
            }
            if (waiting)
            {
                if (now < retryAt)
                {
                    return RetryAction.None;
                }
                waiting = false;
                retriesUsed++;
                retryInProgress = true;
                return RetryAction.RetryNow;
            }
            if (retriesUsed >= MaxRetries)
            {
                MarkExhausted();
                return RetryAction.ExhaustedNow;
            }
            // First all-failed scan of a new playlist: wait a full delay before retry #1.
            waiting = true;
            retryAt = now + RetryDelaySeconds;
            return RetryAction.WaitStarted;
        }

        // Playback started successfully; ends the current cycle without restoring retry budget.
        public void NotifyPlaybackStarted()
        {
            waiting = false;
            retryInProgress = false;
        }

        // A new playlist generation begins; cancels pending wait/retry markers,
        // keeping used retry count and exhausted state.
        public void BeginNewGeneration()
        {
            waiting = false;
            retryInProgress = false;
        }

        private void MarkExhausted()
        {
            exhausted = true;
            waiting = false;
            retryInProgress = false;
        }
    }
}
