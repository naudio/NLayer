using System;
using NAudio.Wave;
using NLayer.NAudioSupport;

namespace TestApp
{
    /// <summary>The decoders the test app can play or convert a file with.</summary>
    internal enum DecoderKind
    {
        /// <summary>NLayer end to end: its own frame reader and decoder (MpegFile).</summary>
        NLayerManaged,

        /// <summary>NAudio's frame reader, with NLayer decoding each frame.</summary>
        NLayerFrameDecompressor,

        /// <summary>Windows' own MP3 decoder, to compare NLayer against.</summary>
        MediaFoundation,
    }

    internal static class Decoders
    {
        public static readonly DecoderKind[] All =
        {
            DecoderKind.NLayerManaged,
            DecoderKind.NLayerFrameDecompressor,
            DecoderKind.MediaFoundation,
        };

        public static string DisplayName(DecoderKind kind) => kind switch
        {
            DecoderKind.NLayerManaged => "NLayer (ManagedMpegStream)",
            DecoderKind.NLayerFrameDecompressor => "NLayer via NAudio (Mp3FileReaderBase + Mp3FrameDecompressor)",
            DecoderKind.MediaFoundation => "Windows Media Foundation (reference)",
            _ => kind.ToString(),
        };

        public static WaveStream Open(DecoderKind kind, string path) => kind switch
        {
            DecoderKind.NLayerManaged => new ManagedMpegStream(path),
            DecoderKind.NLayerFrameDecompressor => new Mp3FileReaderBase(path, waveFormat => new Mp3FrameDecompressor(waveFormat)),
            DecoderKind.MediaFoundation => new MediaFoundationReader(path),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        /// <summary>The stream's length, or null when the decoder can't tell.</summary>
        public static TimeSpan? TotalTime(WaveStream stream)
        {
            var length = stream.Length;
            if (length <= 0) return null;
            return TimeSpan.FromSeconds((double)length / stream.WaveFormat.AverageBytesPerSecond);
        }

        public static string Describe(WaveFormat format)
        {
            var encoding = format.Encoding == WaveFormatEncoding.IeeeFloat ? "IEEE float" : format.Encoding.ToString();
            var channels = format.Channels switch { 1 => "mono", 2 => "stereo", _ => format.Channels + " channels" };
            return $"{format.SampleRate} Hz, {channels}, {format.BitsPerSample}-bit {encoding}";
        }

        public static string Format(TimeSpan time) =>
            time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss\.f") : time.ToString(@"m\:ss\.f");
    }
}
