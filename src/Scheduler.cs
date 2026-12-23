using System;
using System.Collections.Generic;
using UnityEngine;

namespace FavoriteMusicPlayer
{
    // Frame-driven timer queue for track-end callbacks; advanced on the main thread from
    // MusicPlayerBehaviour.Update via Tick().
    internal static class Scheduler
    {
        internal sealed class ScheduledTimer
        {
            internal bool Cancelled;
        }

        private sealed class Entry
        {
            internal float DueTime;
            internal Action Callback;
            internal ScheduledTimer Timer;
        }

        private static readonly List<Entry> entries = new List<Entry>();

        internal static ScheduledTimer Schedule(float delaySeconds, Action callback)
        {
            var timer = new ScheduledTimer();
            if (callback == null)
            {
                return timer;
            }
            entries.Add(new Entry
            {
                DueTime = Time.time + Mathf.Max(delaySeconds, 0f),
                Callback = callback,
                Timer = timer
            });
            return timer;
        }

        internal static void Cancel(ScheduledTimer timer)
        {
            if (timer != null)
            {
                timer.Cancelled = true;
            }
        }

        internal static void Tick()
        {
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                if (entries[i].Timer == null || entries[i].Timer.Cancelled)
                {
                    entries.RemoveAt(i);
                }
            }

            float now = Time.time;
            List<Entry> due = null;
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].DueTime <= now)
                {
                    if (due == null)
                    {
                        due = new List<Entry>();
                    }
                    due.Add(entries[i]);
                }
            }
            if (due == null)
            {
                return;
            }

            // Remove all due entries before invoking callbacks so that a callback cancelling
            // another timer or scheduling a new one cannot mutate the due list.
            foreach (Entry entry in due)
            {
                entries.Remove(entry);
            }
            foreach (Entry entry in due)
            {
                if (entry.Timer.Cancelled)
                {
                    continue;
                }
                try
                {
                    entry.Callback();
                }
                catch (Exception e)
                {
                    Plugin.LogSource?.LogError("Scheduler callback error: " + e);
                }
            }
        }
    }
}
