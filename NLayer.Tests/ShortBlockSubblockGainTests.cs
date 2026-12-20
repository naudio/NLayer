using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// Regression tests for issue #64: in short blocks, the lookup table that maps
    /// each spectral line to its window (0, 1 or 2) was only filled for
    /// scalefactor bands 0-11. Band 12 - the top band, starting at about 15.6 kHz
    /// at 44.1 kHz - stayed at window 0, so every line in it was scaled by window
    /// 0's subblock_gain, whichever window it actually belonged to.
    ///
    /// Each test builds MPEG-1 Layer III mono frames by hand: short blocks
    /// (block_type 2, not mixed), no scalefactors, big_values = 0, and every
    /// non-zero line coded in the count1 region with table B. Only lines in band 12
    /// of one window are non-zero, so the decoded level depends only on that
    /// window's subblock_gain.
    /// </summary>
    public class ShortBlockSubblockGainTests
    {
        private const int Bitrate = 128000;
        private const int FrameCount = 8;
        private const int GlobalGain = 190;

        // subblock_gain is 3 bits; 7 scales a window by 2^(-2 * 7) = 2^-14.
        private const int MaxSubblockGain = 7;

        // Short-block scalefactor band edges per window, as in ISO 11172-3 table B.8.
        // Band 12 runs from the 13th edge to 192.
        private static int Band12Start(int sampleRate) => sampleRate switch
        {
            44100 => 136,
            48000 => 126,
            32000 => 180,
            _ => throw new ArgumentOutOfRangeException(nameof(sampleRate)),
        };

        private static int SampleRateIndex(int sampleRate) => sampleRate switch
        {
            44100 => 0,
            48000 => 1,
            32000 => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(sampleRate)),
        };

        [Theory]
        [InlineData(44100, 1)]
        [InlineData(44100, 2)]
        [InlineData(48000, 1)]
        [InlineData(48000, 2)]
        [InlineData(32000, 1)]
        [InlineData(32000, 2)]
        public void Band12UsesItsOwnWindowsSubblockGain(int sampleRate, int window)
        {
            var gains = new int[3];
            var unattenuated = Rms(Decode(Build(sampleRate, window, gains)));

            gains[window] = MaxSubblockGain;
            var attenuated = Rms(Decode(Build(sampleRate, window, gains)));

            Assert.True(unattenuated > 1e-3, $"fixture decoded to near silence (RMS {unattenuated})");
            // The expected ratio is 2^14 (about 16384). Before the fix the window's
            // own gain was ignored and the two decodes were identical.
            Assert.True(attenuated * 1000 < unattenuated,
                $"subblock_gain on window {window} did not attenuate band 12: RMS {unattenuated} -> {attenuated}");
        }

        [Theory]
        [InlineData(44100)]
        [InlineData(48000)]
        [InlineData(32000)]
        public void Band12InWindow0IgnoresOtherWindowsSubblockGain(int sampleRate)
        {
            var reference = Rms(Decode(Build(sampleRate, 0, new int[3])));
            var otherWindowsAttenuated = Rms(Decode(Build(sampleRate, 0, new[] { 0, MaxSubblockGain, MaxSubblockGain })));

            Assert.True(reference > 1e-3, $"fixture decoded to near silence (RMS {reference})");
            Assert.Equal(reference, otherWindowsAttenuated, 6);
        }

        /// <summary>
        /// Builds <see cref="FrameCount"/> identical frames. Within each granule, the
        /// spectral lines are ordered band by band and, inside a band, window by
        /// window, so window <paramref name="window"/> of band 12 is the line range
        /// [3 * start + w * width, 3 * start + (w + 1) * width).
        /// </summary>
        private static byte[] Build(int sampleRate, int window, int[] subblockGains)
        {
            var start = Band12Start(sampleRate);
            var width = 192 - start;
            var first = 3 * start + window * width;
            var end = first + width;

            // count1 codes four lines at a time; set only the quads that lie wholly
            // inside the chosen window so no neighbouring window gets any energy.
            var quads = new List<bool>();
            for (var q = 0; 4 * q < end; q++)
            {
                quads.Add(4 * q >= first && 4 * q + 4 <= end);
            }

            // Table B (count1table_select = 1) is a fixed 4-bit code: 15 - vwxy.
            // An all-ones quad is 0000 followed by four sign bits (0 = positive).
            var main = new BitWriter();
            for (var gr = 0; gr < 2; gr++)
            {
                foreach (var nonZero in quads)
                {
                    if (nonZero) { main.Write(0, 4); main.Write(0, 4); }
                    else main.Write(15, 4);
                }
            }
            var granuleBits = main.BitCount / 2;

            var frameLength = 144 * Bitrate / sampleRate;
            var frame = new BitWriter();

            // Header: sync, MPEG-1, Layer III, no CRC, 128 kbps, no padding, mono.
            frame.Write(0xFFFB, 16);
            frame.Write(0b1001, 4);
            frame.Write(SampleRateIndex(sampleRate), 2);
            frame.Write(0, 2);
            frame.Write(0b11, 2);
            frame.Write(0, 6);

            // Side info (17 bytes for MPEG-1 mono).
            frame.Write(0, 9);  // main_data_begin
            frame.Write(0, 5);  // private_bits
            frame.Write(0, 4);  // scfsi
            for (var gr = 0; gr < 2; gr++)
            {
                frame.Write(granuleBits, 12); // part2_3_length (no scalefactor bits)
                frame.Write(0, 9);            // big_values
                frame.Write(GlobalGain, 8);
                frame.Write(0, 4);            // scalefac_compress: slen1 = slen2 = 0
                frame.Write(1, 1);            // window_switching_flag
                frame.Write(2, 2);            // block_type: short
                frame.Write(0, 1);            // mixed_block_flag
                frame.Write(0, 5);            // table_select[0]
                frame.Write(0, 5);            // table_select[1]
                foreach (var g in subblockGains) frame.Write(g, 3);
                frame.Write(0, 1);            // preflag
                frame.Write(0, 1);            // scalefac_scale
                frame.Write(1, 1);            // count1table_select: table B
            }
            frame.Append(main);

            var one = frame.ToArray(frameLength);
            var data = new byte[one.Length * FrameCount];
            for (var i = 0; i < FrameCount; i++)
            {
                Array.Copy(one, 0, data, i * one.Length, one.Length);
            }
            return data;
        }

        private static float[] Decode(byte[] mp3)
        {
            using var file = new MpegFile(new MemoryStream(mp3));
            var samples = new List<float>();
            var buffer = new float[4608];
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++) samples.Add(buffer[i]);
            }
            Assert.Equal(FrameCount * 1152, samples.Count);
            return samples.ToArray();
        }

        private static double Rms(float[] samples)
        {
            double sum = 0;
            foreach (var s in samples) sum += (double)s * s;
            return Math.Sqrt(sum / samples.Length);
        }

        // MSB-first bit writer.
        private sealed class BitWriter
        {
            private readonly List<bool> _bits = new List<bool>();

            public int BitCount => _bits.Count;

            public void Write(int value, int bits)
            {
                for (var i = bits - 1; i >= 0; i--) _bits.Add(((value >> i) & 1) != 0);
            }

            public void Append(BitWriter other) => _bits.AddRange(other._bits);

            public byte[] ToArray(int length)
            {
                if ((_bits.Count + 7) / 8 > length) throw new InvalidOperationException("frame overflow");
                var bytes = new byte[length];
                for (var i = 0; i < _bits.Count; i++)
                {
                    if (_bits[i]) bytes[i / 8] |= (byte)(0x80 >> (i % 8));
                }
                return bytes;
            }
        }
    }
}
