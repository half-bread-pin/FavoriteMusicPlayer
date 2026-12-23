namespace NLayer.Decoder
{
    class VBRInfo
    {
        internal VBRInfo() { }

        internal int SampleCount { get; set; }
        internal int SampleRate { get; set; }
        internal int Channels { get; set; }
        internal int VBRFrames { get; set; }
        internal int VBRBytes { get; set; }
        internal int VBRQuality { get; set; }
        internal int VBRDelay { get; set; }
        internal int EncoderDelay { get; set; }
        internal int EncoderPadding { get; set; }
        internal bool HasLameTag { get; set; }

        internal long VBRStreamSampleCount
        {
            get
            {
                // we assume the entire stream is consistent wrt samples per frame
                long count = (long)VBRFrames * SampleCount;
                return count < 0L ? 0L : count;
            }
        }

        internal int VBRAverageBitrate
        {
            get
            {
                var samples = VBRStreamSampleCount;
                if (samples <= 0L || SampleRate <= 0) return 0;
                return (int)((VBRBytes / (samples / (double)SampleRate)) * 8);
            }
        }
    }
}
