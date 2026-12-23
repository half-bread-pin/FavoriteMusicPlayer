using System;
using System.IO;
using System.Text;

namespace FavoriteMusicPlayer
{
    // Interleaved floating-point PCM decoded from an audio file.
    internal sealed class DecodedAudio
    {
        public float[] Samples;
        public int Channels;
        public int SampleRate;
        public int SamplesPerChannel => Channels > 0 ? Samples.Length / Channels : 0;
    }

    // Managed audio decoder: WAV and AIFF/AIFC PCM are parsed by the built-in parsers,
    // Ogg Vorbis is decoded by NVorbis and MPEG audio (MP3/MP2) by NLayer.
    internal static class AudioDecoder
    {
        // Upper bound for decoded output: 1 hour of 48 kHz stereo interleaved samples (~1.38 GB).
        private const long MaxDecodedSamples = 3600L * 48000L * 2L;
        // Decoded PCM byte budget matching the sample cap.
        private const long MaxDecodedBytes = MaxDecodedSamples * 4L;
        private const int MinInitialCapacity = 4096;
        // Lowest-bitrate compressed audio still decodes to well below this many floats per input byte.
        private const long MaxDecodedFloatsPerInputByte = 64L;

        private enum SampleFormat
        {
            Pcm8Unsigned,
            Pcm8Signed,
            Pcm16LittleEndian,
            Pcm16BigEndian,
            Pcm24LittleEndian,
            Pcm24BigEndian,
            Pcm32LittleEndian,
            Pcm32BigEndian,
            Float32LittleEndian,
            Float32BigEndian,
            Float64LittleEndian,
            Float64BigEndian
        }

        // Decodes an audio file to interleaved float PCM in [-1, 1]; returns null when the
        // extension is unsupported or the file cannot be decoded.
        internal static DecodedAudio Decode(string path)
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
                    return DecodeWav(path);
                }
                if (string.Equals(extension, ".ogg", StringComparison.OrdinalIgnoreCase))
                {
                    return DecodeVorbis(path);
                }
                if (string.Equals(extension, ".mp3", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".mp2", StringComparison.OrdinalIgnoreCase))
                {
                    return DecodeMpeg(path);
                }
                if (string.Equals(extension, ".aiff", StringComparison.OrdinalIgnoreCase))
                {
                    return DecodeAiff(path);
                }
                return null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static DecodedAudio DecodeVorbis(string path)
        {
            using (var reader = new NVorbis.VorbisReader(path))
            {
                int channels = reader.Channels;
                int sampleRate = reader.SampleRate;
                if (!IsValidFormat(channels, sampleRate))
                {
                    return null;
                }
                long predicted = 0;
                long totalSamples = reader.TotalSamples;
                if (totalSamples > 0)
                {
                    if (totalSamples > MaxDecodedSamples / channels)
                    {
                        return null;
                    }
                    predicted = totalSamples * channels;
                    if (!IsWithinBudget(predicted))
                    {
                        return null;
                    }
                }
                long maxSamples = AlignDown(MaxDecodedSamples, channels);
                var output = new FloatBuffer(PreallocationHint(predicted, path), maxSamples);
                ReadSamples(reader.ReadSamples, output, channels);
                return BuildDecoded(output, channels, sampleRate);
            }
        }

        private static DecodedAudio DecodeMpeg(string path)
        {
            using (var file = new NLayer.MpegFile(path))
            {
                int channels = file.Channels;
                int sampleRate = file.SampleRate;
                if (!IsValidFormat(channels, sampleRate))
                {
                    return null;
                }
                long predicted = 0;
                long maxSamples = AlignDown(MaxDecodedSamples, channels);
                long lengthBytes = file.Length;
                if (lengthBytes > 0)
                {
                    long totalSamples = lengthBytes / sizeof(float);
                    if (!IsWithinBudget(totalSamples) || totalSamples > maxSamples)
                    {
                        return null;
                    }
                    predicted = totalSamples;
                }
                var output = new FloatBuffer(PreallocationHint(predicted, path), maxSamples);
                ReadSamples(file.ReadSamples, output, channels);
                return BuildDecoded(output, channels, sampleRate);
            }
        }

        private delegate int SampleReader(float[] buffer, int index, int count);

        // Readers work in whole interleaved frames (NVorbis rounds the requested count down to a
        // multiple of channels), so requests and the capacity cap are aligned to channel frames.
        private static void ReadSamples(SampleReader read, FloatBuffer output, int channels)
        {
            const int ReadChunk = 8192;
            int chunkSamples = (int)Math.Max(channels, AlignDown(ReadChunk, channels));
            float[] chunk = new float[chunkSamples];
            while (true)
            {
                int room = output.GetRoom(chunkSamples);
                room -= room % channels;
                if (room <= 0)
                {
                    // Reaching the cap is only valid at end of stream. Probe one whole frame so a
                    // multi-channel stream is not mistaken for EOF when a smaller request rounds to 0.
                    if (read(chunk, 0, channels) > 0)
                    {
                        throw new InvalidDataException("Decoded audio exceeds the maximum supported length.");
                    }
                    break;
                }
                int count = read(chunk, 0, room);
                if (count <= 0)
                {
                    break;
                }
                if (count > room)
                {
                    throw new InvalidDataException("Decoded audio exceeds the maximum supported length.");
                }
                output.EnsureRoom(count);
                Array.Copy(chunk, 0, output.Data, output.Count, count);
                output.Advance(count);
            }
        }

        private static DecodedAudio DecodeWav(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] header = new byte[12];
                if (!ReadExact(stream, header, 0, header.Length)
                    || !IsFourCC(header, 0, "RIFF")
                    || !IsFourCC(header, 8, "WAVE"))
                {
                    return null;
                }

                bool haveFormat = false;
                SampleFormat format = SampleFormat.Pcm8Unsigned;
                int channels = 0;
                int sampleRate = 0;
                FloatBuffer output = null;
                byte[] chunkHeader = new byte[8];
                long position = 12;

                while (position + 8 <= stream.Length)
                {
                    stream.Position = position;
                    if (!ReadExact(stream, chunkHeader, 0, chunkHeader.Length))
                    {
                        break;
                    }
                    uint chunkSize = ReadUInt32LE(chunkHeader, 4);
                    long dataStart = position + 8;
                    long remaining = stream.Length - dataStart;

                    if (IsFourCC(chunkHeader, 0, "fmt "))
                    {
                        if (chunkSize < 16 || chunkSize > 65536 || (long)chunkSize > remaining)
                        {
                            return null;
                        }
                        byte[] fmt = new byte[chunkSize];
                        if (!ReadExact(stream, fmt, 0, fmt.Length)
                            || !TryParseWavFormat(fmt, out format, out channels, out sampleRate))
                        {
                            return null;
                        }
                        haveFormat = true;
                    }
                    else if (IsFourCC(chunkHeader, 0, "data"))
                    {
                        if (!haveFormat)
                        {
                            return null;
                        }
                        bool toEnd = chunkSize == uint.MaxValue;
                        if (chunkSize == 0 && remaining >= 8 && !LooksLikeChunkChain(stream, dataStart))
                        {
                            // A zero size normally means an empty chunk; some streaming writers use
                            // it as a placeholder for PCM that continues to the end of the file.
                            toEnd = true;
                        }
                        long dataBytes = toEnd ? remaining : Math.Min((long)chunkSize, remaining);
                        if (dataBytes > 0)
                        {
                            int bytesPerSample = BytesPerSample(format);
                            int frameSize = channels * bytesPerSample;
                            long maxSamples = AlignDown(MaxDecodedSamples, channels);
                            long frameCount = dataBytes / frameSize;
                            if (frameCount > maxSamples / channels)
                            {
                                return null;
                            }
                            if (frameCount > 0)
                            {
                                long sampleCount = frameCount * channels;
                                if (!IsWithinBudget(sampleCount))
                                {
                                    return null;
                                }
                                if (output == null)
                                {
                                    output = new FloatBuffer(sampleCount, maxSamples);
                                }
                                stream.Position = dataStart;
                                DecodeStreamSamples(stream, output, format, frameSize, frameCount * frameSize);
                            }
                        }
                        if (toEnd)
                        {
                            break;
                        }
                    }

                    long next = dataStart + (long)chunkSize + (chunkSize & 1u);
                    if (next <= position || next > stream.Length)
                    {
                        break;
                    }
                    position = next;
                }

                if (!haveFormat || output == null)
                {
                    return null;
                }
                return BuildDecoded(output, channels, sampleRate);
            }
        }

        private static bool TryParseWavFormat(byte[] fmt, out SampleFormat format, out int channels, out int sampleRate)
        {
            format = SampleFormat.Pcm8Unsigned;
            channels = 0;
            sampleRate = 0;

            ushort tag = ReadUInt16LE(fmt, 0);
            int channelCount = ReadUInt16LE(fmt, 2);
            uint rate = ReadUInt32LE(fmt, 4);
            int bitsPerSample = ReadUInt16LE(fmt, 14);
            if (tag == 0xFFFE)
            {
                // WAVE_FORMAT_EXTENSIBLE carries the effective format tag in the subformat GUID.
                if (fmt.Length < 40)
                {
                    return false;
                }
                tag = ReadUInt16LE(fmt, 24);
            }
            if (channelCount < 1 || channelCount > 64 || rate < 1 || rate > 1_000_000)
            {
                return false;
            }
            if (bitsPerSample <= 0 || bitsPerSample > 64 || bitsPerSample % 8 != 0)
            {
                return false;
            }

            switch (tag)
            {
                case 1:
                    switch (bitsPerSample)
                    {
                        case 8: format = SampleFormat.Pcm8Unsigned; break;
                        case 16: format = SampleFormat.Pcm16LittleEndian; break;
                        case 24: format = SampleFormat.Pcm24LittleEndian; break;
                        case 32: format = SampleFormat.Pcm32LittleEndian; break;
                        default: return false;
                    }
                    break;
                case 3:
                    switch (bitsPerSample)
                    {
                        case 32: format = SampleFormat.Float32LittleEndian; break;
                        case 64: format = SampleFormat.Float64LittleEndian; break;
                        default: return false;
                    }
                    break;
                default:
                    return false;
            }

            channels = channelCount;
            sampleRate = (int)rate;
            return true;
        }

        private static DecodedAudio DecodeAiff(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] header = new byte[12];
                if (!ReadExact(stream, header, 0, header.Length) || !IsFourCC(header, 0, "FORM"))
                {
                    return null;
                }
                bool compressed;
                if (IsFourCC(header, 8, "AIFF"))
                {
                    compressed = false;
                }
                else if (IsFourCC(header, 8, "AIFC"))
                {
                    compressed = true;
                }
                else
                {
                    return null;
                }

                bool haveComm = false;
                int channels = 0;
                uint numFrames = 0;
                int sampleBits = 0;
                int sampleRate = 0;
                string compression = null;
                long soundStart = -1;
                long soundAvailable = 0;
                byte[] chunkHeader = new byte[8];
                long position = 12;

                while (position + 8 <= stream.Length)
                {
                    stream.Position = position;
                    if (!ReadExact(stream, chunkHeader, 0, chunkHeader.Length))
                    {
                        break;
                    }
                    uint chunkSize = ReadUInt32BE(chunkHeader, 4);
                    long dataStart = position + 8;
                    long remaining = stream.Length - dataStart;

                    if (IsFourCC(chunkHeader, 0, "COMM"))
                    {
                        if (chunkSize < 18 || chunkSize > 65536 || (long)chunkSize > remaining)
                        {
                            return null;
                        }
                        if (compressed && chunkSize < 22)
                        {
                            return null;
                        }
                        byte[] comm = new byte[chunkSize];
                        if (!ReadExact(stream, comm, 0, comm.Length))
                        {
                            return null;
                        }
                        channels = (short)ReadUInt16BE(comm, 0);
                        numFrames = ReadUInt32BE(comm, 2);
                        sampleBits = (short)ReadUInt16BE(comm, 6);
                        double rate = ReadExtended80(comm, 8);
                        if (double.IsNaN(rate) || double.IsInfinity(rate) || rate < 1.0 || rate > 1_000_000.0)
                        {
                            return null;
                        }
                        sampleRate = (int)Math.Round(rate);
                        compression = compressed ? Encoding.ASCII.GetString(comm, 18, 4) : null;
                        haveComm = true;
                    }
                    else if (IsFourCC(chunkHeader, 0, "SSND"))
                    {
                        if (soundStart < 0 && chunkSize >= 8)
                        {
                            long usable = Math.Min((long)chunkSize, remaining);
                            if (usable < 8)
                            {
                                return null;
                            }
                            byte[] ssndHeader = new byte[8];
                            if (!ReadExact(stream, ssndHeader, 0, ssndHeader.Length))
                            {
                                return null;
                            }
                            uint offset = ReadUInt32BE(ssndHeader, 0);
                            if ((long)offset > usable - 8)
                            {
                                return null;
                            }
                            soundStart = dataStart + 8 + offset;
                            soundAvailable = usable - 8 - offset;
                        }
                    }

                    long next = dataStart + (long)chunkSize + (chunkSize & 1u);
                    if (next <= position || next > stream.Length)
                    {
                        break;
                    }
                    position = next;
                }

                if (!haveComm || soundStart < 0 || soundAvailable <= 0)
                {
                    return null;
                }
                if (!TryMapAiffFormat(compressed, compression, sampleBits, out SampleFormat format))
                {
                    return null;
                }
                if (!IsValidFormat(channels, sampleRate))
                {
                    return null;
                }

                int bytesPerSample = BytesPerSample(format);
                int frameSize = channels * bytesPerSample;
                long maxSamples = AlignDown(MaxDecodedSamples, channels);
                long framesAvailable = soundAvailable / frameSize;
                long frameCount = numFrames > 0 ? Math.Min(numFrames, framesAvailable) : framesAvailable;
                if (frameCount <= 0 || frameCount > maxSamples / channels)
                {
                    return null;
                }
                long estimatedSamples = frameCount * channels;
                if (!IsWithinBudget(estimatedSamples))
                {
                    return null;
                }
                var output = new FloatBuffer(estimatedSamples, maxSamples);
                stream.Position = soundStart;
                DecodeStreamSamples(stream, output, format, frameSize, frameCount * frameSize);
                return BuildDecoded(output, channels, sampleRate);
            }
        }

        private static bool TryMapAiffFormat(bool compressed, string compression, int sampleBits, out SampleFormat format)
        {
            format = SampleFormat.Pcm8Signed;
            if (!compressed)
            {
                return TryMapAiffPcm(sampleBits, false, out format);
            }
            switch (compression)
            {
                case "NONE":
                case "twos":
                    return TryMapAiffPcm(sampleBits, false, out format);
                case "sowt":
                    return TryMapAiffPcm(sampleBits, true, out format);
                case "raw ":
                    if (sampleBits != 8)
                    {
                        return false;
                    }
                    format = SampleFormat.Pcm8Unsigned;
                    return true;
                case "fl32":
                case "FL32":
                    if (sampleBits != 32)
                    {
                        return false;
                    }
                    format = SampleFormat.Float32BigEndian;
                    return true;
                case "fl64":
                case "FL64":
                    if (sampleBits != 64)
                    {
                        return false;
                    }
                    format = SampleFormat.Float64BigEndian;
                    return true;
                default:
                    return false;
            }
        }

        private static bool TryMapAiffPcm(int sampleBits, bool littleEndian, out SampleFormat format)
        {
            switch (sampleBits)
            {
                case 8:
                    format = SampleFormat.Pcm8Signed;
                    return true;
                case 16:
                    format = littleEndian ? SampleFormat.Pcm16LittleEndian : SampleFormat.Pcm16BigEndian;
                    return true;
                case 24:
                    format = littleEndian ? SampleFormat.Pcm24LittleEndian : SampleFormat.Pcm24BigEndian;
                    return true;
                case 32:
                    format = littleEndian ? SampleFormat.Pcm32LittleEndian : SampleFormat.Pcm32BigEndian;
                    return true;
                default:
                    format = SampleFormat.Pcm8Signed;
                    return false;
            }
        }

        private static void DecodeStreamSamples(Stream stream, FloatBuffer output, SampleFormat format, int frameSize, long bytesToRead)
        {
            int bytesPerSample = BytesPerSample(format);
            int framesPerChunk = Math.Max(1, 65536 / frameSize);
            byte[] raw = new byte[framesPerChunk * frameSize];
            long remaining = bytesToRead;

            while (remaining >= frameSize)
            {
                int want = (int)Math.Min(remaining, raw.Length);
                want -= want % frameSize;
                if (want <= 0)
                {
                    break;
                }
                int got = ReadUpTo(stream, raw, 0, want);
                got -= got % frameSize;
                if (got <= 0)
                {
                    break;
                }
                int sampleCount = got / bytesPerSample;
                output.EnsureRoom(sampleCount);
                DecodeSamples(raw, output.Data, output.Count, sampleCount, format);
                output.Advance(sampleCount);
                remaining -= got;
                if (got < want)
                {
                    break;
                }
            }
        }

        private static void DecodeSamples(byte[] source, float[] dest, int destOffset, int sampleCount, SampleFormat format)
        {
            const float Scale8 = 1f / 128f;
            const float Scale16 = 1f / 32768f;
            const float Scale24 = 1f / 8388608f;
            const float Scale32 = 1f / 2147483648f;

            switch (format)
            {
                case SampleFormat.Pcm8Unsigned:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        dest[destOffset + i] = (source[i] - 128) * Scale8;
                    }
                    break;

                case SampleFormat.Pcm8Signed:
                    for (int i = 0; i < sampleCount; i++)
                    {
                        dest[destOffset + i] = (sbyte)source[i] * Scale8;
                    }
                    break;

                case SampleFormat.Pcm16LittleEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 2)
                    {
                        short v = (short)(source[s] | (source[s + 1] << 8));
                        dest[destOffset + i] = v * Scale16;
                    }
                    break;

                case SampleFormat.Pcm16BigEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 2)
                    {
                        short v = (short)((source[s] << 8) | source[s + 1]);
                        dest[destOffset + i] = v * Scale16;
                    }
                    break;

                case SampleFormat.Pcm24LittleEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 3)
                    {
                        int v = source[s] | (source[s + 1] << 8) | (source[s + 2] << 16);
                        v = (v << 8) >> 8;
                        dest[destOffset + i] = v * Scale24;
                    }
                    break;

                case SampleFormat.Pcm24BigEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 3)
                    {
                        int v = (source[s] << 16) | (source[s + 1] << 8) | source[s + 2];
                        v = (v << 8) >> 8;
                        dest[destOffset + i] = v * Scale24;
                    }
                    break;

                case SampleFormat.Pcm32LittleEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 4)
                    {
                        int v = source[s] | (source[s + 1] << 8) | (source[s + 2] << 16) | (source[s + 3] << 24);
                        dest[destOffset + i] = v * Scale32;
                    }
                    break;

                case SampleFormat.Pcm32BigEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 4)
                    {
                        int v = (source[s] << 24) | (source[s + 1] << 16) | (source[s + 2] << 8) | source[s + 3];
                        dest[destOffset + i] = v * Scale32;
                    }
                    break;

                case SampleFormat.Float32LittleEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 4)
                    {
                        int bits = source[s] | (source[s + 1] << 8) | (source[s + 2] << 16) | (source[s + 3] << 24);
                        dest[destOffset + i] = ClampSample(BitConverter.Int32BitsToSingle(bits));
                    }
                    break;

                case SampleFormat.Float32BigEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 4)
                    {
                        int bits = (source[s] << 24) | (source[s + 1] << 16) | (source[s + 2] << 8) | source[s + 3];
                        dest[destOffset + i] = ClampSample(BitConverter.Int32BitsToSingle(bits));
                    }
                    break;

                case SampleFormat.Float64LittleEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 8)
                    {
                        long bits = (long)source[s]
                            | ((long)source[s + 1] << 8)
                            | ((long)source[s + 2] << 16)
                            | ((long)source[s + 3] << 24)
                            | ((long)source[s + 4] << 32)
                            | ((long)source[s + 5] << 40)
                            | ((long)source[s + 6] << 48)
                            | ((long)source[s + 7] << 56);
                        dest[destOffset + i] = ClampSample((float)BitConverter.Int64BitsToDouble(bits));
                    }
                    break;

                case SampleFormat.Float64BigEndian:
                    for (int i = 0, s = 0; i < sampleCount; i++, s += 8)
                    {
                        long bits = ((long)source[s] << 56)
                            | ((long)source[s + 1] << 48)
                            | ((long)source[s + 2] << 40)
                            | ((long)source[s + 3] << 32)
                            | ((long)source[s + 4] << 24)
                            | ((long)source[s + 5] << 16)
                            | ((long)source[s + 6] << 8)
                            | (long)source[s + 7];
                        dest[destOffset + i] = ClampSample((float)BitConverter.Int64BitsToDouble(bits));
                    }
                    break;
            }
        }

        private static float ClampSample(float value)
        {
            if (float.IsNaN(value))
            {
                return 0f;
            }
            if (value > 1f)
            {
                return 1f;
            }
            if (value < -1f)
            {
                return -1f;
            }
            return value;
        }

        private static int BytesPerSample(SampleFormat format)
        {
            switch (format)
            {
                case SampleFormat.Pcm8Unsigned:
                case SampleFormat.Pcm8Signed:
                    return 1;
                case SampleFormat.Pcm16LittleEndian:
                case SampleFormat.Pcm16BigEndian:
                    return 2;
                case SampleFormat.Pcm24LittleEndian:
                case SampleFormat.Pcm24BigEndian:
                    return 3;
                case SampleFormat.Pcm32LittleEndian:
                case SampleFormat.Pcm32BigEndian:
                case SampleFormat.Float32LittleEndian:
                case SampleFormat.Float32BigEndian:
                    return 4;
                case SampleFormat.Float64LittleEndian:
                case SampleFormat.Float64BigEndian:
                    return 8;
                default:
                    return 1;
            }
        }

        private static bool IsValidFormat(int channels, int sampleRate)
        {
            return channels >= 1 && channels <= 64 && sampleRate >= 1 && sampleRate <= 1_000_000;
        }

        // Rounds a sample count down to a whole number of interleaved channel frames.
        private static long AlignDown(long samples, int channels)
        {
            return samples - samples % channels;
        }

        private static bool IsWithinBudget(long sampleCount)
        {
            return sampleCount >= 0
                && sampleCount <= MaxDecodedSamples
                && sampleCount <= int.MaxValue - 64
                && sampleCount * 4L <= MaxDecodedBytes;
        }

        // Returns the predicted sample count as an exact preallocation size only when it is
        // within budget and plausible for the input size; otherwise returns 0 so the buffer
        // grows as decoding produces output.
        private static long PreallocationHint(long predictedSamples, string path)
        {
            if (predictedSamples <= 0 || !IsWithinBudget(predictedSamples))
            {
                return 0;
            }
            try
            {
                long fileLength = new FileInfo(path).Length;
                if (fileLength > 0)
                {
                    long maxByInput = fileLength > long.MaxValue / MaxDecodedFloatsPerInputByte
                        ? long.MaxValue
                        : fileLength * MaxDecodedFloatsPerInputByte;
                    if (predictedSamples > maxByInput)
                    {
                        return 0;
                    }
                }
            }
            catch (Exception)
            {
                // File metadata is only used to validate the preallocation hint.
            }
            return predictedSamples;
        }

        private static DecodedAudio BuildDecoded(FloatBuffer buffer, int channels, int sampleRate)
        {
            if (buffer == null || !IsValidFormat(channels, sampleRate))
            {
                return null;
            }
            int count = buffer.Count;
            int aligned = count - (count % channels);
            if (aligned <= 0)
            {
                return null;
            }
            return new DecodedAudio
            {
                Samples = buffer.ToArray(aligned),
                Channels = channels,
                SampleRate = sampleRate
            };
        }

        private static double ReadExtended80(byte[] data, int offset)
        {
            bool negative = (data[offset] & 0x80) != 0;
            int exponent = ((data[offset] & 0x7F) << 8) | data[offset + 1];
            ulong mantissa = 0;
            for (int i = 0; i < 8; i++)
            {
                mantissa = (mantissa << 8) | data[offset + 2 + i];
            }
            if (exponent == 0 && mantissa == 0)
            {
                return 0.0;
            }
            if (exponent == 0x7FFF)
            {
                return double.NaN;
            }
            double value = (double)mantissa * Math.Pow(2.0, exponent - 16383 - 63);
            return negative ? -value : value;
        }

        private static bool IsFourCC(byte[] buffer, int offset, string fourCC)
        {
            return buffer[offset] == fourCC[0]
                && buffer[offset + 1] == fourCC[1]
                && buffer[offset + 2] == fourCC[2]
                && buffer[offset + 3] == fourCC[3];
        }

        // Only treats a zero-size data chunk as empty when the bytes that follow form a complete
        // chain of plausible RIFF chunks ending at EOF; this keeps streaming PCM that happens to
        // start with printable bytes and a small numeric value from being misclassified as chunks.
        private static bool LooksLikeChunkChain(Stream stream, long position)
        {
            long length = stream.Length;
            if (length - position < 8)
            {
                return false;
            }
            byte[] header = new byte[8];
            long pos = position;
            int chunks = 0;
            while (pos + 8 <= length)
            {
                stream.Position = pos;
                if (!ReadExact(stream, header, 0, header.Length))
                {
                    return false;
                }
                for (int i = 0; i < 4; i++)
                {
                    if (header[i] < 0x20 || header[i] > 0x7E)
                    {
                        return false;
                    }
                }
                uint size = ReadUInt32LE(header, 4);
                if (size == uint.MaxValue)
                {
                    return false;
                }
                long next = pos + 8 + (long)size + (size & 1u);
                if (next <= pos || next > length)
                {
                    return false;
                }
                chunks++;
                if (next == length)
                {
                    return true;
                }
                if (chunks >= 1024 || length - next < 8)
                {
                    return false;
                }
                pos = next;
            }
            return false;
        }

        private static ushort ReadUInt16LE(byte[] buffer, int offset)
        {
            return (ushort)(buffer[offset] | (buffer[offset + 1] << 8));
        }

        private static uint ReadUInt32LE(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset]
                | (buffer[offset + 1] << 8)
                | (buffer[offset + 2] << 16)
                | (buffer[offset + 3] << 24));
        }

        private static ushort ReadUInt16BE(byte[] buffer, int offset)
        {
            return (ushort)((buffer[offset] << 8) | buffer[offset + 1]);
        }

        private static uint ReadUInt32BE(byte[] buffer, int offset)
        {
            return ((uint)buffer[offset] << 24)
                | ((uint)buffer[offset + 1] << 16)
                | ((uint)buffer[offset + 2] << 8)
                | buffer[offset + 3];
        }

        private static int ReadUpTo(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, offset + total, count - total);
                if (read <= 0)
                {
                    break;
                }
                total += read;
            }
            return total;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            return ReadUpTo(stream, buffer, offset, count) == count;
        }

        // Growable float buffer whose growth is bounded by a fixed sample cap.
        private sealed class FloatBuffer
        {
            private float[] _data;
            private int _count;
            private readonly long _maxCount;

            public FloatBuffer(long initialCapacity, long maxCount)
            {
                if (maxCount <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(maxCount));
                }
                _maxCount = Math.Min(maxCount, int.MaxValue - 64);
                long capacity = Math.Max(initialCapacity, MinInitialCapacity);
                if (capacity > _maxCount)
                {
                    capacity = _maxCount;
                }
                _data = new float[(int)capacity];
            }

            public float[] Data => _data;

            public int Count => _count;

            // Returns how many samples can still be appended, limited to maxRoom.
            public int GetRoom(int maxRoom)
            {
                long remaining = _maxCount - _count;
                if (remaining <= 0 || maxRoom <= 0)
                {
                    return 0;
                }
                return (int)Math.Min(remaining, maxRoom);
            }

            public void EnsureRoom(int room)
            {
                if (room <= 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(room));
                }
                long needed = (long)_count + room;
                if (needed > _maxCount)
                {
                    throw new InvalidDataException("Decoded audio exceeds the maximum supported length.");
                }
                if (needed <= _data.Length)
                {
                    return;
                }
                long doubled = (long)_data.Length * 2;
                long newSize = Math.Min(_maxCount, Math.Max(needed, doubled));
                Array.Resize(ref _data, (int)newSize);
            }

            public void Advance(int count)
            {
                _count += count;
            }

            public float[] ToArray(int length)
            {
                if (length < 0 || length > _count)
                {
                    throw new ArgumentOutOfRangeException(nameof(length));
                }
                if (length == _data.Length)
                {
                    return _data;
                }
                float[] result = new float[length];
                Array.Copy(_data, result, length);
                return result;
            }
        }
    }
}
