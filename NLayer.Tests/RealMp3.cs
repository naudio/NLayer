using System;
using System.IO;
using System.Text;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// The real encoder output in <c>TestData</c> (see its README) and variants of it:
    /// each file starts with an <c>Info</c> frame carrying FFmpeg's LAME tag, which can be
    /// dropped or patched.
    /// </summary>
    internal static class RealMp3
    {
        /// <summary>MPEG-1 Layer III, 48 kHz stereo, 32 kbps.</summary>
        public const string Stereo48k32 = "stereo48k32.mp3";

        /// <summary>MPEG-2 Layer III, 24 kHz mono, 8 kbps (576-sample frames).</summary>
        public const string Mono24k8 = "mono24k8.mp3";

        /// <summary>The encoder delay and padding FFmpeg wrote in both files' LAME tags.</summary>
        public const int TagDelay = 576, TagPadding = 576;

        /// <summary>The Layer III decoder delay a LAME tag's delay leaves out (528 + 1).</summary>
        public const int DecoderDelay = 529;

        private const string TagEncoderName = "Lavf lame";

        private static readonly int[] Mpeg1Bitrates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320 };
        private static readonly int[] Mpeg2Bitrates = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160 };

        public static byte[] Load(string name)
        {
            using var resource = typeof(RealMp3).Assembly.GetManifestResourceStream("NLayer.Tests.TestData." + name)
                ?? throw new InvalidOperationException($"Embedded test file {name} not found");
            using var copy = new MemoryStream();
            resource.CopyTo(copy);
            return copy.ToArray();
        }

        /// <summary>The audio frames alone: no Info frame, so no gapless information.</summary>
        public static byte[] WithoutInfoFrame(byte[] data)
        {
            var length = FrameLength(data, 0);
            Assert.Equal(0xFF, data[length]); // the next frame starts right after it
            return data.AsSpan(length).ToArray();
        }

        /// <summary>A copy whose LAME tag names another encoder (9 characters, space padded).</summary>
        public static byte[] WithEncoderName(byte[] data, string name)
        {
            var copy = (byte[])data.Clone();
            var bytes = Encoding.ASCII.GetBytes(name.PadRight(9));
            Assert.Equal(9, bytes.Length);
            bytes.CopyTo(copy, LameTagOffset(data));
            return copy;
        }

        /// <summary>A copy whose LAME tag states a different end padding.</summary>
        public static byte[] WithPadding(byte[] data, int padding)
        {
            var copy = (byte[])data.Clone();
            var tag = LameTagOffset(data);
            copy[tag + 22] = (byte)((copy[tag + 22] & 0xF0) | ((padding >> 8) & 0x0F));
            copy[tag + 23] = (byte)padding;
            return copy;
        }

        /// <summary>Decodes the whole stream from the start, without seeking.</summary>
        public static float[] DecodeAll(byte[] data, out int channels)
        {
            using var file = new MpegFile(new MemoryStream(data));
            channels = file.Channels;
            using var output = new MemoryStream();
            var buffer = new float[4096];
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(buffer.AsSpan(0, read)));
            }
            return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(output.ToArray()).ToArray();
        }

        /// <summary>Asserts two runs of samples are identical, reporting the first difference.</summary>
        public static void AssertSamplesEqual(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, string context)
        {
            Assert.True(expected.Length == actual.Length,
                $"{context}: expected {expected.Length} samples, got {actual.Length}");
            for (var i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    Assert.Fail($"{context}: first difference at sample {i} of {expected.Length}: expected {expected[i]}, got {actual[i]}");
                }
            }
        }

        private static int LameTagOffset(byte[] data)
        {
            var offset = data.AsSpan(0, FrameLength(data, 0)).IndexOf(Encoding.ASCII.GetBytes(TagEncoderName));
            Assert.True(offset > 0, "The test file's LAME tag was not found");
            return offset;
        }

        // Layer III only, which is all the test files hold.
        private static int FrameLength(byte[] data, int offset)
        {
            Assert.True(data[offset] == 0xFF && (data[offset + 1] & 0xE0) == 0xE0, "No frame header");
            var version = (data[offset + 1] >> 3) & 3; // 3 = MPEG-1, 2 = MPEG-2, 0 = MPEG-2.5
            var bitrateIndex = data[offset + 2] >> 4;
            var sampleRateIndex = (data[offset + 2] >> 2) & 3;
            var padding = (data[offset + 2] >> 1) & 1;
            var sampleRate = new[] { 44100, 48000, 32000 }[sampleRateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
            var bitrate = (version == 3 ? Mpeg1Bitrates : Mpeg2Bitrates)[bitrateIndex] * 1000;
            return (version == 3 ? 144 : 72) * bitrate / sampleRate + padding;
        }
    }
}
