using System;
using System.Collections.Generic;
using System.IO;
using NAudio.Wave;
using NLayer.NAudioSupport;
using Xunit;

namespace NLayer.Tests
{
    /// <summary>
    /// After the decoder is reset (a seek, a resync), the bit reservoir holds no main data.
    /// A frame whose main data begins further back than what has been written since the
    /// reset must be refused, never decoded from the bytes the ring held before it.
    /// </summary>
    /// <remarks>
    /// Through <see cref="MpegFile"/> such frames only ever fall in a seek's pre-roll, whose
    /// output is discarded, so this drives the frame decoder directly.
    /// </remarks>
    public class BitReservoirResetTests
    {
        private const int Skip = 7; // frames jumped over after the reset, as a seek would

        [Theory]
        [InlineData(RealMp3.Stereo48k32)]
        [InlineData(RealMp3.Mono24k8)]
        public void After_a_reset_no_frame_is_decoded_from_bytes_written_before_it(string fileName)
        {
            var frames = ReadFrames(RealMp3.WithoutInfoFrame(RealMp3.Load(fileName)));
            var format = new WaveFormat(frames[0].SampleRate, 16, frames[0].ChannelMode == ChannelMode.Mono ? 1 : 2);
            var buffer = new byte[9216];

            var sequential = new List<byte[]>();
            using (var decoder = new Mp3FrameDecompressor(format))
            {
                foreach (var frame in frames)
                {
                    sequential.Add(buffer.AsSpan(0, decoder.DecompressFrame(frame, buffer, 0)).ToArray());
                }
            }

            for (var resetAfter = 1; resetAfter + Skip < frames.Count; resetAfter++)
            {
                using var decoder = new Mp3FrameDecompressor(format);
                for (var i = 0; i < resetAfter; i++) decoder.DecompressFrame(frames[i], buffer, 0);
                decoder.Reset();

                // Frames are refused (no output) until one's main data lies wholly after the
                // reset. That first one lacks the previous frame's IMDCT overlap, and the
                // synthesis filterbank carries its error up to 480 samples into the next frame
                // (all but one block of an MPEG-2 frame), so from the third frame accepted on,
                // every frame must decode exactly as it does sequentially.
                var accepted = 0;
                for (var i = resetAfter + Skip; i < frames.Count && accepted < 6; i++)
                {
                    var bytes = decoder.DecompressFrame(frames[i], buffer, 0);
                    if (bytes == 0)
                    {
                        Assert.True(accepted == 0, $"frame {i} refused after frames had been accepted");
                        continue;
                    }
                    if (++accepted >= 3)
                    {
                        Assert.True(sequential[i].AsSpan().SequenceEqual(buffer.AsSpan(0, bytes)),
                            $"reset after frame {resetAfter}, resumed at frame {resetAfter + Skip}: frame {i} differs from a sequential decode");
                    }
                }
            }
        }

        [Theory]
        [InlineData(RealMp3.Stereo48k32)]
        [InlineData(RealMp3.Mono24k8)]
        public void After_a_reset_each_frame_is_accepted_as_soon_as_its_main_data_has_arrived(string fileName)
        {
            // A refused frame used to throw away the bytes buffered so far, so the frames after it looked short of
            // data too and went on being refused long after their main data had arrived. That made seeks into VBR
            // music land on the wrong audio whenever the pre-roll was shorter than such a run.
            var frames = ReadFrames(RealMp3.WithoutInfoFrame(RealMp3.Load(fileName)));
            var format = new WaveFormat(frames[0].SampleRate, 16, frames[0].ChannelMode == ChannelMode.Mono ? 1 : 2);
            var buffer = new byte[9216];

            for (var resetAfter = 1; resetAfter + Skip < frames.Count; resetAfter++)
            {
                using var decoder = new Mp3FrameDecompressor(format);
                for (var i = 0; i < resetAfter; i++) decoder.DecompressFrame(frames[i], buffer, 0);
                decoder.Reset();

                var bytesSinceReset = 0;
                for (var i = resetAfter + Skip; i < frames.Count && i < resetAfter + Skip + 16; i++)
                {
                    var expected = MainDataBegin(frames[i]) <= bytesSinceReset;
                    var accepted = decoder.DecompressFrame(frames[i], buffer, 0) > 0;
                    Assert.True(expected == accepted,
                        $"reset after frame {resetAfter}, resumed at frame {resetAfter + Skip}: frame {i} " +
                        $"(main_data_begin {MainDataBegin(frames[i])}, {bytesSinceReset} bytes since the reset) was " +
                        (accepted ? "accepted" : "refused"));
                    bytesSinceReset += MainDataBytes(frames[i]);
                }
            }
        }

        private static int SideInfoOffset(Mp3Frame frame) => frame.CrcPresent ? 6 : 4;

        private static int MainDataBegin(Mp3Frame frame)
        {
            var o = SideInfoOffset(frame);
            return frame.MpegVersion == NAudio.Wave.MpegVersion.Version1
                ? (frame.RawData![o] << 1) | (frame.RawData[o + 1] >> 7)
                : frame.RawData![o];
        }

        private static int MainDataBytes(Mp3Frame frame)
        {
            var mono = frame.ChannelMode == ChannelMode.Mono;
            var sideInfo = frame.MpegVersion == NAudio.Wave.MpegVersion.Version1 ? (mono ? 17 : 32) : (mono ? 9 : 17);
            return frame.FrameLength - SideInfoOffset(frame) - sideInfo;
        }

        private static List<Mp3Frame> ReadFrames(byte[] data)
        {
            var frames = new List<Mp3Frame>();
            using var stream = new MemoryStream(data);
            Mp3Frame? frame;
            while ((frame = Mp3Frame.LoadFromStream(stream)) != null) frames.Add(frame);
            return frames;
        }
    }
}
