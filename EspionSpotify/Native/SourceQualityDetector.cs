using System;
using NAudio.Dsp;
using NAudio.Wave;

namespace EspionSpotify.Native
{
    /// <summary>
    /// Result of inspecting a recorded (PCM) capture for a lossy-encoder low-pass "cliff".
    /// The capture is always PCM, so the only way to know whether Spotify streamed a lossless
    /// track (full-band) or a lossy one (cut off below Nyquist) is to measure the spectrum:
    /// lossy codecs apply a brick-wall low-pass whose cut-off frequency betrays the bitrate.
    /// Mirrors the WPF QualityAnalyzer so the two agree.
    /// </summary>
    public sealed class SourceQuality
    {
        /// <summary>True when the source reached (close to) Nyquist, i.e. a genuine lossless stream.</summary>
        public bool IsLossless { get; set; }
        /// <summary>True when a lossy low-pass cliff was detected.</summary>
        public bool IsLossy => !IsLossless;
        /// <summary>
        /// Estimated source bitrate in kbps (128 / 192 / 256 / 320) from the cut-off position,
        /// when the source is lossy. Null when lossless or when the cut-off could not be measured.
        /// </summary>
        public int? EstimatedKbps { get; set; }
        /// <summary>Measured low-pass cut-off in Hz (Nyquist when full-band).</summary>
        public double CutoffHz { get; set; }
        /// <summary>True when the file was too short / silent to analyze; callers must treat it as "unknown".</summary>
        public bool Unknown { get; set; }
    }

    /// <summary>
    /// Spectral lossy/lossless detector for the recorded PCM capture. Reads a capped chunk of the
    /// WAV (fast - a few hundred FFT frames), averages the power spectrum, and looks for the
    /// brick-wall cliff a lossy low-pass leaves. Same thresholds as the WPF analyzer so the verdict
    /// matches the Analyze tab.
    /// </summary>
    public static class SourceQualityDetector
    {
        private const int FftSize = 4096;
        private const int FftM = 12; // 2^12 == 4096
        private const int MaxFrames = 512; // ~10 s at 48 kHz with 50 % overlap - plenty, fast
        private const double DeadDepthDb = 25.0;
        private const double AboveDeadDb = -55.0;

        public static SourceQuality Detect(string wavPath)
        {
            try
            {
                using (var reader = new WaveFileReader(wavPath))
                {
                    var wf = reader.WaveFormat;
                    var sr = wf.SampleRate;
                    var channels = Math.Max(1, wf.Channels);
                    var blockAlign = wf.BlockAlign; // bytes per frame (all channels)
                    var isFloat32 = wf.BitsPerSample == 32;
                    var isPcm16 = wf.BitsPerSample == 16;

                    // Cap the number of mono samples we analyze (keeps this cheap on long tracks).
                    var maxSamples = Math.Min(reader.SampleCount, (long)(MaxFrames * 2 * FftSize));
                    if (maxSamples < FftSize) return new SourceQuality { Unknown = true };

                    // Downmix to mono as we read (32-bit float or 16-bit PCM).
                    var mono = new float[maxSamples];
                    var buffer = new byte[Math.Max(wf.AverageBytesPerSecond, 8192)];
                    var read = 0L;
                    int i = 0;
                    while (i < mono.Length && (read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        var framesInBlock = read / blockAlign;
                        var sppb = wf.BitsPerSample / 8;
                        for (var f = 0; f < framesInBlock && i < mono.Length; f++)
                        {
                            float sum = 0f;
                            var baseOff = f * blockAlign;
                            for (var c = 0; c < channels; c++)
                            {
                                var o = baseOff + c * sppb;
                                sum += isFloat32
                                    ? BitConverter.ToSingle(buffer, o)
                                    : (isPcm16 ? BitConverter.ToInt16(buffer, o) / 32768.0f : BitConverter.ToSingle(buffer, o));
                            }
                            mono[i++] = sum / channels;
                        }
                    }
                    if (i < FftSize) return new SourceQuality { Unknown = true };
                    if (i < mono.Length) Array.Resize(ref mono, i);

                    return Analyze(mono, sr);
                }
            }
            catch
            {
                return new SourceQuality { Unknown = true };
            }
        }

        private static SourceQuality Analyze(float[] samples, int sampleRate)
        {
            var bins = FftSize / 2;
            var nyquist = sampleRate / 2.0;
            var window = Hann(FftSize);
            var accum = new double[bins];
            var fft = new Complex[FftSize];
            var hop = FftSize / 2;
            var frames = 0;

            for (var pos = 0; pos + FftSize <= samples.Length; pos += hop)
            {
                if (frames >= MaxFrames) break;

                double energy = 0;
                for (var i = 0; i < FftSize; i++)
                {
                    double s = samples[pos + i];
                    energy += s * s;
                }
                if (Math.Sqrt(energy / FftSize) < 1e-4) continue; // skip near-silent frames

                for (var i = 0; i < FftSize; i++)
                {
                    fft[i].X = (float)(samples[pos + i] * window[i]);
                    fft[i].Y = 0f;
                }
                NAudio.Dsp.FastFourierTransform.FFT(true, FftM, fft);

                for (var i = 0; i < bins; i++)
                {
                    double re = fft[i].X, im = fft[i].Y;
                    accum[i] += Math.Sqrt(re * re + im * im);
                }
                frames++;
            }

            if (frames == 0) return new SourceQuality { Unknown = true };

            var peak = 1e-12;
            for (var i = 0; i < bins; i++)
            {
                accum[i] /= frames;
                if (accum[i] > peak) peak = accum[i];
            }

            var binHz = (double)sampleRate / FftSize;
            var db = new double[bins];
            for (var i = 0; i < bins; i++)
                db[i] = 20.0 * Math.Log10((accum[i] + 1e-12) / peak);

            var cutoff = DetectCutoff(db, binHz, bins, nyquist);
            var isLossless = cutoff >= nyquist - 1000 && nyquist >= 21000;

            return new SourceQuality
            {
                IsLossless = isLossless,
                CutoffHz = cutoff,
                EstimatedKbps = isLossless ? null : KbpsFromCutoff(cutoff, nyquist)
            };
        }

        /// <summary>
        /// Finds the brick-wall cliff: the highest frequency where the level drops at least
        /// DeadDepthDb over a ~2 kHz window into a plateau that is itself dead. Returns Nyquist
        /// when no such cliff exists (full-band / lossless).
        /// </summary>
        private static double DetectCutoff(double[] db, double binHz, int bins, double nyquist)
        {
            var sdb = Smooth(db, 3);
            var pre = HzBins(1500, binHz);
            var gap = HzBins(200, binHz);
            var win = HzBins(2000, binHz);
            var minAbove = HzBins(700, binHz);
            var loBin = HzBins(7000, binHz);

            var cutBin = -1;
            double cBelow = 0, cAbove = 0;
            for (var i = bins - 1 - minAbove; i >= loBin; i--)
            {
                var below = MeanDb(sdb, i - pre, i - gap, bins);
                var above = MeanDb(sdb, i + gap, Math.Min(bins - 1, i + win), bins);
                if (below - above >= DeadDepthDb && above <= AboveDeadDb)
                {
                    cutBin = i; cBelow = below; cAbove = above;
                    break;
                }
            }
            if (cutBin < 0) return nyquist;

            // Place the line at the cliff edge (scan up from in-band to the first bin that drops
            // below the mid-point and STAYS below for a few hundred Hz).
            var mid = (cBelow + cAbove) / 2.0;
            var hold = HzBins(400, binHz);
            var hi = Math.Min(bins - 1, cutBin + win);
            var edge = cutBin;
            for (var k = Math.Max(0, cutBin - pre); k <= hi; k++)
            {
                if (sdb[k] >= mid) continue;
                var stays = true;
                for (var m = k; m < Math.Min(bins, k + hold); m++)
                    if (sdb[m] >= mid) { stays = false; break; }
                if (stays) { edge = k; break; }
            }
            return edge * binHz;
        }

        /// <summary>Map a measured cut-off to the closest standard Spotify lossy bitrate.</summary>
        private static int KbpsFromCutoff(double cutoff, double nyquist)
        {
            if (cutoff >= 20000) return 320;
            if (cutoff >= 18500) return 256;
            if (cutoff >= 17000) return 192;
            if (cutoff >= 15500) return 128;
            return 128;
        }

        private static int HzBins(double hz, double binHz) => Math.Max(1, (int)Math.Round(hz / binHz));

        private static double MeanDb(double[] sdb, int from, int to, int bins)
        {
            if (from < 0) from = 0;
            if (to > bins - 1) to = bins - 1;
            if (to < from) return -120.0;
            double s = 0;
            var c = 0;
            for (var i = from; i <= to; i++) { s += sdb[i]; c++; }
            return c == 0 ? -120.0 : s / c;
        }

        private static double[] Smooth(double[] x, int radius)
        {
            var y = new double[x.Length];
            for (var i = 0; i < x.Length; i++)
            {
                double s = 0;
                var c = 0;
                for (var k = i - radius; k <= i + radius; k++)
                    if (k >= 0 && k < x.Length) { s += x[k]; c++; }
                y[i] = s / c;
            }
            return y;
        }

        private static double[] Hann(int n)
        {
            var w = new double[n];
            for (var i = 0; i < n; i++)
                w[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (n - 1)));
            return w;
        }
    }
}
