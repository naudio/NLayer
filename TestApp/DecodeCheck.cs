using System;
using System.Diagnostics;
using System.Threading;
using NAudio.Wave;

namespace TestApp
{
    /// <summary>
    /// Decodes a whole file with one decoder, as fast as it will go, and reports the speed and
    /// what came out: a decoder that throws, produces NaNs or stops early shows up here without
    /// having to listen to the whole file.
    /// </summary>
    internal static class DecodeCheck
    {
        public static string Run(DecoderKind kind, string path, CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            long samples = 0, overFullScale = 0, notFinite = 0;
            float peak = 0;
            WaveFormat format = null;
            Exception error = null;

            try
            {
                using var stream = Decoders.Open(kind, path);
                format = stream.WaveFormat;
                var provider = stream.ToSampleProvider();
                var buffer = new float[provider.WaveFormat.SampleRate * provider.WaveFormat.Channels];
                int read;
                while ((read = provider.Read(buffer)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (var i = 0; i < read; i++)
                    {
                        var sample = buffer[i];
                        if (!float.IsFinite(sample))
                        {
                            notFinite++;
                            continue;
                        }
                        var abs = Math.Abs(sample);
                        if (abs > peak) peak = abs;
                        if (abs > 1f) overFullScale++;
                    }
                    samples += read;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = ex;
            }
            stopwatch.Stop();

            var title = $"Full decode, {Decoders.DisplayName(kind)}";
            if (format == null)
            {
                return $"{title}:{Environment.NewLine}  could not open the file: {error?.GetType().Name}: {error?.Message}";
            }

            var audio = TimeSpan.FromSeconds((double)samples / format.Channels / format.SampleRate);
            var speed = stopwatch.Elapsed.TotalSeconds > 0 ? audio.TotalSeconds / stopwatch.Elapsed.TotalSeconds : 0;
            var lines = new[]
            {
                $"{title}:",
                $"  Output:        {Decoders.Describe(format)}",
                $"  Decoded:       {Decoders.Format(audio)} ({samples / format.Channels:N0} samples per channel) in {stopwatch.Elapsed.TotalSeconds:F2} s, {speed:F0}x real time",
                $"  Peak:          {Level(peak)}",
                $"  Over ±1.0:     {overFullScale:N0} samples{(overFullScale > 0 ? " (common on loud masters; a burst of them points at a decoding error)" : "")}",
                $"  NaN/infinite:  {notFinite:N0}",
                error == null ? "  Errors:        none" : $"  Error:         {error.GetType().Name} after {Decoders.Format(audio)}: {error.Message}",
            };
            return string.Join(Environment.NewLine, lines);
        }

        public static string Level(float peak) =>
            peak <= 0 ? "silence" : $"{20 * Math.Log10(peak):F1} dBFS ({peak:F3})";
    }
}
