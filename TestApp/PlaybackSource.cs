using System;
using NAudio.Wave;

namespace TestApp
{
    /// <summary>
    /// Feeds a decoder's output to the player. Reads (on the audio thread) and seeks (on the UI
    /// thread) share a lock, so the decoders never see both at once. Also applies the volume and
    /// measures the decoder's own output level, before the volume.
    /// </summary>
    internal sealed class PlaybackSource : ISampleProvider, IDisposable
    {
        private readonly object sync = new object();
        private readonly WaveStream stream;
        private readonly ISampleProvider samples;
        private float peak;
        private long overFullScale;

        public PlaybackSource(WaveStream stream)
        {
            this.stream = stream;
            samples = stream.ToSampleProvider();
        }

        public WaveFormat WaveFormat => samples.WaveFormat;

        /// <summary>The format the decoder itself produces.</summary>
        public WaveFormat DecoderFormat => stream.WaveFormat;

        /// <summary>Linear gain applied after metering, 0 to 1.</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>Set once the decoder has nothing more to give; cleared by a seek.</summary>
        public bool EndReached { get; private set; }

        /// <summary>Decoded samples beyond ±1.0 since the file was opened (before the volume).</summary>
        public long OverFullScale
        {
            get { lock (sync) return overFullScale; }
        }

        public int Read(Span<float> buffer)
        {
            lock (sync)
            {
                var read = samples.Read(buffer);
                if (read == 0)
                {
                    EndReached = true;
                    return 0;
                }

                var max = peak;
                var volume = Volume;
                for (var i = 0; i < read; i++)
                {
                    var abs = Math.Abs(buffer[i]);
                    if (abs > max) max = abs;
                    if (abs > 1f) overFullScale++;
                    buffer[i] *= volume;
                }
                peak = max;
                return read;
            }
        }

        public TimeSpan Position
        {
            get
            {
                lock (sync)
                {
                    return TimeSpan.FromSeconds((double)stream.Position / stream.WaveFormat.AverageBytesPerSecond);
                }
            }
        }

        public TimeSpan? TotalTime
        {
            get { lock (sync) return Decoders.TotalTime(stream); }
        }

        public void Seek(TimeSpan time)
        {
            lock (sync)
            {
                var format = stream.WaveFormat;
                var position = (long)(time.TotalSeconds * format.AverageBytesPerSecond);
                position -= position % format.BlockAlign;
                var length = stream.Length;
                if (length > 0 && position > length) position = length - length % format.BlockAlign;
                if (position < 0) position = 0;
                stream.Position = position;
                EndReached = false;
            }
        }

        /// <summary>The highest absolute sample level since the last call.</summary>
        public float TakePeak()
        {
            lock (sync)
            {
                var result = peak;
                peak = 0;
                return result;
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                stream.Dispose();
            }
        }
    }
}
