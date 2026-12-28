using System;
using System.Collections.Generic;
using System.IO;

namespace NLayer.Tests
{
    internal enum Layer3Block { Long, Short, Mixed }

    /// <summary>
    /// One channel of a hand-built Layer III granule. Spectral values are 0 or 1.
    /// By default they are all coded in the count1 region with table B
    /// (big_values = 0), so a fixture can place energy on exact lines without a
    /// full Huffman encoder. <see cref="BigValues"/> optionally codes the first
    /// lines as big_values pairs with table 0 (all zero) or table 1.
    /// </summary>
    internal sealed class Layer3Channel
    {
        public int[] Lines { get; } = new int[576];
        public int GlobalGain { get; set; } = 190;

        /// <summary>4 bits for MPEG-1, 9 bits for MPEG-2.</summary>
        public int ScalefacCompress { get; set; }

        /// <summary>The scalefactor (part 2) bits, in bitstream order.</summary>
        public List<(int value, int bits)> Scalefactors { get; } = new List<(int value, int bits)>();

        public int[] SubblockGain { get; } = new int[3];

        /// <summary>Number of big_values pairs (lines 0 to 2 * BigValues - 1).</summary>
        public int BigValues { get; set; }

        /// <summary>table_select per region: 0 or 1 (three for long blocks, two otherwise).</summary>
        public int[] TableSelect { get; } = new int[3];

        /// <summary>
        /// The first line of big_values region 1 (and region 2, for long blocks)
        /// that the encoder assumes. Short blocks carry no region information.
        /// </summary>
        public int Region1Start { get; set; } = 576;
        public int Region2Start { get; set; } = 576;

        public Layer3Channel Clone()
        {
            var c = new Layer3Channel
            {
                GlobalGain = GlobalGain, ScalefacCompress = ScalefacCompress, BigValues = BigValues,
                Region1Start = Region1Start, Region2Start = Region2Start,
            };
            Array.Copy(TableSelect, c.TableSelect, 3);
            Array.Copy(Lines, c.Lines, Lines.Length);
            c.Scalefactors.AddRange(Scalefactors);
            Array.Copy(SubblockGain, c.SubblockGain, 3);
            return c;
        }

        public void Fill(int start, int count)
        {
            for (var i = 0; i < count; i++) Lines[start + i] = 1;
        }

        public void AddScalefactors(int count, int bits, int value = 0)
        {
            for (var i = 0; i < count; i++) Scalefactors.Add((value, bits));
        }
    }

    /// <summary>
    /// Builds Layer III streams by hand: MPEG-1 at 44.1 kHz / 320 kbps, MPEG-2
    /// at 22.05 or 24 kHz / 160 kbps or MPEG-2.5 at 8 kHz / 64 kbps, mono or stereo, with
    /// long, short or mixed blocks.
    /// Every frame is identical, and each MPEG-1 frame repeats the same content
    /// in both granules.
    /// </summary>
    internal static class Layer3Fixture
    {
        // Scalefactor band edges (ISO 11172-3 table B.8, ISO 13818-3 table B.2).
        public static readonly int[] Mpeg1LongBands = { 0, 4, 8, 12, 16, 20, 24, 30, 36, 44, 52, 62, 74, 90, 110, 134, 162, 196, 238, 288, 342, 418, 576 };
        public static readonly int[] Mpeg1ShortBands = { 0, 4, 8, 12, 16, 22, 30, 40, 52, 66, 84, 106, 136, 192 };
        public static readonly int[] Mpeg2LongBands = { 0, 6, 12, 18, 24, 30, 36, 44, 54, 66, 80, 96, 116, 140, 168, 200, 238, 284, 336, 396, 464, 522, 576 };
        public static readonly int[] Mpeg2ShortBands = { 0, 4, 8, 12, 18, 24, 32, 42, 56, 74, 100, 132, 174, 192 };
        public static readonly int[] Mpeg25EightKhzLongBands = { 0, 12, 24, 36, 48, 60, 72, 88, 108, 132, 160, 192, 232, 280, 336, 400, 476, 566, 568, 570, 572, 574, 576 };
        public static readonly int[] Mpeg25EightKhzShortBands = { 0, 8, 16, 24, 36, 52, 72, 96, 124, 160, 162, 164, 166, 192 };

        /// <summary>First line of window <paramref name="window"/> of a short band.</summary>
        public static int ShortCellStart(int[] shortBands, int band, int window) =>
            shortBands[band] * 3 + window * (shortBands[band + 1] - shortBands[band]);

        public static int ShortCellWidth(int[] shortBands, int band) => shortBands[band + 1] - shortBands[band];

        /// <summary>Channel mode bits: 00 stereo, 01 joint stereo, 11 mono.</summary>
        public const int Stereo = 0b00, JointStereo = 0b01, Mono = 0b11;

        /// <param name="eightKhz">MPEG-2.5 at 8 kHz instead of MPEG-2 at 22.05 kHz (ignored for MPEG-1).</param>
        /// <param name="twentyFourKhz">MPEG-2 at 24 kHz instead of 22.05 kHz (ignored for MPEG-1 and MPEG-2.5).</param>
        public static byte[] Build(bool mpeg1, int channelMode, int modeExtension, Layer3Block block,
                                   Layer3Channel[] channels, int frameCount, bool eightKhz = false,
                                   bool twentyFourKhz = false)
        {
            eightKhz &= !mpeg1;
            twentyFourKhz &= !mpeg1 && !eightKhz;
            var sampleRate = mpeg1 ? 44100 : eightKhz ? 8000 : twentyFourKhz ? 24000 : 22050;
            var bitrate = mpeg1 ? 320000 : eightKhz ? 64000 : 160000;
            var frameLength = (mpeg1 ? 144 : 72) * bitrate / sampleRate;
            var granules = mpeg1 ? 2 : 1;

            var main = new BitWriter[channels.Length];
            for (var ch = 0; ch < channels.Length; ch++)
            {
                main[ch] = new BitWriter();
                foreach (var (value, bits) in channels[ch].Scalefactors) main[ch].Write(value, bits);
                BigValuePairs(channels[ch], main[ch]);
                Count1(channels[ch].Lines, 2 * channels[ch].BigValues, main[ch]);
            }

            var frame = new BitWriter();

            // Header: sync, version (MPEG-1, MPEG-2 or MPEG-2.5), Layer III, no CRC,
            // bitrate index, sample rate index, no padding, private 0, mode, mode
            // extension, 0000.
            frame.Write(mpeg1 ? 0xFFFB : eightKhz ? 0xFFE3 : 0xFFF3, 16);
            frame.Write(eightKhz ? 8 : 14, 4);
            frame.Write(eightKhz ? 2 : twentyFourKhz ? 1 : 0, 2);
            frame.Write(0, 2);
            frame.Write(channelMode, 2);
            frame.Write(modeExtension, 2);
            frame.Write(0, 4);

            // Side info.
            frame.Write(0, mpeg1 ? 9 : 8); // main_data_begin
            frame.Write(0, mpeg1 ? (channels.Length == 1 ? 5 : 3) : (channels.Length == 1 ? 1 : 2));
            if (mpeg1) frame.Write(0, 4 * channels.Length); // scfsi
            for (var gr = 0; gr < granules; gr++)
            {
                for (var ch = 0; ch < channels.Length; ch++)
                {
                    var c = channels[ch];
                    frame.Write(main[ch].BitCount, 12);           // part2_3_length
                    frame.Write(c.BigValues, 9);
                    frame.Write(c.GlobalGain, 8);
                    frame.Write(c.ScalefacCompress, mpeg1 ? 4 : 9);
                    if (block == Layer3Block.Long)
                    {
                        if (c.BigValues != 0) throw new NotSupportedException("big_values with long blocks");
                        frame.Write(0, 1);                        // window_switching_flag
                        frame.Write(0, 15);                       // table_select x 3
                        frame.Write(0, 4);                        // region0_count
                        frame.Write(0, 3);                        // region1_count
                    }
                    else
                    {
                        frame.Write(1, 1);                        // window_switching_flag
                        frame.Write(2, 2);                        // block_type: short
                        frame.Write(block == Layer3Block.Mixed ? 1 : 0, 1);
                        frame.Write(c.TableSelect[0], 5);
                        frame.Write(c.TableSelect[1], 5);
                        foreach (var g in c.SubblockGain) frame.Write(g, 3);
                    }
                    if (mpeg1) frame.Write(0, 1);                 // preflag
                    frame.Write(0, 1);                            // scalefac_scale
                    frame.Write(1, 1);                            // count1table_select: table B
                }
            }

            for (var gr = 0; gr < granules; gr++)
            {
                foreach (var m in main) frame.Append(m);
            }

            var one = frame.ToArray(frameLength);
            var data = new byte[one.Length * frameCount];
            for (var i = 0; i < frameCount; i++)
            {
                Array.Copy(one, 0, data, i * one.Length, one.Length);
            }
            return data;
        }

        /// <summary>
        /// Codes the big_values pairs. Table 0 codes only zeros, with no bits. Table 1
        /// (ISO 11172-3 table B.7) codes (0,0) as 1, (1,0) as 01, (0,1) as 001 and
        /// (1,1) as 000, each followed by a sign bit (0 = positive) per non-zero value.
        /// </summary>
        private static void BigValuePairs(Layer3Channel c, BitWriter bw)
        {
            for (var i = 0; i < 2 * c.BigValues; i += 2)
            {
                var region = i < c.Region1Start ? 0 : i < c.Region2Start ? 1 : 2;
                int x = c.Lines[i], y = c.Lines[i + 1];
                switch (c.TableSelect[region])
                {
                    case 0:
                        if (x != 0 || y != 0) throw new ArgumentException($"table 0 cannot code line {i} or {i + 1}");
                        break;
                    case 1:
                        if ((x | y) > 1) throw new ArgumentException("table 1 values must be 0 or 1");
                        if (x == 0 && y == 0) bw.Write(0b1, 1);
                        else if (x == 1 && y == 0) bw.Write(0b01, 2);
                        else if (x == 0 && y == 1) bw.Write(0b001, 3);
                        else bw.Write(0b000, 3);
                        bw.Write(0, x + y);
                        break;
                    default:
                        throw new NotSupportedException($"table {c.TableSelect[region]}");
                }
            }
        }

        /// <summary>
        /// Codes 0/1 values from <paramref name="start"/> as count1 table B quads up to
        /// the last non-zero line. Table B is a fixed 4-bit code (15 - vwxy), followed
        /// by a sign bit (0 = positive) for each non-zero value.
        /// </summary>
        private static void Count1(int[] lines, int start, BitWriter bw)
        {
            var last = Array.FindLastIndex(lines, v => v != 0);
            for (var i = start; i <= last; i += 4)
            {
                var code = 0;
                var nonZero = 0;
                for (var k = 0; k < 4; k++)
                {
                    var v = lines[i + k];
                    if (v != 0 && v != 1) throw new ArgumentException("count1 values must be 0 or 1");
                    code = (code << 1) | v;
                    nonZero += v;
                }
                bw.Write(15 - code, 4);
                bw.Write(0, nonZero);
            }
        }

        public static float[] Decode(byte[] mp3)
        {
            using var file = new MpegFile(new MemoryStream(mp3));
            var samples = new List<float>();
            var buffer = new float[4608];
            int read;
            while ((read = file.ReadSamples(buffer, 0, buffer.Length)) > 0)
            {
                for (var i = 0; i < read; i++) samples.Add(buffer[i]);
            }
            return samples.ToArray();
        }

        public static double Rms(float[] samples)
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
