using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NAudio.Wave;

namespace TestApp
{
    /// <summary>
    /// Walks every frame header in an MP3 file (with NAudio's frame reader, independently of the
    /// decoders) and reports what the file contains: tags, VBR header, encoder, formats, bitrates
    /// and stereo modes, and any bytes between frames that didn't belong to one.
    /// </summary>
    internal static class Mp3FileScanner
    {
        private static readonly string[] EncoderSignatures = { "LAME", "Lavc", "Lavf", "GOGO", "L3.99" };

        public static string Scan(string path, CancellationToken cancellationToken)
        {
            var sb = new StringBuilder();
            var file = new FileInfo(path);
            sb.AppendLine($"File:            {file.Name}");
            sb.AppendLine($"Folder:          {file.DirectoryName}");
            sb.AppendLine($"Size:            {file.Length:N0} bytes");

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);

            var hasId3v2 = Id3v2Tag.TrySkipTag(fs);
            var audioStart = fs.Position;
            var hasId3v1 = HasId3v1(fs);
            var audioEnd = fs.Length - (hasId3v1 ? 128 : 0);
            sb.AppendLine($"Tags:            ID3v2 {(hasId3v2 ? $"yes ({audioStart:N0} bytes)" : "no")}, ID3v1 {(hasId3v1 ? "yes" : "no")}");

            fs.Position = audioStart;
            var first = Mp3Frame.LoadFromStream(fs, true);
            if (first == null)
            {
                sb.AppendLine();
                sb.AppendLine("No MPEG audio frames found.");
                return sb.ToString();
            }

            var xing = XingHeader.LoadXingHeader(first);
            var encoder = FindEncoder(first.RawData);
            if (xing != null)
            {
                var kind = ContainsAscii(first.RawData, "Info") ? "Info (CBR)" : "Xing (VBR)";
                sb.AppendLine($"VBR header:      {kind}, {xing.Frames:N0} frames, {xing.Bytes:N0} bytes");
            }
            else
            {
                sb.AppendLine("VBR header:      none");
            }
            sb.AppendLine($"Encoder:         {encoder ?? "unknown"}");

            var stats = new FrameStats();
            if (first.FileOffset > audioStart) stats.Gap(first.FileOffset - audioStart);
            var expectedOffset = first.FileOffset + first.FrameLength;
            if (xing == null) stats.Add(first);

            Mp3Frame frame;
            while ((frame = Mp3Frame.LoadFromStream(fs, false)) != null)
            {
                if (frame.FileOffset >= audioEnd) break;
                if (frame.FileOffset != expectedOffset) stats.Gap(frame.FileOffset - expectedOffset);
                if (frame.FileOffset + frame.FrameLength > audioEnd) stats.Truncated = true;
                stats.Add(frame);
                expectedOffset = frame.FileOffset + frame.FrameLength;
                if ((stats.Frames & 0xFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            }

            sb.AppendLine();
            stats.AppendTo(sb);
            return sb.ToString();
        }

        private static bool HasId3v1(Stream fs)
        {
            if (fs.Length < 128) return false;
            var position = fs.Position;
            fs.Position = fs.Length - 128;
            var tag = new byte[3];
            var read = fs.Read(tag, 0, 3);
            fs.Position = position;
            return read == 3 && tag[0] == 'T' && tag[1] == 'A' && tag[2] == 'G';
        }

        private static string FindEncoder(byte[] data)
        {
            if (data == null) return null;
            foreach (var signature in EncoderSignatures)
            {
                var index = IndexOfAscii(data, signature);
                if (index < 0) continue;
                var end = index;
                while (end < data.Length && end - index < 20 && data[end] >= 0x20 && data[end] < 0x7F) end++;
                return Encoding.ASCII.GetString(data, index, end - index).Trim();
            }
            return null;
        }

        private static bool ContainsAscii(byte[] data, string text) => data != null && IndexOfAscii(data, text) >= 0;

        private static int IndexOfAscii(byte[] data, string text)
        {
            var pattern = Encoding.ASCII.GetBytes(text);
            return data.AsSpan().IndexOf(pattern);
        }

        private sealed class FrameStats
        {
            private readonly SortedDictionary<string, int> formats = new SortedDictionary<string, int>();
            private readonly SortedDictionary<string, int> channelModes = new SortedDictionary<string, int>();
            private readonly SortedDictionary<int, int> bitrates = new SortedDictionary<int, int>();
            private long totalSamples;
            private long audioBytes;
            private int sampleRate;
            private int gaps;
            private long gapBytes;
            private int crcFrames;

            public int Frames { get; private set; }

            public bool Truncated { get; set; }

            public void Gap(long bytes)
            {
                gaps++;
                gapBytes += bytes;
            }

            public void Add(Mp3Frame frame)
            {
                Frames++;
                totalSamples += frame.SampleCount;
                audioBytes += frame.FrameLength;
                if (sampleRate == 0) sampleRate = frame.SampleRate;
                if (frame.CrcPresent) crcFrames++;
                Increment(formats, $"{Version(frame.MpegVersion)} {Layer(frame.MpegLayer)}, {frame.SampleRate} Hz");
                Increment(channelModes, DescribeChannelMode(frame));
                bitrates.TryGetValue(frame.BitRate, out var count);
                bitrates[frame.BitRate] = count + 1;
            }

            public void AppendTo(StringBuilder sb)
            {
                if (Frames == 0)
                {
                    sb.AppendLine("No audio frames after the VBR header.");
                    return;
                }

                var duration = TimeSpan.FromSeconds((double)totalSamples / sampleRate);
                sb.AppendLine($"Format:          {string.Join("; ", formats.Select(f => formats.Count == 1 ? f.Key : $"{f.Key} ({f.Value:N0} frames)"))}");
                if (formats.Count > 1) sb.AppendLine("                 ^ more than one format: the file is probably damaged or concatenated");
                sb.AppendLine($"Frames:          {Frames:N0} ({totalSamples:N0} samples, {Decoders.Format(duration)} before encoder delay/padding)");

                var average = audioBytes * 8 / duration.TotalSeconds / 1000;
                if (bitrates.Count == 1)
                {
                    sb.AppendLine($"Bitrate:         CBR {bitrates.Keys.First() / 1000} kbps");
                }
                else
                {
                    sb.AppendLine($"Bitrate:         VBR {bitrates.Keys.First() / 1000}-{bitrates.Keys.Last() / 1000} kbps, average {average:F0} kbps");
                    sb.AppendLine($"                 {string.Join(", ", bitrates.Select(b => $"{b.Key / 1000}k: {Percent(b.Value)}"))}");
                }

                sb.AppendLine("Channel modes:   " + string.Join(Environment.NewLine + "                 ",
                    channelModes.Select(m => $"{m.Key}: {m.Value:N0} frames ({Percent(m.Value)})")));
                sb.AppendLine($"CRC:             {(crcFrames == 0 ? "none" : $"{crcFrames:N0} frames")}");
                sb.AppendLine(gaps == 0
                    ? "Sync:            every frame follows the previous one"
                    : $"Sync:            {gaps:N0} gap(s), {gapBytes:N0} bytes outside frames");
                if (Truncated) sb.AppendLine("                 last frame is truncated");
            }

            private string Percent(int count) => $"{100.0 * count / Frames:F1}%";

            private static void Increment(IDictionary<string, int> counts, string key)
            {
                counts.TryGetValue(key, out var count);
                counts[key] = count + 1;
            }

            private static string Version(MpegVersion version) => version switch
            {
                MpegVersion.Version1 => "MPEG-1",
                MpegVersion.Version2 => "MPEG-2",
                MpegVersion.Version25 => "MPEG-2.5",
                _ => "MPEG (reserved version)",
            };

            private static string Layer(MpegLayer layer) => layer switch
            {
                MpegLayer.Layer1 => "Layer I",
                MpegLayer.Layer2 => "Layer II",
                MpegLayer.Layer3 => "Layer III",
                _ => "reserved layer",
            };

            // For Layer III joint stereo the mode extension says which stereo tools the frame uses:
            // bit 1 is mid/side, bit 0 is intensity stereo.
            private static string DescribeChannelMode(Mp3Frame frame) => frame.ChannelMode switch
            {
                NAudio.Wave.ChannelMode.Stereo => "Stereo",
                NAudio.Wave.ChannelMode.DualChannel => "Dual channel",
                NAudio.Wave.ChannelMode.Mono => "Mono",
                NAudio.Wave.ChannelMode.JointStereo when frame.MpegLayer == MpegLayer.Layer3 => frame.ChannelExtension switch
                {
                    0 => "Joint stereo, plain L/R",
                    1 => "Joint stereo, intensity",
                    2 => "Joint stereo, mid/side",
                    _ => "Joint stereo, mid/side + intensity",
                },
                _ => "Joint stereo",
            };
        }
    }
}
