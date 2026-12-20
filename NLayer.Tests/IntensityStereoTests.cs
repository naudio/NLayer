using System;
using Xunit;
using static NLayer.Tests.Layer3Fixture;

namespace NLayer.Tests
{
    /// <summary>
    /// Regression tests for issue #67: intensity stereo in long and mixed blocks,
    /// and in MPEG-2, plus the MPEG-2 mixed-block long/short split.
    ///
    /// Most tests decode an intensity-stereo stream and a reference stream that
    /// codes the expected result directly, and compare them sample by sample.
    /// The intensity positions are chosen so the expected result is exact. With
    /// MPEG-1 position 0, a band moves entirely into the right channel. With
    /// MPEG-2, one channel keeps its value and the other is scaled by a power of
    /// two, which a global_gain change reproduces exactly.
    /// </summary>
    public class IntensityStereoTests
    {
        private const int FrameCount = 6;
        private const int IntensityOnly = 0b01, MidSideOnly = 0b10, MidSideAndIntensity = 0b11;

        private static float[] Run(bool mpeg1, int mode, int ext, Layer3Block block, params Layer3Channel[] channels) =>
            Decode(Build(mpeg1, mode, ext, block, channels, FrameCount));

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

        /// <summary>
        /// MPEG-1, all intensity positions 0: lines at or above <paramref name="fromLine"/>
        /// move from the left channel to the right.
        /// </summary>
        private static (Layer3Channel left, Layer3Channel right) MovedToRight(Layer3Channel left, Layer3Channel right, int fromLine)
        {
            var l = left.Clone();
            var r = right.Clone();
            for (var i = fromLine; i < 576; i++)
            {
                if (l.Lines[i] != 0) { r.Lines[i] = l.Lines[i]; l.Lines[i] = 0; }
            }
            return (l, r);
        }

        #region MPEG-1 long blocks

        [Theory]
        [InlineData(560)]   // in the top 33 lines, which the old search skipped
        [InlineData(450)]   // in band 21, which was always intensity coded
        public void LongBlockBand21WithRightChannelDataIsNotIntensityCoded(int rightLine)
        {
            var left = new Layer3Channel();
            left.Fill(0, 576);
            var right = new Layer3Channel();
            right.Lines[rightLine] = 1;

            // Band 21 holds the right channel's highest line, so no band is above it.
            var expected = Run(true, Stereo, 0, Layer3Block.Long, left, right);
            var actual = Run(true, JointStereo, IntensityOnly, Layer3Block.Long, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void LongBlockBandsAboveTheBoundaryAreIntensityCoded()
        {
            var left = new Layer3Channel();
            left.Fill(0, 576);
            var right = new Layer3Channel();
            right.Lines[55] = 1; // band 10

            var (l, r) = MovedToRight(left, right, Mpeg1LongBands[11]);
            var expected = Run(true, Stereo, 0, Layer3Block.Long, l, r);
            var actual = Run(true, JointStereo, IntensityOnly, Layer3Block.Long, left, right);

            AssertSame(expected, actual);
        }

        #endregion

        #region MPEG-1 mixed blocks

        [Fact]
        public void MixedBlockLongPartGetsMidSideWhenTheRightChannelHasShortBlockData()
        {
            // The right (side) channel's highest line is in window 1 of short band 6,
            // so the long part is below the boundary and must get mid/side. The left
            // channel is empty in every intensity band, so the result is the same as
            // mid/side alone. Before the fix the long part was not processed at all.
            var left = new Layer3Channel();
            left.Fill(0, 36);
            for (var band = 3; band <= 6; band++)
                left.Fill(ShortCellStart(Mpeg1ShortBands, band, 1), ShortCellWidth(Mpeg1ShortBands, band));
            var right = new Layer3Channel();
            right.Lines[ShortCellStart(Mpeg1ShortBands, 6, 1) + 3] = 1;

            var expected = Run(true, JointStereo, MidSideOnly, Layer3Block.Mixed, left, right);
            var actual = Run(true, JointStereo, MidSideAndIntensity, Layer3Block.Mixed, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void MixedBlockLongBandsBelowTheBoundaryGetMidSide()
        {
            // The right channel's highest line is in long band 4 (lines 16-19), so
            // long bands 0-4 must get mid/side. Before the fix they were skipped.
            var left = new Layer3Channel();
            left.Fill(0, 20);
            var right = new Layer3Channel();
            right.Lines[17] = 1;

            var expected = Run(true, JointStereo, MidSideOnly, Layer3Block.Mixed, left, right);
            var actual = Run(true, JointStereo, MidSideAndIntensity, Layer3Block.Mixed, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void MixedBlockIsIntensityCodedAboveALongBoundary()
        {
            var left = new Layer3Channel();
            left.Fill(0, 576);
            var right = new Layer3Channel();
            right.Lines[17] = 1; // long band 4

            // Long bands 5-7 (from line 20) and every short band are intensity coded.
            var (l, r) = MovedToRight(left, right, 20);
            var expected = Run(true, Stereo, 0, Layer3Block.Mixed, l, r);
            var actual = Run(true, JointStereo, IntensityOnly, Layer3Block.Mixed, left, right);

            AssertSame(expected, actual);
        }

        #endregion

        #region MPEG-2

        // MPEG-2 intensity stereo reads the right channel's scalefactors with its own
        // table: scalefac_compress = 2 * tsfc + intensity_scale, and for tsfc < 180
        // the three partition lengths are tsfc / 36, (tsfc % 36) / 6 and tsfc % 6.
        // For long blocks those partitions hold 7, 7 and 7 bands.
        private static Layer3Channel Mpeg2IntensityRight(int slen, int intensityScale, int position)
        {
            var right = new Layer3Channel
            {
                ScalefacCompress = 2 * (slen * 36 + slen * 6 + slen) + intensityScale,
            };
            right.AddScalefactors(21, slen, position);
            return right;
        }

        [Fact]
        public void Mpeg2PositionsAbove7AreLegal()
        {
            // 4-bit positions: 15 is illegal, 8 is not. With intensity_scale 1,
            // position 8 keeps the left channel and gives the right 2^-2 of it.
            // Before the fix any position from 7 up was treated as illegal.
            var left = new Layer3Channel();
            left.Fill(0, 576);
            var right = Mpeg2IntensityRight(slen: 4, intensityScale: 1, position: 8);

            var expectedRight = left.Clone();
            expectedRight.GlobalGain -= 8; // 2^-2
            var expected = Run(false, Stereo, 0, Layer3Block.Long, left, expectedRight);
            var actual = Run(false, JointStereo, IntensityOnly, Layer3Block.Long, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void Mpeg2IllegalPositionDependsOnTheScalefactorLength()
        {
            // 2-bit positions: 3 is the illegal value, so nothing is intensity coded.
            var left = new Layer3Channel();
            left.Fill(0, 576);
            var right = Mpeg2IntensityRight(slen: 2, intensityScale: 1, position: 3);

            var expected = Run(false, Stereo, 0, Layer3Block.Long, left, new Layer3Channel());
            var actual = Run(false, JointStereo, IntensityOnly, Layer3Block.Long, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void Mpeg2IntensityScaleComesFromTheRightChannel()
        {
            // The left channel's scalefac_compress is odd and the right's is even.
            // Position 2 with intensity_scale 0 gives the right channel 2^-0.25 of
            // the left; the left channel's scale (1) would give 2^-0.5.
            var left = new Layer3Channel { ScalefacCompress = 1 };
            left.AddScalefactors(5, 1); // slen 0,0,0,1: the last 5 long bands, all 0
            left.Fill(0, 576);
            var right = Mpeg2IntensityRight(slen: 4, intensityScale: 0, position: 2);

            var expectedLeft = new Layer3Channel();
            expectedLeft.Fill(0, 576);
            var expectedRight = expectedLeft.Clone();
            expectedRight.GlobalGain -= 1; // 2^-0.25
            var expected = Run(false, Stereo, 0, Layer3Block.Long, expectedLeft, expectedRight);
            var actual = Run(false, JointStereo, IntensityOnly, Layer3Block.Long, left, right);

            AssertSame(expected, actual);
        }

        [Fact]
        public void Mpeg2MixedBlockShortPartStartsAtLine36()
        {
            // Lines 36-53 are short band 3, so its subblock_gain applies. Before the
            // fix the split was at long band 8 (line 54 at 22.05 kHz), and these
            // lines were dequantized as long blocks.
            var plain = new Layer3Channel();
            plain.Fill(36, 18);
            var attenuated = plain.Clone();
            attenuated.SubblockGain[0] = attenuated.SubblockGain[1] = attenuated.SubblockGain[2] = 7;

            var unattenuatedRms = Rms(Run(false, Mono, 0, Layer3Block.Mixed, plain));
            var attenuatedRms = Rms(Run(false, Mono, 0, Layer3Block.Mixed, attenuated));

            Assert.True(unattenuatedRms > 1e-3, "fixture decoded to near silence");
            Assert.True(attenuatedRms * 1000 < unattenuatedRms,
                $"subblock_gain did not apply to lines 36-53: RMS {unattenuatedRms} -> {attenuatedRms}");
        }

        [Fact]
        public void Mpeg2MixedBlockHasSixLongScalefactors()
        {
            // scalefac_compress 112: slen 1, 2, 0, 0 over 6, 9, 9, 9 values, so 6
            // long-band scalefactors, then short bands 3-5 for each window. Window 2
            // of short band 3 gets 3, i.e. 2^-1.5. Before the fix 8 long-band values
            // were read and every short scalefactor was shifted by two.
            var withScalefactor = new Layer3Channel { ScalefacCompress = 112 };
            withScalefactor.AddScalefactors(6, 1);
            withScalefactor.Scalefactors.Add((0, 2));
            withScalefactor.Scalefactors.Add((0, 2));
            withScalefactor.Scalefactors.Add((3, 2));
            withScalefactor.AddScalefactors(6, 2);
            withScalefactor.Fill(ShortCellStart(Mpeg2ShortBands, 3, 2), ShortCellWidth(Mpeg2ShortBands, 3));

            var reference = new Layer3Channel();
            reference.Fill(ShortCellStart(Mpeg2ShortBands, 3, 2), ShortCellWidth(Mpeg2ShortBands, 3));
            reference.GlobalGain -= 6; // 2^-1.5

            var expected = Run(false, Mono, 0, Layer3Block.Mixed, reference);
            var actual = Run(false, Mono, 0, Layer3Block.Mixed, withScalefactor);

            AssertSame(expected, actual);
        }

        [Fact]
        public void Mpeg2MixedBlockIntensityStereoSplitsAtLine36()
        {
            // The right channel's only line is 37, in window 0 of short band 3. So the
            // long part (lines 0-35) is below the boundary, window 0 is intensity
            // coded from band 4 up, and windows 1 and 2 from band 3 up. Position 0
            // copies the left channel into the right and leaves the left unchanged.
            // 1-bit positions (slen 1 in each partition of 6, 15 and 12 values) make
            // 0 legal.
            var left = new Layer3Channel();
            left.Fill(0, 72); // long part plus short bands 3 and 4
            var right = new Layer3Channel { ScalefacCompress = 2 * (36 + 6 + 1) };
            right.AddScalefactors(33, 1);
            right.Lines[37] = 1;

            var expectedRight = new Layer3Channel();
            expectedRight.Lines[37] = 1;
            void Copy(int band, int window)
            {
                var start = ShortCellStart(Mpeg2ShortBands, band, window);
                Array.Copy(left.Lines, start, expectedRight.Lines, start, ShortCellWidth(Mpeg2ShortBands, band));
            }
            Copy(4, 0);
            Copy(3, 1); Copy(4, 1);
            Copy(3, 2); Copy(4, 2);

            var expected = Run(false, Stereo, 0, Layer3Block.Mixed, left, expectedRight);
            var actual = Run(false, JointStereo, IntensityOnly, Layer3Block.Mixed, left, right);

            AssertSame(expected, actual);
        }

        #endregion
    }
}
