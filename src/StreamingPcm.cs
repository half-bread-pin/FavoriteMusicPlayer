using System;
using System.Threading;

namespace FavoriteMusicPlayer
{
    // Streams a decoded audio file through a lock-free ring buffer to Unity's audio thread.
    // Main-thread methods own the decoder thread's lifetime; Fill and RequestSeek are called
    // from the audio thread and never block, allocate or throw.
    internal sealed class StreamingPcmPlayer : IDisposable
    {
        private const long MaxRingFrames = 384000;
        private const int MinRingFrames = 32768;
        private const int WorkerBlockFrames = 8192;
        private const int StartTimeoutMs = 5000;
        private const int JoinTimeoutMs = 1500;

        private readonly string _path;
        private readonly int _channels;
        private readonly int _sampleRate;
        private readonly long _totalFrames;
        private readonly int _capacityFloats;
        private readonly int _prefillFloats;
        private readonly long _totalFloats;

        private readonly AutoResetEvent _wakeEvent = new AutoResetEvent(false);
        private readonly ManualResetEventSlim _prefillEvent = new ManualResetEventSlim(false);
        private readonly AutoResetEvent _rewindDoneEvent = new AutoResetEvent(false);
        private readonly object _prefillLock = new object();

        private float[] _ring;
        private volatile bool _active;
        private volatile bool _stopRequested;
        private int _resetting;
        private volatile bool _eof;
        private volatile bool _seekToEnd;
        private int _inFlight;
        private int _workerBusy;
        private int _prefillSignaled;
        private long _prefillVersion;
        private long _prefillSignaledVersion = -1;
        private long _writeFloats;
        private long _readFloats;
        private long _seekFrame = -1;
        private int _rewindState;
        private int _zeroSeekRedundant = 1;
        private string _lastError;
        private Thread _worker;
        private volatile bool _hasOutput;
        private bool _disposed;

        public StreamingPcmPlayer(string path, int channels, int sampleRate, long totalFrames)
        {
            _path = path;
            _channels = channels;
            _sampleRate = sampleRate;
            _totalFrames = totalFrames;
            // Short clips get a ring sized to the whole clip so the entire stream stays buffered
            // and replay needs no decoder work.
            long defaultRingFrames = Math.Min(Math.Max((long)sampleRate * 4L, MinRingFrames), MaxRingFrames);
            long ringFrames = (totalFrames > 0 && totalFrames <= defaultRingFrames) ? Math.Max(totalFrames, 1) : defaultRingFrames;
            int capacityFrames = ringFrames > int.MaxValue ? int.MaxValue : (int)ringFrames;
            int effectiveChannels = channels > 0 ? channels : 0;
            long capacityFloats = (long)capacityFrames * effectiveChannels;
            _capacityFloats = capacityFloats > int.MaxValue ? int.MaxValue : (int)capacityFloats;
            _totalFloats = (long)totalFrames * Math.Max(channels, 0);
            long prefillFrames = Math.Min(Math.Min(capacityFrames / 2, totalFrames), Math.Max(sampleRate, MinRingFrames));
            if (prefillFrames < 0)
            {
                prefillFrames = 0;
            }
            long prefillFloats = prefillFrames * effectiveChannels;
            _prefillFloats = prefillFloats > int.MaxValue ? int.MaxValue : (int)prefillFloats;
        }

        // True between a successful Start and Stop.
        public bool IsActive
        {
            get { return _active; }
        }

        // True once the audio thread has pulled decoded floats from the ring in this session.
        public bool HasOutput
        {
            get { return _hasOutput; }
        }

        // First error recorded by the decoder thread or audio callbacks; null when no error occurred.
        public string LastError
        {
            get { return Volatile.Read(ref _lastError); }
        }

        // Main thread: opens the stream on a background decoder thread and waits for the initial
        // prefetch (or EOF/error), bounded by StartTimeoutMs. Returns false on open failure,
        // worker error or when a previous decoder thread could not be joined.
        public bool Start()
        {
            return StartCore(true);
        }

        // Main thread: starts filling the ring buffer in the background without waiting for the
        // initial prefetch. Returns true once the decoder thread is running; errors are recorded
        // asynchronously and surface on the next Restart fallback. A session that already played
        // schedules a background rewind to frame 0 instead of blocking on a restart.
        public bool Prewarm()
        {
            if (_disposed)
            {
                return false;
            }
            if (_active && _worker != null && _worker.IsAlive && !_stopRequested && string.IsNullOrEmpty(LastError))
            {
                if (Volatile.Read(ref _rewindState) != 0)
                {
                    return true;
                }
                if (!_hasOutput && Volatile.Read(ref _readFloats) == 0)
                {
                    return true;
                }
                // Rewind supersedes any pending seek. Close the rewind gate before discarding the
                // pending seek so Fill never observes an idle gate while the seek is cleared.
                Interlocked.Exchange(ref _zeroSeekRedundant, 1);
                bool startedRewind = Interlocked.CompareExchange(ref _rewindState, 1, 0) == 0;
                Interlocked.Exchange(ref _seekFrame, -1L);
                if (startedRewind)
                {
                    SignalConsumerWake();
                }
                return true;
            }
            return StartCore(false);
        }

        private bool StartCore(bool waitForPrefill)
        {
            if (_disposed)
            {
                return false;
            }
            if (!StopWorker())
            {
                return false;
            }
            if (_channels <= 0 || _sampleRate <= 0 || _totalFrames <= 0 || _capacityFloats <= 0)
            {
                Interlocked.CompareExchange(ref _lastError, "Invalid audio stream parameters", null);
                return false;
            }
            Volatile.Write(ref _lastError, null);
            Interlocked.Exchange(ref _rewindState, 0);
            try
            {
                Volatile.Write(ref _ring, new float[_capacityFloats]);
            }
            catch (Exception e)
            {
                Interlocked.CompareExchange(ref _lastError, "Failed to allocate ring buffer: " + e.Message, null);
                return false;
            }
            _writeFloats = 0;
            _readFloats = 0;
            _eof = false;
            _seekToEnd = false;
            Interlocked.Exchange(ref _workerBusy, 0);
            Interlocked.Exchange(ref _seekFrame, -1);
            Interlocked.Exchange(ref _zeroSeekRedundant, 1);
            ResetPrefillSignal();
            _stopRequested = false;
            _hasOutput = false;
            try
            {
                _wakeEvent.Reset();
            }
            catch (Exception)
            {
            }
            Interlocked.Exchange(ref _resetting, 0);
            _active = true;
            Thread worker;
            try
            {
                worker = new Thread(WorkerMain);
                worker.IsBackground = true;
                worker.Name = "FavoriteMusicPlayer.StreamingPcm";
            }
            catch (Exception e)
            {
                _active = false;
                Volatile.Write(ref _ring, null);
                Interlocked.CompareExchange(ref _lastError, "Failed to create decoder thread: " + e.Message, null);
                return false;
            }
            _worker = worker;
            try
            {
                worker.Start();
            }
            catch (Exception e)
            {
                _worker = null;
                _active = false;
                Volatile.Write(ref _ring, null);
                Interlocked.CompareExchange(ref _lastError, "Failed to start decoder thread: " + e.Message, null);
                return false;
            }
            if (!waitForPrefill)
            {
                return _active;
            }
            return WaitForPrefill();
        }

        // Main thread: waits for the initial prefetch to fill the ring (or EOF/error). Stops the
        // worker and records LastError on timeout or decoder failure. Polls periodically so an
        // error or worker exit fails immediately instead of waiting out the full timeout.
        private bool WaitForPrefill()
        {
            long deadline = Environment.TickCount64 + StartTimeoutMs;
            while (true)
            {
                if (Volatile.Read(ref _lastError) != null)
                {
                    StopWorker();
                    return false;
                }
                if (!_active || _stopRequested)
                {
                    return false;
                }
                Thread worker = _worker;
                if (worker == null || !worker.IsAlive)
                {
                    Interlocked.CompareExchange(ref _lastError, "Audio stream worker exited before prefill", null);
                    StopWorker();
                    return false;
                }
                bool prefilled = Volatile.Read(ref _resetting) == 0
                    && Volatile.Read(ref _rewindState) == 0
                    && Interlocked.Read(ref _seekFrame) < 0
                    && (Volatile.Read(ref _writeFloats) > 0 || _eof);
                if (prefilled)
                {
                    lock (_prefillLock)
                    {
                        prefilled = Volatile.Read(ref _resetting) == 0
                            && Volatile.Read(ref _rewindState) == 0
                            && Interlocked.Read(ref _seekFrame) < 0
                            && (Volatile.Read(ref _writeFloats) > 0 || _eof)
                            && _prefillSignaled != 0
                            && _prefillSignaledVersion == _prefillVersion;
                    }
                }
                if (prefilled)
                {
                    if (Volatile.Read(ref _lastError) != null)
                    {
                        StopWorker();
                        return false;
                    }
                    return _active;
                }
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    Interlocked.CompareExchange(ref _lastError, "Timed out waiting for audio prefill", null);
                    StopWorker();
                    return false;
                }
                bool signaled = false;
                try
                {
                    signaled = _prefillEvent.Wait((int)Math.Min(remaining, 25L));
                }
                catch (Exception)
                {
                    Thread.Yield();
                }
                if (signaled && Volatile.Read(ref _lastError) == null
                    && (Volatile.Read(ref _resetting) != 0 || Volatile.Read(ref _rewindState) != 0
                        || Interlocked.Read(ref _seekFrame) >= 0))
                {
                    // The event can stay set while a newer pending seek or reset must finish;
                    // yield briefly instead of spinning until the new prefill is ready.
                    Thread.Sleep(1);
                }
            }
        }

        // Main thread: waits until a background rewind posted by Prewarm has reset the ring and
        // returned to idle. Falls back to a full Start when the worker failed or stopped.
        private bool WaitForPendingRewind()
        {
            if (Volatile.Read(ref _rewindState) == 0)
            {
                return true;
            }
            long deadline = Environment.TickCount64 + StartTimeoutMs;
            while (Volatile.Read(ref _rewindState) != 0)
            {
                if (_stopRequested || !_active || Volatile.Read(ref _lastError) != null)
                {
                    return false;
                }
                Thread worker = _worker;
                if (worker == null || !worker.IsAlive)
                {
                    return false;
                }
                long remaining = deadline - Environment.TickCount64;
                if (remaining <= 0)
                {
                    Interlocked.CompareExchange(ref _lastError, "Timed out waiting for audio rewind", null);
                    return false;
                }
                try
                {
                    _rewindDoneEvent.WaitOne((int)Math.Min(remaining, 25L));
                }
                catch (Exception)
                {
                    Thread.Yield();
                }
            }
            return true;
        }

        // Main thread: requests a background rewind to frame 0 on the decoder thread.
        private bool RequestRewind()
        {
            // Rewind supersedes any pending seek. Raise the rewind gate before clearing the pending
            // seek so Fill never observes an idle gate while the rewind request takes over.
            Interlocked.Exchange(ref _zeroSeekRedundant, 1);
            int existing = Interlocked.CompareExchange(ref _rewindState, 1, 0);
            Interlocked.Exchange(ref _seekFrame, -1L);
            if (existing != 0)
            {
                return true;
            }
            SignalConsumerWake();
            return _active && _worker != null && _worker.IsAlive && !_stopRequested;
        }

        // Main thread: rewinds an existing session to frame 0 for replay and returns true when the
        // session is ready with prefill. Falls back to a full Start when the session is not active.
        public bool Restart()
        {
            if (_disposed)
            {
                return false;
            }
            if (Volatile.Read(ref _rewindState) != 0 && !WaitForPendingRewind())
            {
                if (_disposed)
                {
                    return false;
                }
                return Start();
            }
            if (!_active || _worker == null || !_worker.IsAlive || _stopRequested || !string.IsNullOrEmpty(LastError))
            {
                return Start();
            }
            // A prewarmed session that has not been consumed yet only needs to wait for its
            // already-running initial prefetch; the ring state is left untouched.
            if (!_hasOutput && Volatile.Read(ref _readFloats) == 0 && !_eof)
            {
                Interlocked.Exchange(ref _zeroSeekRedundant, 1);
                return WaitForPrefill();
            }
            // Ask the decoder thread to rewind (full-buffer clips only reset the read cursor,
            // longer streams seek and refill) and wait for the new prefill signal.
            if (!RequestRewind() || !WaitForPendingRewind())
            {
                if (_disposed)
                {
                    return false;
                }
                return Start();
            }
            if (!_active || _worker == null || !_worker.IsAlive || _stopRequested
                || !string.IsNullOrEmpty(Volatile.Read(ref _lastError)))
            {
                return Start();
            }
            return WaitForPrefill();
        }

        // Main thread: stops the decoder thread and releases the ring buffer.
        public void Stop()
        {
            try
            {
                StopWorker();
            }
            catch (Exception)
            {
            }
        }

        // Audio thread: fills the destination with buffered PCM, zero-filling any remainder when
        // the stream is inactive, resetting or does not have enough data. Never blocks or throws.
        public void Fill(Span<float> destination)
        {
            try
            {
                Interlocked.Increment(ref _inFlight);
                try
                {
                    if (!_active || _stopRequested || Volatile.Read(ref _resetting) != 0
                        || Volatile.Read(ref _rewindState) != 0
                        || Interlocked.Read(ref _seekFrame) >= 0)
                    {
                        destination.Clear();
                        return;
                    }
                    float[] ring = Volatile.Read(ref _ring);
                    if (ring == null || ring.Length == 0)
                    {
                        destination.Clear();
                        return;
                    }
                    long write = Volatile.Read(ref _writeFloats);
                    long read = Volatile.Read(ref _readFloats);
                    long available = write - read;
                    if (available <= 0 || destination.Length == 0)
                    {
                        destination.Clear();
                        return;
                    }
                    int capacity = ring.Length;
                    int toCopy = (int)Math.Min(available, (long)destination.Length);
                    int start = (int)(read % capacity);
                    int first = Math.Min(toCopy, capacity - start);
                    ring.AsSpan(start, first).CopyTo(destination);
                    if (toCopy > first)
                    {
                        ring.AsSpan(0, toCopy - first).CopyTo(destination.Slice(first));
                    }
                    if (toCopy < destination.Length)
                    {
                        destination.Slice(toCopy).Clear();
                    }
                    Volatile.Write(ref _readFloats, read + toCopy);
                    if (toCopy > 0)
                    {
                        if (Volatile.Read(ref _resetting) == 0
                            && Volatile.Read(ref _rewindState) == 0
                            && Interlocked.Read(ref _seekFrame) < 0)
                        {
                            Interlocked.Exchange(ref _zeroSeekRedundant, 0);
                        }
                        _hasOutput = true;
                        if (!_eof)
                        {
                            SignalConsumerWake();
                        }
                    }
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }
            catch (Exception)
            {
                try
                {
                    destination.Clear();
                }
                catch (Exception)
                {
                }
                Interlocked.CompareExchange(ref _lastError, "PCM fill failed", null);
            }
        }

        // Audio thread: requests a reposition to the given per-channel frame. The decoder thread
        // performs the reset under an exclusive handshake so in-flight fills never observe a torn ring.
        public void RequestSeek(long frame)
        {
            try
            {
                Interlocked.Increment(ref _inFlight);
                try
                {
                    if (!_active || _stopRequested)
                    {
                        return;
                    }
                    if (frame < 0)
                    {
                        frame = 0;
                    }
                    if (frame > _totalFrames)
                    {
                        frame = _totalFrames;
                    }
                    // Unity reports position 0 when playback starts; ignore duplicate zero
                    // positions until a non-zero seek or actual output moves playback away.
                    if (frame == 0 && Volatile.Read(ref _zeroSeekRedundant) != 0)
                    {
                        return;
                    }
                    // A fully buffered clip holds every frame in the ring: rewind the read cursor
                    // directly on the audio thread so loop/replay has no waiting gap. The in-flight
                    // counter keeps session resets and StopWorker from writing the ring concurrently.
                    if (frame == 0
                        && Interlocked.Read(ref _seekFrame) < 0
                        && Volatile.Read(ref _resetting) == 0
                        && Volatile.Read(ref _rewindState) == 0
                        && _eof
                        && _totalFloats > 0
                        && _totalFloats <= _capacityFloats
                        && Interlocked.Read(ref _writeFloats) == _totalFloats)
                    {
                        Volatile.Write(ref _readFloats, 0);
                        Interlocked.Exchange(ref _zeroSeekRedundant, 1);
                        return;
                    }
                    if (frame == 0)
                    {
                        Interlocked.Exchange(ref _zeroSeekRedundant, 1);
                    }
                    else
                    {
                        Interlocked.Exchange(ref _zeroSeekRedundant, 0);
                    }
                    // Record the latest seek even during a reset so the worker processes it after
                    // the slow decoder reopen instead of dropping the request.
                    Interlocked.Exchange(ref _seekFrame, frame);
                    SignalConsumerWake();
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }
            catch (Exception e)
            {
                Interlocked.CompareExchange(ref _lastError, "PCM seek failed: " + e.Message, null);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Stop();
            try
            {
                _wakeEvent.Dispose();
            }
            catch (Exception)
            {
            }
            try
            {
                _prefillEvent.Dispose();
            }
            catch (Exception)
            {
            }
            try
            {
                _rewindDoneEvent.Dispose();
            }
            catch (Exception)
            {
            }
        }

        // Stops the current worker and joins it with a bounded timeout. Returns false when the
        // previous worker is still alive so no second writer can be started.
        private bool StopWorker()
        {
            _active = false;
            _stopRequested = true;
            Interlocked.Exchange(ref _resetting, 1);
            SpinWait spin = new SpinWait();
            while (Volatile.Read(ref _inFlight) != 0 || Volatile.Read(ref _workerBusy) != 0)
            {
                if (spin.NextSpinWillYield)
                {
                    Thread.Yield();
                }
                else
                {
                    spin.SpinOnce();
                }
            }
            SignalAllWakes();
            Thread worker = _worker;
            bool joined = true;
            if (worker != null)
            {
                if (worker != Thread.CurrentThread)
                {
                    try
                    {
                        joined = worker.Join(JoinTimeoutMs);
                    }
                    catch (Exception)
                    {
                        joined = false;
                    }
                }
                else
                {
                    joined = false;
                }
                if (joined || !worker.IsAlive)
                {
                    _worker = null;
                    joined = true;
                }
            }
            Volatile.Write(ref _ring, null);
            Interlocked.Exchange(ref _rewindState, 0);
            SignalRewindDone();
            return joined;
        }

        private void WorkerMain()
        {
            AudioStreamReader reader = null;
            try
            {
                reader = AudioStreamReader.Open(_path);
                if (reader == null)
                {
                    SetError("Failed to open audio stream");
                    return;
                }
                if (reader.Channels != _channels || reader.SampleRate != _sampleRate)
                {
                    SetError("Audio stream format mismatch");
                    return;
                }
                if (reader.TotalFrames > 0 && reader.TotalFrames != _totalFrames)
                {
                    SetError("Audio stream length mismatch");
                    return;
                }
                int blockFloats = WorkerBlockFrames * _channels;
                if (blockFloats <= 0)
                {
                    blockFloats = _channels;
                }
                float[] workerBuffer = new float[blockFloats];
                while (!_stopRequested)
                {
                    if (Volatile.Read(ref _resetting) != 0)
                    {
                        if (_stopRequested)
                        {
                            break;
                        }
                        Thread.Yield();
                        continue;
                    }
                    if (Volatile.Read(ref _rewindState) == 1)
                    {
                        if (!HandleRewind(reader))
                        {
                            break;
                        }
                        continue;
                    }
                    long seekTarget = Interlocked.Read(ref _seekFrame);
                    if (seekTarget >= 0)
                    {
                        // Exclude the direct full-buffer rewind before taking the pending seek;
                        // a newer request replaces _seekFrame, fails this claim and is handled next.
                        Interlocked.Exchange(ref _resetting, 1);
                        if (Interlocked.CompareExchange(ref _seekFrame, -1L, seekTarget) != seekTarget)
                        {
                            Volatile.Write(ref _resetting, 0);
                            continue;
                        }
                        if (!HandleSeek(reader, seekTarget))
                        {
                            break;
                        }
                        continue;
                    }
                    if (_stopRequested)
                    {
                        break;
                    }
                    if (_eof)
                    {
                        WaitForWork(1000);
                        continue;
                    }
                    int toRead = 0;
                    Interlocked.Increment(ref _workerBusy);
                    try
                    {
                        if (_stopRequested || Volatile.Read(ref _resetting) != 0
                            || Volatile.Read(ref _rewindState) != 0
                            || Interlocked.Read(ref _seekFrame) >= 0)
                        {
                            continue;
                        }
                        long write = Volatile.Read(ref _writeFloats);
                        long remainingTotal = _totalFloats > 0 ? _totalFloats - write : long.MaxValue;
                        if (remainingTotal <= 0)
                        {
                            if (!EnterEof())
                            {
                                return;
                            }
                            continue;
                        }
                        long read = Volatile.Read(ref _readFloats);
                        long used = write - read;
                        if (used < 0)
                        {
                            used = 0;
                        }
                        long free = (long)_capacityFloats - used;
                        if (free > 0)
                        {
                            long limit = Math.Min((long)workerBuffer.Length, Math.Min(free, remainingTotal));
                            toRead = (int)limit;
                            toRead -= toRead % _channels;
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _workerBusy);
                    }
                    if (toRead <= 0)
                    {
                        WaitForWork(250);
                        continue;
                    }
                    int got = reader.Read(workerBuffer, 0, toRead);
                    if (_stopRequested)
                    {
                        break;
                    }
                    Interlocked.Increment(ref _workerBusy);
                    try
                    {
                        if (_stopRequested || Volatile.Read(ref _resetting) != 0
                            || Volatile.Read(ref _rewindState) != 0
                            || Interlocked.Read(ref _seekFrame) >= 0)
                        {
                            continue;
                        }
                        long write = Volatile.Read(ref _writeFloats);
                        long remainingTotal = _totalFloats > 0 ? _totalFloats - write : long.MaxValue;
                        if (remainingTotal <= 0)
                        {
                            if (!EnterEof())
                            {
                                return;
                            }
                            continue;
                        }
                        if (got <= 0)
                        {
                            if (Volatile.Read(ref _resetting) != 0 || Volatile.Read(ref _rewindState) != 0
                                || Interlocked.Read(ref _seekFrame) >= 0)
                            {
                                continue;
                            }
                            if (!EnterEof())
                            {
                                return;
                            }
                            continue;
                        }
                        got = (int)Math.Min(got, remainingTotal);
                        Publish(workerBuffer, got, write);
                        if (write + got >= _prefillFloats)
                        {
                            SignalPrefill();
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _workerBusy);
                    }
                }
            }
            catch (Exception e)
            {
                SetError(e.GetType().Name + ": " + e.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _rewindState, 0);
                SignalRewindDone();
                if (reader != null)
                {
                    try
                    {
                        reader.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                }
                SignalPrefill();
            }
        }

        // Handles a pending seek on the decoder thread. Fills are excluded while the ring counters
        // are reset and the reader is repositioned so the audio thread never reads a mixed buffer.
        private bool HandleSeek(AudioStreamReader reader, long frame)
        {
            Interlocked.Exchange(ref _resetting, 1);
            _seekToEnd = false;
            SpinWait spin = new SpinWait();
            while (Volatile.Read(ref _inFlight) != 0 || Volatile.Read(ref _workerBusy) != 0)
            {
                if (_stopRequested)
                {
                    Volatile.Write(ref _resetting, 0);
                    return false;
                }
                if (spin.NextSpinWillYield)
                {
                    Thread.Yield();
                }
                else
                {
                    spin.SpinOnce();
                }
            }
            if (_stopRequested)
            {
                Volatile.Write(ref _resetting, 0);
                return false;
            }
            // A fully buffered short stream already holds every frame: seek 0 only rewinds the
            // read cursor and keeps the buffered write cursor and EOF state.
            if (frame == 0 && _eof && _totalFloats > 0 && _totalFloats <= _capacityFloats
                && Volatile.Read(ref _writeFloats) == _totalFloats)
            {
                Volatile.Write(ref _readFloats, 0);
                Volatile.Write(ref _resetting, 0);
                return true;
            }
            Volatile.Write(ref _writeFloats, 0);
            Volatile.Write(ref _readFloats, 0);
            _eof = false;
            ResetPrefillSignal();
            try
            {
                reader.Seek(frame);
            }
            catch (Exception e)
            {
                SetError(e.GetType().Name + ": " + e.Message);
                Volatile.Write(ref _resetting, 0);
                return false;
            }
            _seekToEnd = frame >= _totalFrames;
            Volatile.Write(ref _resetting, 0);
            return true;
        }

        // Worker thread: resets the ring to frame 0 for Prewarm/Restart. Old prefill signals are
        // cleared before the rewind state returns to idle so waiters observe only the new prefill.
        private bool HandleRewind(AudioStreamReader reader)
        {
            Interlocked.Exchange(ref _resetting, 1);
            _seekToEnd = false;
            SpinWait spin = new SpinWait();
            while (Volatile.Read(ref _inFlight) != 0 || Volatile.Read(ref _workerBusy) != 0)
            {
                if (_stopRequested)
                {
                    Volatile.Write(ref _resetting, 0);
                    Interlocked.Exchange(ref _rewindState, 0);
                    SignalRewindDone();
                    return false;
                }
                if (spin.NextSpinWillYield)
                {
                    Thread.Yield();
                }
                else
                {
                    spin.SpinOnce();
                }
            }
            if (_stopRequested)
            {
                Volatile.Write(ref _resetting, 0);
                Interlocked.Exchange(ref _rewindState, 0);
                SignalRewindDone();
                return false;
            }
            bool fullBuffered = _eof && _totalFloats > 0 && _totalFloats <= _capacityFloats
                && Volatile.Read(ref _writeFloats) == _totalFloats;
            if (fullBuffered)
            {
                ResetPrefillSignal();
                Volatile.Write(ref _readFloats, 0);
                _hasOutput = false;
                // Rewind done: restore duplicate zero-seek suppression that an in-flight fill may
                // have cleared during the handshake.
                Interlocked.Exchange(ref _zeroSeekRedundant, 1);
                Volatile.Write(ref _resetting, 0);
                Interlocked.Exchange(ref _rewindState, 0);
                SignalPrefill();
                SignalRewindDone();
                return true;
            }
            Volatile.Write(ref _writeFloats, 0);
            Volatile.Write(ref _readFloats, 0);
            _eof = false;
            _hasOutput = false;
            ResetPrefillSignal();
            try
            {
                reader.Seek(0);
            }
            catch (Exception e)
            {
                SetError(e.GetType().Name + ": " + e.Message);
                Volatile.Write(ref _resetting, 0);
                Interlocked.Exchange(ref _rewindState, 0);
                SignalRewindDone();
                return false;
            }
            // Rewind done: restore duplicate zero-seek suppression that an in-flight fill may
            // have cleared during the handshake.
            Interlocked.Exchange(ref _zeroSeekRedundant, 1);
            Volatile.Write(ref _resetting, 0);
            Interlocked.Exchange(ref _rewindState, 0);
            SignalRewindDone();
            return true;
        }

        // Decoder thread: ends the current read pass. A stream that yields no sample since the
        // last start, reset or seek is a decode failure unless that seek targeted the stream end.
        private bool EnterEof()
        {
            if (Volatile.Read(ref _writeFloats) == 0)
            {
                if (!_seekToEnd)
                {
                    SetError("Audio stream produced no samples");
                    return false;
                }
                _seekToEnd = false;
            }
            _eof = true;
            SignalPrefill();
            return true;
        }

        private void Publish(float[] source, int count, long write)
        {
            float[] ring = Volatile.Read(ref _ring);
            if (ring == null || ring.Length == 0)
            {
                return;
            }
            int capacity = ring.Length;
            int start = (int)(write % capacity);
            int first = Math.Min(count, capacity - start);
            Array.Copy(source, 0, ring, start, first);
            if (count > first)
            {
                Array.Copy(source, first, ring, 0, count - first);
            }
            Volatile.Write(ref _writeFloats, write + count);
        }

        private void WaitForWork(int timeoutMs)
        {
            try
            {
                _wakeEvent.WaitOne(timeoutMs);
            }
            catch (Exception)
            {
            }
        }

        private void SignalConsumerWake()
        {
            try
            {
                _wakeEvent.Set();
            }
            catch (Exception)
            {
            }
        }

        private void SignalAllWakes()
        {
            try
            {
                _wakeEvent.Set();
            }
            catch (Exception)
            {
            }
            try
            {
                _prefillEvent.Set();
            }
            catch (Exception)
            {
            }
        }

        // Prefill signals carry the reset epoch so a waiter never accepts a signal from before
        // the latest seek/rewind reset.
        private void SignalPrefill()
        {
            lock (_prefillLock)
            {
                _prefillSignaled = 1;
                _prefillSignaledVersion = _prefillVersion;
                try
                {
                    _prefillEvent.Set();
                }
                catch (Exception)
                {
                }
            }
        }

        private void ResetPrefillSignal()
        {
            lock (_prefillLock)
            {
                _prefillVersion++;
                _prefillSignaled = 0;
                _prefillSignaledVersion = -1;
                try
                {
                    _prefillEvent.Reset();
                }
                catch (Exception)
                {
                }
            }
        }

        private void SignalRewindDone()
        {
            try
            {
                _rewindDoneEvent.Set();
            }
            catch (Exception)
            {
            }
        }

        private void SetError(string message)
        {
            Interlocked.CompareExchange(ref _lastError, message, null);
            SignalPrefill();
        }
    }
}
