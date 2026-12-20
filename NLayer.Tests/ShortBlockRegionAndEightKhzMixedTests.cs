using System;
using Xunit;
using static NLayer.Tests.Layer3Fixture;

namespace NLayer.Tests
{
    /// <summary>
    /// Regression tests for issue #70. Short-block granules start Huffman region 1,
    /// and mixed blocks start their short part, at short scalefactor band 3. That
    /// is line 36 at every sample rate except MPEG-2.5 8 kHz, where it is line 72.
    /// The decoder used 36 everywhere, so 8 kHz short blocks read lines 36-71 with
    /// the wrong Huffman table. 8 kHz mixed blocks also left lines 36-71 out of
    /// both the long and the short part: never reordered (they kept the previous
    /// granule's data), never stereo processed, and dequantized as short bands
    /// that mixed blocks have no scalefactors for.
    ///
    /// For 8 kHz mixed blocks this follows FFmpeg: the first 72 lines, the six long
    /// bands that MPEG-2 mixed blocks carry scalefactors for, are the long part.
    /// </summary>
    public class ShortBlockRegionAndEightKhzMixedTests
    {
        private const int FrameCount = 6;

        private static float[] Run(bool mpeg1, bool eightKhz, int mode, int ext, Layer3Block block, params Layer3Channel[] channels) =>
            Decode(Build(mpeg1, mode, ext, block, channels, FrameCount, eightKhz));

        private static void AssertSame(float[] expected, float[] actual)
        {
            Assert.True(Rms(expected) > 1e-3, "reference decoded to near silence");
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                if (Math.Abs(expected[i] - actual[i]) > 1e-5f)
                {
                    Assert.Fail($"sample {i} differs: expected {expected[i]}, got {actual[i]}");
                }
            }
        }

        [Theory]
        [InlineData(true, false, 36)]    // MPEG-1 44.1 kHz
        [InlineData(false, false, 36)]   // MPEG-2 22.05 kHz
        [InlineData(false, true, 72)]    // MPEG-2.5 8 kHz
        public void ShortBlockHuffmanRegion1StartsAtShortBand3(bool mpeg1, bool eightKhz, int region1Start)
        {
            // Region 0 (table 1) holds every big_values line; region 1 uses table 0,
            // which reads no bits. If the decoder switched to table 0 too early it
            // would read the rest of region 0's codes as count1 data.
            var coded = new Layer3Channel { BigValues = region1Start / 2, Region1Start = region1Start };
            coded.TableSelect[0] = 1;
            coded.Fill(0, 8);
            coded.Fill(region1Start - 20, 12);
            coded.Fill(region1Start + 4, 8); // count1 region

            var reference = new Layer3Channel();
            Array.Copy(coded.Lines, reference.Lines, 576);

            var expected = Run(mpeg1, eightKhz, Mono, 0, Layer3Block.Short, reference);
            var actual = Run(mpeg1, eightKhz, Mono, 0, Layer3Block.Short, coded);

            AssertSame(expected, actual);
        }

        [Fact]
        public void EightKhzMixedBlockLongPartCoversLines0To71()
        {
            // scalefac_compress 160: slen 2, 0, 0, 0 over 6, 9, 9, 9 values, i.e. the
            // six long-band scalefactors only. Long bands 3-5 (lines 36-71) get 3,
            // i.e. 2^-1.5. Before the fix these lines were dropped by Reorder.
            var withScalefactors = new Layer3Channel { ScalefacCompress = 160 };
            foreach (var sf in new[] { 0, 0, 0, 3, 3, 3 }) withScalefactors.Scalefactors.Add((sf, 2));
            withScalefactors.Fill(36, 36);

            var reference = new Layer3Channel();
            reference.Fill(36, 36);
            reference.GlobalGain -= 6; // 2^-1.5

            var expected = Run(false, true, Mono, 0, Layer3Block.Mixed, reference);
            var actual = Run(false, true, Mono, 0, Layer3Block.Mixed, withScalefactors);

            AssertSame(expected, actual);
        }

        [Fact]
        public void EightKhzMixedBlockLongPartGetsMidSide()
        {
            // The right channel's only line is in long band 4 (lines 48-59), and it has
            // no scalefactor bits, so every MPEG-2 intensity position is illegal: the
            // whole granule must come out as mid/side. Before the fix lines 36-71 got
            // no stereo processing.
            var left = new Layer3Channel();
            left.Fill(0, 72);
            var right = new Layer3Channel();
            right.Lines[50] = 1;

            var expected = Run(false, true, JointStereo, 0b10, Layer3Block.Mixed, left, right);
            var actual = Run(false, true, JointStereo, 0b11, Layer3Block.Mixed, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void EightKhzMixedBlockDoesNotKeepThePreviousGranulesData()
        {
            // A short-block stream followed by mixed blocks whose spectrum is empty.
            // Once the overlap from the last short block has decayed, the output must
            // be silent; before the fix lines 36-71 of the reorder buffer still held
            // the short blocks' data.
            var loud = new Layer3Channel();
            loud.Fill(0, 576);
            var shortBlocks = Build(false, Mono, 0, Layer3Block.Short, new[] { loud }, 4, eightKhz: true);
            var silentMixed = Build(false, Mono, 0, Layer3Block.Mixed, new[] { new Layer3Channel() }, 4, eightKhz: true);

            var stream = new byte[shortBlocks.Length + silentMixed.Length];
            shortBlocks.CopyTo(stream, 0);
            silentMixed.CopyTo(stream, shortBlocks.Length);
            var output = Decode(stream);

            // 576 samples per frame: skip the four short-block frames and two more
            // for the overlap-add and the synthesis filterbank's delay.
            var tail = output.AsSpan(576 * 6).ToArray();
            Assert.True(Rms(output.AsSpan(0, 576 * 4).ToArray()) > 1e-3, "fixture decoded to near silence");
            Assert.True(Rms(tail) < 1e-6, $"mixed blocks with no data decoded to RMS {Rms(tail)}");
        }
    }
}
