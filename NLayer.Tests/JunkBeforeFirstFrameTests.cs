using System;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// Bytes between an ID3 tag and the first real frame (padding, a broken tag, leftovers of an edit)
    /// can happen to look like an MPEG frame header. Taking one of those as the first frame gave the
    /// stream that header's format, and decoding it ended playback before any audio: such files read
    /// as empty.
    /// </summary>
    public class JunkBeforeFirstFrameTests
    {
        // Layer I headers (48 kHz, 288 kbps) found in the junk ahead of the audio in two real files, which then
        // decoded to nothing. Neither is followed by another frame where its length says one should start.
        [Theory]
        [InlineData("FFFF954D", 158)]
        [InlineData("FFFF95C8", 100)]
        public void A_header_in_junk_before_the_audio_is_not_taken_as_the_first_frame(string fakeHeader, int at)
        {
            var audio = RealMp3.WithoutInfoFrame(RealMp3.Load(RealMp3.Stereo48k32));
            var junk = new byte[408];
            Convert.FromHexString(fakeHeader).CopyTo(junk, at);
            var data = new byte[junk.Length + audio.Length];
            junk.CopyTo(data, 0);
            audio.CopyTo(data, junk.Length);

            var expected = RealMp3.DecodeAll(audio, out var expectedChannels);
            var actual = RealMp3.DecodeAll(data, out var channels);

            Assert.Equal(expectedChannels, channels);
            using (var file = new MpegFile(new System.IO.MemoryStream(data)))
            {
                Assert.Equal(48000, file.SampleRate);
            }
            RealMp3.AssertSamplesEqual(expected, actual, $"fake header {fakeHeader} at {at}");
        }
    }
}
