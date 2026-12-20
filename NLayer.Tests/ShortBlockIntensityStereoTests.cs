using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// Regression tests for issue #65: intensity stereo in short blocks.
    ///
    /// Each test builds MPEG-1 Layer III joint-stereo frames by hand with short
    /// blocks (block_type 2, not mixed), intensity stereo on and mid/side off.
    /// Neither channel has scalefactor bits (scalefac_compress = 0), so every
    /// intensity position is 0. Position 0 moves a band entirely into the right
    /// channel: left becomes 0 and right becomes the left value. Every spectral
    /// value is 0 or 1, coded in the count1 region with table B.
    ///
    /// For each window separately, intensity stereo applies only to the bands
    /// above the highest band where the right channel has a non-zero line. So the
    /// expected output can be written exactly as a plain-stereo frame: lines in
    /// intensity bands move from left to right, and everything else stays as
    /// coded. Each test decodes both frames and compares the output sample by
    /// sample.
    /// </summary>
    public class ShortBlockIntensityStereoTests
    {
        private const int SampleRate = 44100;
        private const int FrameLength = 1044;   // 144 * 320000 / 44100
        private const int FrameCount = 6;
        private const int GlobalGain = 190;
        private const int Lines = 576;

        // Short-block scalefactor band edges at 44.1 kHz (ISO 11172-3 table B.8).
        private static readonly int[] BandEdges = { 0, 4, 8, 12, 16, 22, 30, 40, 52, 66, 84, 106, 136, 192 };

        private static int CellStart(int band, int window) =>
            BandEdges[band] * 3 + window * (BandEdges[band + 1] - BandEdges[band]);

        private static int CellWidth(int band) => BandEdges[band + 1] - BandEdges[band];

        private static void Fill(int[] lines, int band, int window)
        {
            var start = CellStart(band, window);
            for (var i = 0; i < CellWidth(band); i++) lines[start + i] = 1;
        }

        private static void FillAll(int[] lines)
        {
            for (var band = 0; band < 13; band++)
                for (var window = 0; window < 3; window++)
                    Fill(lines, band, window);
        }

        [Fact]
        public void Band12IsIntensityCodedWhenTheRightChannelIsEmpty()
        {
            // Before the fix the band 12 pass wrote to band 11's lines, so band 12
            // was never moved to the right channel.
            var left = new int[Lines];
            for (var window = 0; window < 3; window++) Fill(left, 12, window);

            AssertMatchesExpected(left, new int[Lines]);
        }

        [Fact]
        public void Band12IsNotIntensityCodedWhereTheRightChannelHasData()
        {
            // Window 0 of band 12 carries right-channel data, so window 0 has no
            // intensity bands at all; windows 1 and 2 of band 12 still do.
            var left = new int[Lines];
            for (var window = 0; window < 3; window++) Fill(left, 12, window);
            var right = new int[Lines];
            right[CellStart(12, 0) + 5] = 1;

            AssertMatchesExpected(left, right);
        }

        [Fact]
        public void EachWindowFindsItsOwnBoundary()
        {
            // The highest non-zero right-channel line is in window 2 of band 5.
            // The old search stopped after one band, so windows 0 and 1 never
            // found their right-channel data in bands 3 and 8 and were intensity
            // coded from band 0 up.
            var left = new int[Lines];
            FillAll(left);
            var right = new int[Lines];
            right[CellStart(8, 1) + 2] = 1;
            right[CellStart(3, 0) + 1] = 1;
            right[CellStart(5, 2) + 7] = 1;

            AssertMatchesExpected(left, right);
        }

        [Fact]
        public void BoundarySearchIgnoresTheLastLineOfThePrecedingWindow()
        {
            // Window 1 of band 9 is empty in the right channel, but the line just
            // before it (the last line of window 0) is not. The old search checked
            // one line too many and also counted that line for window 1.
            var left = new int[Lines];
            FillAll(left);
            var right = new int[Lines];
            right[CellStart(9, 0) + CellWidth(9) - 1] = 1;
            right[CellStart(9, 2)] = 1;

            AssertMatchesExpected(left, right);
        }

        [Fact]
        public void EveryWindowIsIntensityCodedWhenTheRightChannelIsEmpty()
        {
            var left = new int[Lines];
            FillAll(left);

            AssertMatchesExpected(left, new int[Lines]);
        }

        private static void AssertMatchesExpected(int[] left, int[] right)
        {
            var (expectedLeft, expectedRight) = ExpectedPlainStereo(left, right);

            var actual = Decode(Build(left, right, intensityStereo: true));
            var expected = Decode(Build(expectedLeft, expectedRight, intensityStereo: false));

            Assert.True(Rms(expected) > 1e-3, "reference decoded to near silence");
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                if (Math.Abs(expected[i] - actual[i]) > 1e-5f)
                {
                    Assert.Fail($"{(i % 2 == 0 ? "left" : "right")} sample {i / 2} differs: expected {expected[i]}, got {actual[i]}");
                }
            }
        }

        /// <summary>
        /// Applies intensity stereo, with every position 0, the way ISO 11172-3
        /// describes it: per window, every band above the highest band that has a
        /// non-zero right-channel line has its left values moved to the right.
        /// </summary>
        private static (int[] left, int[] right) ExpectedPlainStereo(int[] left, int[] right)
        {
            var l = (int[])left.Clone();
            var r = (int[])right.Clone();
            for (var window = 0; window < 3; window++)
            {
                var boundary = -1;
                for (var band = 12; band >= 0 && boundary < 0; band--)
                {
                    var start = CellStart(band, window);
                    for (var i = 0; i < CellWidth(band); i++)
                    {
                        if (right[start + i] != 0) { boundary = band; break; }
                    }
                }
                for (var band = boundary + 1; band < 13; band++)
                {
                    var start = CellStart(band, window);
                    for (var i = 0; i < CellWidth(band); i++)
                    {
                        r[start + i] = l[start + i];
                        l[start + i] = 0;
                    }
                }
            }
            return (l, r);
        }

        private static byte[] Build(int[] left, int[] right, bool intensityStereo)
        {
            var channels = new[] { Count1(left), Count1(right) };

            var frame = new BitWriter();

            // Header: sync, MPEG-1, Layer III, no CRC, 320 kbps, 44.1 kHz, no padding.
            frame.Write(0xFFFB, 16);
            frame.Write(0b1110, 4);
            frame.Write(0, 2);
            frame.Write(0, 2);
            // Joint stereo with mode_extension 01 (intensity on, mid/side off),
            // or plain stereo for the reference.
            frame.Write(intensityStereo ? 0b01 : 0b00, 2);
            frame.Write(intensityStereo ? 0b01 : 0b00, 2);
            frame.Write(0, 4);

            // Side info (32 bytes for MPEG-1 stereo).
            frame.Write(0, 9);  // main_data_begin
            frame.Write(0, 3);  // private_bits
            frame.Write(0, 8);  // scfsi for both channels
            for (var gr = 0; gr < 2; gr++)
            {
                for (var ch = 0; ch < 2; ch++)
                {
                    frame.Write(channels[ch].BitCount, 12); // part2_3_length
                    frame.Write(0, 9);                      // big_values
                    frame.Write(GlobalGain, 8);
                    frame.Write(0, 4);                      // scalefac_compress: no scalefactors
                    frame.Write(1, 1);                      // window_switching_flag
                    frame.Write(2, 2);                      // block_type: short
                    frame.Write(0, 1);                      // mixed_block_flag
                    frame.Write(0, 5);                      // table_select[0]
                    frame.Write(0, 5);                      // table_select[1]
                    frame.Write(0, 9);                      // subblock_gain x 3
                    frame.Write(0, 1);                      // preflag
                    frame.Write(0, 1);                      // scalefac_scale
                    frame.Write(1, 1);                      // count1table_select: table B
                }
            }
            for (var gr = 0; gr < 2; gr++)
            {
                frame.Append(channels[0]);
                frame.Append(channels[1]);
            }

            var one = frame.ToArray(FrameLength);
            var data = new byte[one.Length * FrameCount];
            for (var i = 0; i < FrameCount; i++)
            {
                Array.Copy(one, 0, data, i * one.Length, one.Length);
            }
            return data;
        }

        /// <summary>
        /// Codes 0/1 spectral values as count1 table B quads, up to the last
        /// non-zero line. Table B is a fixed 4-bit code (15 - vwxy), followed by
        /// one sign bit (0 = positive) for each non-zero value.
        /// </summary>
        private static BitWriter Count1(int[] lines)
        {
            var last = Array.FindLastIndex(lines, v => v != 0);
            var bw = new BitWriter();
            for (var q = 0; 4 * q <= last; q++)
            {
                var code = 0;
                var nonZero = 0;
                for (var k = 0; k < 4; k++)
                {
                    var v = lines[4 * q + k];
                    code = (code << 1) | v;
                    nonZero += v;
                }
                bw.Write(15 - code, 4);
                bw.Write(0, nonZero);
            }
            return bw;
        }

        private static float[] Decode(byte[] mp3)
        {
            using var file = new MpegFile(new MemoryStream(mp3));
            Assert.Equal(SampleRate, file.SampleRate);
            Assert.Equal(2, file.Channels);
            var samples = new List<float>();
            var buffer = new float[4608];
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++) samples.Add(buffer[i]);
            }
            Assert.Equal(FrameCount * 1152 * 2, samples.Count);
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
