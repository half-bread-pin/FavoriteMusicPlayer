using System;
using System.IO;

namespace FavoriteMusicPlayer
{
    // Metadata for an audio file opened for streaming playback.
    internal sealed class AudioStreamInfo
    {
        public string Path;
        public int Channels;
        public int SampleRate;
        public long TotalFrames;

        public float LengthSeconds
        {
            get { return SampleRate > 0 ? (float)((double)TotalFrames / SampleRate) : 0f; }
        }
    }

    // Forward-only streaming PCM reader producing interleaved floats in [-1, 1].
    internal abstract class AudioStreamReader : IDisposable
    {
        private const long MaxClipFrames = int.MaxValue - 64;

        public abstract int Channels { get; }
        public abstract int SampleRate { get; }
        public abstract long TotalFrames { get; }

        // Reads up to count interleaved float samples into buffer[offset..]. Returns the
        // number of float samples written (0 at end of stream). Throws on decode errors.
        // Tolerates count that is not a multiple of Channels.
        public abstract int Read(float[] buffer, int offset, int count);

        // Repositions to frame (per-channel sample index). Seek(0) works for every format.
        public abstract void Seek(long frame);

        public abstract void Dispose();

        protected static void ValidateReadArguments(float[] buffer, int offset, int count)
        {
            if (buffer == null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }
            if (offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }
            if (count < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
            if (offset > buffer.Length || count > buffer.Length - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }
        }

        // Opens a reader by file extension. Returns null when the extension is unsupported
        // or the file header is invalid or unreadable.
        internal static AudioStreamReader Open(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                {
                    return null;
                }
                string extension = Path.GetExtension(path);
                if (string.Equals(extension, ".wav", StringComparison.OrdinalIgnoreCase))
                {
                    return OpenWav(path);
                }
                if (string.Equals(extension, ".ogg", StringComparison.OrdinalIgnoreCase))
                {
                    return VorbisStreamReader.Create(path);
                }
                if (string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".mp2", StringComparison.OrdinalIgnoreCase))
                {
                    return MpegStreamReader.Create(path);
                }
                if (string.Equals(extension, ".aiff", StringComparison.OrdinalIgnoreCase))
                {
                    return OpenAiff(path);
                }
                if (string.Equals(extension, ".flac", StringComparison.OrdinalIgnoreCase))
                {
                    return FlacStreamReader.Create(path);
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Reads header and duration metadata without decoding audio samples.
        // Returns null on unsupported or invalid input.
        internal static AudioStreamInfo Probe(string path)
        {
            AudioStreamReader reader = null;
            try
            {
                reader = Open(path);
                if (reader == null)
                {
                    return null;
                }
                int channels = reader.Channels;
                int sampleRate = reader.SampleRate;
                long totalFrames = reader.TotalFrames;
                if (!AudioDecoder.IsValidFormat(channels, sampleRate)
                    || totalFrames <= 0
                    || totalFrames > MaxClipFrames)
                {
                    return null;
                }
                return new AudioStreamInfo
                {
                    Path = path,
                    Channels = channels,
                    SampleRate = sampleRate,
                    TotalFrames = totalFrames
                };
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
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
            }
        }

        private static AudioStreamReader OpenWav(string path)
        {
            FileStream stream = null;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!AudioDecoder.TryReadWavInfo(stream, out AudioDecoder.WavInfo info))
                {
                    stream.Dispose();
                    return null;
                }
                if (!AudioDecoder.IsValidFormat(info.Channels, info.SampleRate))
                {
                    stream.Dispose();
                    return null;
                }
                long totalFrames = info.TotalFrames;
                if (totalFrames <= 0 || info.Segments == null || info.Segments.Length == 0)
                {
                    stream.Dispose();
                    return null;
                }
                return new PcmStreamReader(stream, info.Format, info.Channels, info.SampleRate, info.Segments, totalFrames);
            }
            catch (Exception)
            {
                if (stream != null)
                {
                    stream.Dispose();
                }
                return null;
            }
        }

        private static AudioStreamReader OpenAiff(string path)
        {
            FileStream stream = null;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!AudioDecoder.TryReadAiffInfo(stream, out AudioDecoder.AiffInfo info))
                {
                    stream.Dispose();
                    return null;
                }
                if (!AudioDecoder.IsValidFormat(info.Channels, info.SampleRate))
                {
                    stream.Dispose();
                    return null;
                }
                int frameSize = info.Channels * AudioDecoder.BytesPerSample(info.Format);
                long framesAvailable = info.SoundAvailable / frameSize;
                long totalFrames = info.NumFrames > 0
                    ? Math.Min((long)info.NumFrames, framesAvailable)
                    : framesAvailable;
                if (totalFrames <= 0)
                {
                    stream.Dispose();
                    return null;
                }
                return new PcmStreamReader(stream, info.Format, info.Channels, info.SampleRate,
                    new[] { new AudioDecoder.WavDataSegment(info.SoundStart, totalFrames * frameSize) },
                    totalFrames);
            }
            catch (Exception)
            {
                if (stream != null)
                {
                    stream.Dispose();
                }
                return null;
            }
        }

        // Shared sequential reader for PCM formats whose header lists one or more data regions
        // (WAV, AIFF/AIFC). Reads sample data in order across all regions without per-read allocation.
        private sealed class PcmStreamReader : AudioStreamReader
        {
            private readonly FileStream _stream;
            private readonly AudioDecoder.SampleFormat _format;
            private readonly int _channels;
            private readonly int _sampleRate;
            private readonly int _bytesPerSample;
            private readonly int _frameSize;
            private readonly long _totalFrames;
            private readonly AudioDecoder.WavDataSegment[] _segments;
            private readonly long[] _segmentFirstFrames;
            private readonly byte[] _raw = new byte[8192];
            private int _segmentIndex;
            private long _remainingSamples;
            private bool _disposed;

            public PcmStreamReader(FileStream stream, AudioDecoder.SampleFormat format, int channels,
                int sampleRate, AudioDecoder.WavDataSegment[] segments, long totalFrames)
            {
                _stream = stream;
                _format = format;
                _channels = channels;
                _sampleRate = sampleRate;
                _bytesPerSample = AudioDecoder.BytesPerSample(format);
                _frameSize = channels * _bytesPerSample;
                _totalFrames = totalFrames;
                _segments = segments;
                _segmentFirstFrames = new long[segments.Length];
                long firstFrame = 0;
                for (int i = 0; i < segments.Length; i++)
                {
                    _segmentFirstFrames[i] = firstFrame;
                    firstFrame += segments[i].Length / _frameSize;
                }
                _remainingSamples = totalFrames * channels;
                if (segments.Length > 0)
                {
                    _stream.Position = segments[0].Start;
                }
            }

            public override int Channels => _channels;

            public override int SampleRate => _sampleRate;

            public override long TotalFrames => _totalFrames;

            public override int Read(float[] buffer, int offset, int count)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(PcmStreamReader));
                }
                ValidateReadArguments(buffer, offset, count);
                if (count == 0 || _remainingSamples <= 0)
                {
                    return 0;
                }
                int want = (int)Math.Min(count, _remainingSamples);
                int written = 0;
                int maxSamplesPerChunk = _raw.Length / _bytesPerSample;
                while (written < want && _segmentIndex < _segments.Length)
                {
                    AudioDecoder.WavDataSegment segment = _segments[_segmentIndex];
                    long segmentEnd = segment.Start + segment.Length;
                    if (_stream.Position >= segmentEnd)
                    {
                        _segmentIndex++;
                        if (_segmentIndex < _segments.Length)
                        {
                            _stream.Position = _segments[_segmentIndex].Start;
                        }
                        continue;
                    }
                    long availableBytes = segmentEnd - _stream.Position;
                    long availableSamples = availableBytes / _bytesPerSample;
                    int samplesThis = (int)Math.Min(Math.Min((long)(want - written), maxSamplesPerChunk), availableSamples);
                    if (samplesThis <= 0)
                    {
                        _segmentIndex++;
                        if (_segmentIndex < _segments.Length)
                        {
                            _stream.Position = _segments[_segmentIndex].Start;
                        }
                        continue;
                    }
                    int wantBytes = samplesThis * _bytesPerSample;
                    int got = AudioDecoder.ReadUpTo(_stream, _raw, 0, wantBytes);
                    int gotSamples = got / _bytesPerSample;
                    bool shortRead = got < wantBytes;
                    if (shortRead)
                    {
                        // A truncated final frame has no complete samples; drop it.
                        gotSamples -= gotSamples % _channels;
                    }
                    if (gotSamples > 0)
                    {
                        AudioDecoder.DecodeSamples(_raw, buffer, offset + written, gotSamples, _format);
                        written += gotSamples;
                        _remainingSamples -= gotSamples;
                    }
                    if (shortRead)
                    {
                        _remainingSamples = 0;
                        break;
                    }
                }
                if (written < want && _segmentIndex >= _segments.Length)
                {
                    _remainingSamples = 0;
                }
                return written;
            }

            public override void Seek(long frame)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(PcmStreamReader));
                }
                if (frame < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(frame));
                }
                if (frame > _totalFrames)
                {
                    frame = _totalFrames;
                }
                if (_segments.Length > 0)
                {
                    int low = 0;
                    int high = _segments.Length - 1;
                    while (low < high)
                    {
                        int mid = low + ((high - low + 1) >> 1);
                        if (_segmentFirstFrames[mid] <= frame)
                        {
                            low = mid;
                        }
                        else
                        {
                            high = mid - 1;
                        }
                    }
                    _segmentIndex = low;
                    long localFrame = frame - _segmentFirstFrames[low];
                    _stream.Position = _segments[low].Start + localFrame * _frameSize;
                }
                _remainingSamples = (_totalFrames - frame) * _channels;
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _stream.Dispose();
            }
        }

        private sealed class VorbisStreamReader : AudioStreamReader
        {
            private readonly string _path;
            private NVorbis.VorbisReader _reader;
            private readonly int _channels;
            private readonly int _sampleRate;
            private readonly long _totalFrames;
            private readonly float[] _frame;
            private readonly float[] _pending;
            private readonly float[] _discard;
            private long _remainingFloats;
            private int _pendingIndex;
            private int _pendingCount;
            private bool _disposed;

            private VorbisStreamReader(string path, NVorbis.VorbisReader reader, int channels, int sampleRate, long totalFrames)
            {
                _path = path;
                _reader = reader;
                _channels = channels;
                _sampleRate = sampleRate;
                _totalFrames = totalFrames;
                _frame = new float[channels];
                _pending = new float[channels];
                // Discard buffer holds a whole number of frames for sample-accurate skipping.
                _discard = new float[channels * Math.Max(1, 8192 / channels)];
                _remainingFloats = totalFrames * channels;
            }

            internal static AudioStreamReader Create(string path)
            {
                NVorbis.VorbisReader reader = null;
                try
                {
                    reader = new NVorbis.VorbisReader(path);
                    int channels = reader.Channels;
                    int sampleRate = reader.SampleRate;
                    long totalFrames = reader.TotalSamples;
                    if (!AudioDecoder.IsValidFormat(channels, sampleRate) || totalFrames <= 0)
                    {
                        reader.Dispose();
                        return null;
                    }
                    return new VorbisStreamReader(path, reader, channels, sampleRate, totalFrames);
                }
                catch (Exception)
                {
                    if (reader != null)
                    {
                        reader.Dispose();
                    }
                    return null;
                }
            }

            public override int Channels => _channels;

            public override int SampleRate => _sampleRate;

            public override long TotalFrames => _totalFrames;

            public override int Read(float[] buffer, int offset, int count)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(VorbisStreamReader));
                }
                ValidateReadArguments(buffer, offset, count);
                if (count == 0 || _remainingFloats <= 0)
                {
                    return 0;
                }
                if (count > _remainingFloats)
                {
                    count = (int)_remainingFloats;
                }

                int written = 0;
                if (_pendingCount > 0)
                {
                    int take = Math.Min(count, _pendingCount);
                    Array.Copy(_pending, _pendingIndex, buffer, offset, take);
                    _pendingIndex += take;
                    _pendingCount -= take;
                    written += take;
                    if (written >= count)
                    {
                        _remainingFloats -= written;
                        return written;
                    }
                }

                int remaining = count - written;
                int aligned = remaining - remaining % _channels;
                if (aligned > 0)
                {
                    int got = _reader.ReadSamples(buffer, offset + written, aligned);
                    written += got;
                    if (got < aligned)
                    {
                        _remainingFloats -= written;
                        return written;
                    }
                    remaining = count - written;
                }

                if (remaining > 0)
                {
                    int got = _reader.ReadSamples(_frame, 0, _channels);
                    if (got > 0)
                    {
                        int take = Math.Min(remaining, got);
                        Array.Copy(_frame, 0, buffer, offset + written, take);
                        written += take;
                        if (got > take)
                        {
                            Array.Copy(_frame, take, _pending, 0, got - take);
                            _pendingIndex = 0;
                            _pendingCount = got - take;
                        }
                    }
                }
                _remainingFloats -= written;
                return written;
            }

            public override void Seek(long frame)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(VorbisStreamReader));
                }
                if (frame < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(frame));
                }
                if (frame > _totalFrames)
                {
                    frame = _totalFrames;
                }
                _pendingIndex = 0;
                _pendingCount = 0;
                // NVorbis SeekTo can misposition on mid-file and page-boundary seeks; reopen
                // the file and discard decoded samples up to the target frame instead.
                _reader.Dispose();
                _reader = new NVorbis.VorbisReader(_path);
                long remaining = frame * _channels;
                while (remaining > 0)
                {
                    int want = (int)Math.Min(remaining, _discard.Length);
                    int got = _reader.ReadSamples(_discard, 0, want);
                    if (got <= 0)
                    {
                        break;
                    }
                    remaining -= got;
                }
                _remainingFloats = (_totalFrames - frame) * _channels;
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _reader.Dispose();
            }
        }

        private sealed class MpegStreamReader : AudioStreamReader
        {
            private readonly NLayer.MpegFile _file;
            private readonly int _channels;
            private readonly int _sampleRate;
            private readonly long _totalFrames;
            private bool _disposed;

            private MpegStreamReader(NLayer.MpegFile file, int channels, int sampleRate, long totalFrames)
            {
                _file = file;
                _channels = channels;
                _sampleRate = sampleRate;
                _totalFrames = totalFrames;
            }

            internal static AudioStreamReader Create(string path)
            {
                NLayer.MpegFile file = null;
                try
                {
                    file = new NLayer.MpegFile(path);
                    int channels = file.Channels;
                    int sampleRate = file.SampleRate;
                    long lengthBytes = file.Length;
                    if (!AudioDecoder.IsValidFormat(channels, sampleRate) || lengthBytes <= 0)
                    {
                        file.Dispose();
                        return null;
                    }
                    long totalFrames = lengthBytes / sizeof(float) / channels;
                    if (totalFrames <= 0)
                    {
                        file.Dispose();
                        return null;
                    }
                    return new MpegStreamReader(file, channels, sampleRate, totalFrames);
                }
                catch (Exception)
                {
                    if (file != null)
                    {
                        file.Dispose();
                    }
                    return null;
                }
            }

            public override int Channels => _channels;

            public override int SampleRate => _sampleRate;

            public override long TotalFrames => _totalFrames;

            public override int Read(float[] buffer, int offset, int count)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(MpegStreamReader));
                }
                ValidateReadArguments(buffer, offset, count);
                if (count == 0)
                {
                    return 0;
                }
                return _file.ReadSamples(buffer, offset, count);
            }

            public override void Seek(long frame)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(MpegStreamReader));
                }
                if (frame < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(frame));
                }
                if (frame > _totalFrames)
                {
                    frame = _totalFrames;
                }
                _file.Position = frame * _channels * sizeof(float);
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _file.Dispose();
            }
        }

        private sealed class FlacStreamReader : AudioStreamReader
        {
            private const int MaxSamplesPerChunk = 8192;

            private FileStream _stream;
            private PureFlac.FlacStreamDecoder _decoder;
            private readonly int _channels;
            private readonly int _sampleRate;
            private readonly long _totalFrames;
            private readonly int _bitsPerSample;
            private readonly int _bytesPerSample;
            private readonly byte[] _raw;
            private readonly float[] _discard = new float[4096];
            private long _remainingFloats;
            private int _carry;
            private bool _eof;
            private bool _endChecked;
            private Exception _endFailure;
            private bool _disposed;

            private FlacStreamReader(FileStream stream, PureFlac.FlacStreamDecoder decoder,
                int channels, int sampleRate, long totalFrames)
            {
                _stream = stream;
                _decoder = decoder;
                _channels = channels;
                _sampleRate = sampleRate;
                _totalFrames = totalFrames;
                _bitsPerSample = decoder.BitsPerSample;
                _bytesPerSample = decoder.BytesPerSample;
                _raw = new byte[MaxSamplesPerChunk * _bytesPerSample + _bytesPerSample];
                _remainingFloats = totalFrames * channels;
            }

            internal static AudioStreamReader Create(string path)
            {
                FileStream stream = null;
                PureFlac.FlacStreamDecoder decoder = null;
                try
                {
                    stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    decoder = new PureFlac.FlacStreamDecoder(stream, leaveOpen: true);
                    int channels = decoder.Channels;
                    int sampleRate = decoder.SampleRate;
                    long totalFrames = decoder.StreamInfo.TotalSamples;
                    if (!AudioDecoder.IsValidFormat(channels, sampleRate) || totalFrames <= 0)
                    {
                        decoder.Dispose();
                        stream.Dispose();
                        return null;
                    }
                    return new FlacStreamReader(stream, decoder, channels, sampleRate, totalFrames);
                }
                catch (Exception)
                {
                    if (decoder != null)
                    {
                        decoder.Dispose();
                    }
                    if (stream != null)
                    {
                        stream.Dispose();
                    }
                    return null;
                }
            }

            public override int Channels => _channels;

            public override int SampleRate => _sampleRate;

            public override long TotalFrames => _totalFrames;

            public override int Read(float[] buffer, int offset, int count)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(FlacStreamReader));
                }
                ValidateReadArguments(buffer, offset, count);
                if (count == 0 || _eof)
                {
                    return 0;
                }
                if (_remainingFloats <= 0)
                {
                    ValidateDecoderEnd();
                    return 0;
                }
                if (count > _remainingFloats)
                {
                    count = (int)_remainingFloats;
                }
                int written = 0;
                while (written < count)
                {
                    int wantSamples = Math.Min(count - written, MaxSamplesPerChunk);
                    int wantBytes = wantSamples * _bytesPerSample;
                    int got = _decoder.Read(_raw, _carry, wantBytes);
                    if (got <= 0)
                    {
                        _eof = true;
                        break;
                    }
                    int total = _carry + got;
                    int complete = total / _bytesPerSample;
                    if (complete > count - written)
                    {
                        complete = count - written;
                    }
                    if (complete > 0)
                    {
                        AudioDecoder.DecodeFlacSamples(_raw, 0, complete, buffer, offset + written,
                            _bitsPerSample, _bytesPerSample);
                        written += complete;
                    }
                    int leftover = total - complete * _bytesPerSample;
                    for (int i = 0; i < leftover; i++)
                    {
                        _raw[i] = _raw[complete * _bytesPerSample + i];
                    }
                    _carry = leftover;
                }
                _remainingFloats -= written;
                if (_remainingFloats <= 0)
                {
                    // Validate before returning the final samples because callers may stop reading
                    // once the declared total has been delivered.
                    ValidateDecoderEnd();
                }
                return written;
            }

            public override void Seek(long frame)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(FlacStreamReader));
                }
                if (frame < 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(frame));
                }
                if (frame > _totalFrames)
                {
                    frame = _totalFrames;
                }
                ResetDecoder();
                _remainingFloats = _totalFrames * _channels;
                long remaining = frame * _channels;
                while (remaining > 0)
                {
                    int want = (int)Math.Min(remaining, _discard.Length);
                    int got = Read(_discard, 0, want);
                    if (got <= 0)
                    {
                        break;
                    }
                    remaining -= got;
                }
                _remainingFloats = (_totalFrames - frame) * _channels;
            }

            private void ResetDecoder()
            {
                _decoder.Dispose();
                _stream.Position = 0;
                _carry = 0;
                _eof = false;
                _endChecked = false;
                _endFailure = null;
                _decoder = new PureFlac.FlacStreamDecoder(_stream, leaveOpen: true);
            }

            // Runs the decoder's end-of-stream checks (total sample count and MD5) once after all
            // declared samples have been returned; extra decoded data means STREAMINFO disagrees
            // with the stream and is reported as corruption instead of a clean end of stream.
            private void ValidateDecoderEnd()
            {
                if (_endChecked)
                {
                    if (_endFailure != null)
                    {
                        throw _endFailure;
                    }
                    return;
                }
                _endChecked = true;
                try
                {
                    while (true)
                    {
                        int got = _decoder.Read(_raw, 0, _raw.Length);
                        if (got <= 0)
                        {
                            break;
                        }
                        throw new PureFlac.FlacDecodeException(PureFlac.FlacDecodeErrorKind.SampleCountMismatch,
                            "Decoded FLAC samples exceed the STREAMINFO total sample count.");
                    }
                }
                catch (Exception e)
                {
                    _endFailure = e;
                    throw;
                }
                _eof = true;
            }

            public override void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                try
                {
                    _decoder.Dispose();
                }
                finally
                {
                    _stream.Dispose();
                }
            }
        }
    }
}
