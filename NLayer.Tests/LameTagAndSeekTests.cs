using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// Gapless trimming on real encoder output: where the trimmed audio starts and ends in
    /// the decoded stream, for a LAME tag (under each encoder name), an iTunSMPB tag and a
    /// LAME tag whose padding is shorter than the decoder delay. The reference is the same
    /// frames decoded without their Info frame, so with no trimming at all.
    /// </summary>
    public class LameTagAlignmentTests
    {
        public static IEnumerable<object[]> EncoderNames()
        {
            foreach (var file in new[] { RealMp3.Stereo48k32, RealMp3.Mono24k8 })
            {
                yield return new object[] { file, "Lavf lame" }; // as FFmpeg wrote it
                yield return new object[] { file, "Lavc60.31" };
                yield return new object[] { file, "LAME3.100" };
            }
        }

        [Theory]
        [MemberData(nameof(EncoderNames))]
        public void Lame_tag_trims_the_encoder_delay_plus_the_decoder_delay(string fileName, string encoderName)
        {
            var file = RealMp3.Load(fileName);
            var raw = RealMp3.DecodeAll(RealMp3.WithoutInfoFrame(file), out var channels);
            var tagged = RealMp3.WithEncoderName(file, encoderName);

            // LAME spec: skip delay + 529 at the start, trim padding - 529 at the end.
            var lead = (RealMp3.TagDelay + RealMp3.DecoderDelay) * channels;
            var trail = (RealMp3.TagPadding - RealMp3.DecoderDelay) * channels;
            var expected = raw.AsSpan(lead, raw.Length - lead - trail);

            RealMp3.AssertSamplesEqual(expected, RealMp3.DecodeAll(tagged, out _), encoderName);
            using var mpeg = new MpegFile(new MemoryStream(tagged));
            Assert.Equal((long)expected.Length * sizeof(float), mpeg.Length);
        }

        [Theory]
        [InlineData(RealMp3.Stereo48k32)]
        [InlineData(RealMp3.Mono24k8)]
        public void Lame_tag_from_an_unknown_encoder_is_ignored(string fileName)
        {
            var file = RealMp3.Load(fileName);
            var raw = RealMp3.DecodeAll(RealMp3.WithoutInfoFrame(file), out _);

            var decoded = RealMp3.DecodeAll(RealMp3.WithEncoderName(file, "GOGO3.13"), out _);

            RealMp3.AssertSamplesEqual(raw, decoded, "GOGO tag");
        }

        [Theory]
        [InlineData(RealMp3.Stereo48k32)]
        [InlineData(RealMp3.Mono24k8)]
        public void ITunSmpb_delay_and_padding_are_used_as_written(string fileName)
        {
            var frames = RealMp3.WithoutInfoFrame(RealMp3.Load(fileName));
            var raw = RealMp3.DecodeAll(frames, out var channels);

            // iTunSMPB already counts the decoder delay in its priming, so nothing is added.
            const int delay = 1105, padding = 47;
            var tagged = GaplessMp3.Concat(GaplessMp3.ITunSmpbTag(delay, padding, raw.Length / channels), frames);
            var expected = raw.AsSpan(delay * channels, raw.Length - (delay + padding) * channels);

            RealMp3.AssertSamplesEqual(expected, RealMp3.DecodeAll(tagged, out _), "iTunSMPB");
        }

        [Theory]
        [InlineData(RealMp3.Stereo48k32)]
        [InlineData(RealMp3.Mono24k8)]
        public void Lame_padding_under_the_decoder_delay_trims_nothing_at_the_end(string fileName)
        {
            var file = RealMp3.Load(fileName);
            var raw = RealMp3.DecodeAll(RealMp3.WithoutInfoFrame(file), out var channels);
            var tagged = RealMp3.WithPadding(file, 100);

            // The song ends 429 samples before the decoded stream would, so it all plays,
            // and Length is what can actually be read rather than 429 samples more.
            var lead = (RealMp3.TagDelay + RealMp3.DecoderDelay) * channels;
            var expected = raw.AsSpan(lead);

            RealMp3.AssertSamplesEqual(expected, RealMp3.DecodeAll(tagged, out _), "padding 100");
            using var mpeg = new MpegFile(new MemoryStream(tagged));
            Assert.Equal((long)expected.Length * sizeof(float), mpeg.Length);
            Assert.Equal(TimeSpan.FromSeconds((double)expected.Length / channels / mpeg.SampleRate), mpeg.Duration);
        }
    }

    /// <summary>
    /// Seeking on real low-bitrate streams, whose Layer III main data reaches up to 8 frames
    /// back through the bit reservoir: after a seek, the samples read must be exactly the
    /// ones a sequential decode produces from that point, and <see cref="MpegFile.Position"/>
    /// must be the requested sample.
    /// </summary>
    public class SeekTests
    {
        private const int SamplesPerSeek = 3000;

        public static IEnumerable<object[]> Streams()
        {
            foreach (var file in new[] { RealMp3.Stereo48k32, RealMp3.Mono24k8 })
            {
                yield return new object[] { file, true };  // LAME tag: the trimmed timeline
                yield return new object[] { file, false }; // no gapless information
            }
        }

        private static byte[] Load(string fileName, bool lameTag)
        {
            var file = RealMp3.Load(fileName);
            return lameTag ? file : RealMp3.WithoutInfoFrame(file);
        }

        private static long[] Targets(long total)
        {
            // Frame boundaries for both frame sizes (576 and 1152), the samples either side,
            // the end, and a spread of others in a fixed but jumbled order (forwards and back).
            var targets = new List<long> { 0, 1, 575, 576, 577, 1151, 1152, 1153, 1680, 1681, total / 2, total - 1, total };
            var random = new Random(1234);
            for (var i = 0; i < 24; i++) targets.Add(random.NextInt64(total));
            return targets.ToArray();
        }

        [Theory]
        [MemberData(nameof(Streams))]
        public void Seek_resumes_on_exactly_the_requested_sample(string fileName, bool lameTag)
        {
            var data = Load(fileName, lameTag);
            var sequential = RealMp3.DecodeAll(data, out var channels);
            long total = sequential.Length / channels;

            using var file = new MpegFile(new MemoryStream(data));
            var buffer = new float[SamplesPerSeek * channels];
            foreach (var target in Targets(total))
            {
                var bytes = target * channels * sizeof(float);
                file.Position = bytes;
                Assert.Equal(bytes, file.Position);

                var read = 0;
                int n;
                while (read < buffer.Length && (n = file.ReadSamples(buffer, read, buffer.Length - read)) > 0) read += n;

                var expected = (int)Math.Min(SamplesPerSeek, total - target) * channels;
                RealMp3.AssertSamplesEqual(
                    sequential.AsSpan((int)(target * channels), expected),
                    buffer.AsSpan(0, read),
                    $"seek to sample {target} of {total}");
                Assert.Equal(bytes + (long)read * sizeof(float), file.Position);
            }
        }

        [Theory]
        [MemberData(nameof(Streams))]
        public void Seek_to_the_end_is_allowed_and_past_it_throws(string fileName, bool lameTag)
        {
            using var file = new MpegFile(new MemoryStream(Load(fileName, lameTag)));
            var sampleBytes = file.Channels * sizeof(float);

            file.Position = file.Length;
            Assert.Equal(file.Length, file.Position);
            Assert.Equal(0, file.ReadSamples(new float[1024], 0, 1024));

            Assert.Throws<ArgumentOutOfRangeException>(() => file.Position = file.Length + sampleBytes);
        }
    }
}
