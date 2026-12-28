using System;
using Xunit;
using static NLayer.Tests.Layer3Fixture;

namespace NLayer.Tests
{
    /// <summary>
    /// At 24 kHz, long scalefactor band 17 covers lines 278-331 (ISO 13818-3
    /// table B.2). It used to end at line 330, so lines 330 and 331 were
    /// dequantized with band 18's scalefactor.
    /// </summary>
    public class TwentyFourKhzLongBandTests
    {
        [Theory]
        [InlineData(330, 17)]
        [InlineData(332, 18)]
        public void LinesUseTheScalefactorOfTheirBand(int line, int band)
        {
            // scalefac_compress 2: 2 bits for each of bands 16-20, none for the others.
            // The band under test gets 3, i.e. 2^-1.5.
            var withScalefactors = new Layer3Channel { ScalefacCompress = 2 };
            for (var i = 16; i <= 20; i++) withScalefactors.Scalefactors.Add((i == band ? 3 : 0, 2));
            withScalefactors.Fill(line, 2);

            var reference = new Layer3Channel();
            reference.Fill(line, 2);
            reference.GlobalGain -= 6; // 2^-1.5

            var expected = Run(reference);
            var actual = Run(withScalefactors);

            Assert.True(Rms(expected) > 1e-4, "reference decoded to near silence");
            Assert.Equal(expected.Length, actual.Length);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.True(Math.Abs(expected[i] - actual[i]) < 1e-5f,
                    $"sample {i} differs: expected {expected[i]}, got {actual[i]}");
            }
        }

        private static float[] Run(Layer3Channel channel) =>
            Decode(Build(false, Mono, 0, Layer3Block.Long, new[] { channel }, 6, twentyFourKhz: true));
    }
}
