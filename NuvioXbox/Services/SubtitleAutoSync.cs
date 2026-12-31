using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LibVLCSharp.Shared;

namespace NuvioXbox.Services
{
    /// <summary>
    /// Automatic alignment for add-on subtitles on Xbox/UWP. A hidden LibVLC
    /// player decodes short audio windows to raw PCM through libvlc audio
    /// callbacks (no external executables needed), then the audio RMS envelope
    /// is correlated with the subtitle activity timeline to estimate constant
    /// offset and optional PAL/NTSC frame-rate stretching.
    /// </summary>
    public static class SubtitleAutoSync
    {
        public sealed class Cue
        {
            public long StartMs { get; set; }
            public long EndMs { get; set; }
        }

        public sealed class Result
        {
            public bool Success { get; set; }
            public long OffsetMs { get; set; }
            public double Scale { get; set; } = 1.0;
            public double InterceptMs { get; set; }
            public bool NeedsRetime { get { return Success && Math.Abs(Scale - 1.0) >= 0.0005; } }
            public double Score { get; set; }
            public double RunnerUpScore { get; set; }
            public string Detail { get; set; } = string.Empty;
        }

        private sealed class WindowPlan
        {
            public long StartMs { get; set; }
            public int LengthMs { get; set; }
            public int Index { get; set; }
        }

        private sealed class WindowData
        {
            public WindowPlan Plan { get; set; }
            public float[] Envelope { get; set; }
        }

        private const int SampleRate = 8000;
        private const int BinMs = 50;
        private const int MaxDelayMs = 300000;
        private const int AudioWindowMs = 18000;
        private const float CaptureRate = 4.0f;

        private static readonly Regex TimingRegex = new Regex(
            @"(?<start>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}|\d{1,2}:\d{2}[,.]\d{1,3})\s*-->\s*(?<end>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}|\d{1,2}:\d{2}[,.]\d{1,3})",
            RegexOptions.Compiled);

        private static readonly double[] CoarseScales = BuildCoarseScales();

        private static double[] BuildCoarseScales()
        {
            var list = new List<double> { 1.0, 0.96, 0.959041, 0.999, 1.001, 1.04, 1.041667, 1.042708 };
            for (double s = 0.92; s <= 1.0801; s += 0.01) list.Add(Math.Round(s, 4));
            return list.Distinct().OrderBy(x => x).ToArray();
        }

        public static List<Cue> ParseSubtitleFile(string path)
        {
            var cues = new List<Cue>();
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return cues;
                string text = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(text)) return cues;
                text = text.Replace("\r\n", "\n").Replace('\r', '\n');

                if (IsAssText(text, path))
                {
                    foreach (var rawLine in text.Split('\n'))
                    {
                        string line = rawLine.Trim();
                        if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                        string rest = line.Substring("Dialogue:".Length).Trim();
                        var parts = rest.Split(',');
                        if (parts.Length < 3) continue;
                        long start = ParseTimestamp(parts[1]);
                        long end = ParseTimestamp(parts[2]);
                        if (start >= 0 && end > start)
                            cues.Add(new Cue { StartMs = start, EndMs = end });
                    }
                }
                else
                {
                    foreach (Match m in TimingRegex.Matches(text))
                    {
                        long start = ParseTimestamp(m.Groups["start"].Value);
                        long end = ParseTimestamp(m.Groups["end"].Value);
                        if (start >= 0 && end > start)
                            cues.Add(new Cue { StartMs = start, EndMs = end });
                    }
                }
            }
            catch
            {
            }
            cues.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
            return cues;
        }

        private static bool IsAssText(string text, string path)
        {
            if (!string.IsNullOrWhiteSpace(path) &&
                (path.EndsWith(".ass", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".ssa", StringComparison.OrdinalIgnoreCase)))
                return true;
            return text.IndexOf("[Script Info]", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   Regex.IsMatch(text, @"(?m)^\s*Dialogue\s*:", RegexOptions.IgnoreCase);
        }

        private static long ParseTimestamp(string raw)
        {
            try
            {
                string value = (raw ?? string.Empty).Trim();
                if (value.Length == 0) return -1;
                int dot = value.IndexOfAny(new[] { ',', '.' });
                string msPart = string.Empty;
                if (dot >= 0)
                {
                    msPart = value.Substring(dot + 1);
                    value = value.Substring(0, dot);
                }
                var parts = value.Split(':');
                long hours = 0, minutes = 0, seconds = 0;
                if (parts.Length == 3)
                {
                    if (!long.TryParse(parts[0], out hours)) return -1;
                    if (!long.TryParse(parts[1], out minutes)) return -1;
                    if (!long.TryParse(parts[2], out seconds)) return -1;
                }
                else if (parts.Length == 2)
                {
                    if (!long.TryParse(parts[0], out minutes)) return -1;
                    if (!long.TryParse(parts[1], out seconds)) return -1;
                }
                else
                {
                    return -1;
                }
                long ms = 0;
                if (!string.IsNullOrEmpty(msPart))
                {
                    msPart = (msPart + "000").Substring(0, 3);
                    if (!long.TryParse(msPart, out ms)) ms = 0;
                }
                return ((hours * 60 + minutes) * 60 + seconds) * 1000 + ms;
            }
            catch
            {
                return -1;
            }
        }

        public static async Task<Result> TryComputeAsync(
            string streamUrl,
            List<Cue> cues,
            long videoDurationMs,
            IDictionary<string, string> requestHeaders,
            CancellationToken cancellationToken)
        {
            var result = new Result();
            if (string.IsNullOrWhiteSpace(streamUrl))
            {
                result.Detail = "no stream URL";
                return result;
            }
            if (cues == null || cues.Count < 8)
            {
                result.Detail = "too few subtitle cues";
                return result;
            }

            long duration = Math.Max(0, videoDurationMs);
            if (duration <= 0)
            {
                foreach (var cue in cues)
                    if (cue != null && cue.EndMs > duration) duration = cue.EndMs;
            }
            var plans = PlanWindows(duration);
            if (plans.Count < 2)
            {
                result.Detail = "video too short for two-window sync";
                return result;
            }

            var windowData = new List<WindowData>();
            var captures = new List<Task<float[]>>();
            foreach (var plan in plans)
            {
                captures.Add(CaptureWindowEnvelopeAsync(
                    streamUrl, plan.StartMs, plan.LengthMs, requestHeaders, cancellationToken));
            }
            float[][] envelopes;
            try
            {
                envelopes = await Task.WhenAll(captures);
            }
            catch (OperationCanceledException)
            {
                result.Detail = "cancelled";
                return result;
            }
            catch (Exception ex)
            {
                result.Detail = "audio capture failed: " + ex.Message;
                P2PDiagnostics.Log("[sub-autosync] " + result.Detail);
                return result;
            }
            for (int i = 0; i < plans.Count; i++)
            {
                float[] env = envelopes[i];
                if (env == null || env.Length < 100)
                {
                    result.Detail = $"not enough audio at {plans[i].StartMs}ms";
                    P2PDiagnostics.Log("[sub-autosync] " + result.Detail);
                    return result;
                }
                windowData.Add(new WindowData { Plan = plans[i], Envelope = env });
                P2PDiagnostics.Log(
                    $"[sub-autosync] audio window#{plans[i].Index} start={plans[i].StartMs}ms bins={env.Length}");
            }

            byte[] subtitleMask = BuildSubtitleMask(cues, duration);
            if (subtitleMask == null || subtitleMask.Length < 100)
            {
                result.Detail = "subtitle timeline empty";
                return result;
            }
            return SearchAndDecide(windowData, subtitleMask);
        }

        private static List<WindowPlan> PlanWindows(long durationMs)
        {
            var plans = new List<WindowPlan>();
            if (durationMs < 30000) return plans;
            int windowMs = AudioWindowMs;
            if (durationMs < windowMs * 3)
                windowMs = (int)Math.Max(5000, durationMs / 3);
            long maxStart = durationMs - windowMs - 2000;
            if (maxStart < 5000) return plans;

            long ClampStart(double fraction)
            {
                long s = (long)(durationMs * fraction);
                if (s < 5000) s = 5000;
                if (s > maxStart) s = maxStart;
                return s;
            }
            long s1 = ClampStart(0.15);
            long s2 = ClampStart(0.60);
            if (s2 - s1 < windowMs)
            {
                s1 = Math.Max(5000, Math.Min(maxStart, durationMs / 10));
                s2 = Math.Max(s1 + windowMs, Math.Min(maxStart, (long)(durationMs * 0.55)));
                if (s2 > maxStart) s2 = maxStart;
                if (s2 - s1 < windowMs / 2) return plans;
            }
            plans.Add(new WindowPlan { StartMs = s1, LengthMs = windowMs, Index = 1 });
            plans.Add(new WindowPlan { StartMs = s2, LengthMs = windowMs, Index = 2 });
            return plans;
        }

        private static async Task<float[]> CaptureWindowEnvelopeAsync(
            string streamUrl,
            long startMs,
            int lengthMs,
            IDictionary<string, string> requestHeaders,
            CancellationToken cancellationToken)
        {
            try { LibVLCSharp.Shared.Core.Initialize(); } catch { }

            return await Task.Run(async () =>
            {
                LibVLC lib = null;
                MediaPlayer mp = null;
                Media media = null;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    lib = new LibVLC("--no-video", "--quiet", "--no-spu", "--no-osd", "--no-video-title-show");
                    mp = new MediaPlayer(lib);
                    mp.SetAudioFormat("S16N", (uint)SampleRate, 1);

                    int targetSamples = (int)Math.Ceiling((lengthMs / 1000.0) * SampleRate / CaptureRate) + 800;
                    var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    object gate = new object();
                    int captured = 0;
                    var ms = new MemoryStream(targetSamples * 2 + 4096);

                    mp.SetAudioCallbacks((data, samplesPtr, count, pts) =>
                    {
                        try
                        {
                            int remaining = targetSamples - Volatile.Read(ref captured);
                            if (remaining <= 0) return;
                            int take = (int)Math.Min((uint)remaining, count);
                            if (take <= 0) return;
                            var buffer = new byte[take * 2];
                            Marshal.Copy(samplesPtr, buffer, 0, buffer.Length);
                            lock (gate)
                            {
                                ms.Write(buffer, 0, buffer.Length);
                                captured += take;
                            }
                            if (captured >= targetSamples) tcs.TrySetResult(true);
                        }
                        catch
                        {
                        }
                    }, null, null, null, null);
                    mp.EndReached += (s, e) => tcs.TrySetResult(true);
                    mp.EncounteredError += (s, e) => tcs.TrySetResult(false);

                    media = new Media(lib, new Uri(streamUrl));
                    media.AddOption(":start-time=" + (startMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
                    media.AddOption(":stop-time=" + ((startMs + lengthMs) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
                    media.AddOption(":network-caching=1000");
                    media.AddOption(":http-reconnect");
                    if (requestHeaders != null)
                    {
                        foreach (var kv in requestHeaders)
                        {
                            if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                            string safe = SanitizeAsciiHeaderValue(kv.Value);
                            if (string.IsNullOrWhiteSpace(safe)) continue;
                            if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase))
                                media.AddOption(":http-user-agent=" + safe);
                            else if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                                media.AddOption(":http-referrer=" + safe);
                        }
                    }

                    using (cancellationToken.Register(() => tcs.TrySetCanceled()))
                    {
                        mp.Play(media);
                        try { mp.SetRate(CaptureRate); } catch { }
                        int timeoutMs = (int)(lengthMs / 1000.0 / CaptureRate * 1000.0) + 15000;
                        var completed = await Task.WhenAny(
                            tcs.Task,
                            Task.Delay(timeoutMs, CancellationToken.None));
                        cancellationToken.ThrowIfCancellationRequested();
                        if (completed != tcs.Task)
                        {
                            // Timed out; use whatever samples arrived.
                        }
                        else
                        {
                            try { await tcs.Task; } catch (OperationCanceledException) { throw; }
                        }
                    }

                    byte[] pcm;
                    lock (gate)
                    {
                        pcm = ms.ToArray();
                    }
                    return BuildEnvelope(pcm);
                }
                finally
                {
                    try { if (mp != null) mp.Stop(); } catch { }
                    try { if (mp != null) mp.Dispose(); } catch { }
                    try { if (media != null) media.Dispose(); } catch { }
                    try { if (lib != null) lib.Dispose(); } catch { }
                }
            });
        }

        private static string SanitizeAsciiHeaderValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
                if (c >= 32 && c <= 126) sb.Append(c);
            return sb.ToString().Trim();
        }

        private static float[] BuildEnvelope(byte[] pcm)
        {
            if (pcm == null || pcm.Length < 4000) return null;
            int samples = pcm.Length / 2;
            int samplesPerBin = (int)Math.Round(SampleRate * (BinMs / 1000.0) / CaptureRate);
            if (samplesPerBin < 1) samplesPerBin = 1;
            int count = samples / samplesPerBin;
            if (count < 100) return null;
            var rms = new double[count];
            double mean = 0;
            for (int bin = 0; bin < count; bin++)
            {
                double sumSq = 0;
                int start = bin * samplesPerBin;
                for (int i = 0; i < samplesPerBin; i++)
                {
                    int byteIndex = (start + i) * 2;
                    short sample = (short)(pcm[byteIndex] | (pcm[byteIndex + 1] << 8));
                    double v = sample / 32768.0;
                    sumSq += v * v;
                }
                rms[bin] = Math.Sqrt(sumSq / samplesPerBin);
                mean += rms[bin];
            }
            mean /= count;
            double normSq = 0;
            for (int i = 0; i < count; i++)
            {
                double d = rms[i] - mean;
                normSq += d * d;
            }
            if (normSq <= 1e-9) return null;
            double norm = Math.Sqrt(normSq);
            var env = new float[count];
            for (int i = 0; i < count; i++) env[i] = (float)((rms[i] - mean) / norm);
            return env;
        }

        private static byte[] BuildSubtitleMask(List<Cue> cues, long durationMs)
        {
            long maxTime = 0;
            foreach (var cue in cues) if (cue != null && cue.EndMs > maxTime) maxTime = cue.EndMs;
            if (durationMs > 0) maxTime = Math.Min(Math.Max(maxTime, durationMs), 6L * 3600 * 1000);
            maxTime = Math.Min(maxTime + MaxDelayMs + 10000, 600000L * BinMs);
            int len = (int)(maxTime / BinMs) + 1;
            if (len < 100) return null;
            var mask = new byte[len];
            foreach (var cue in cues)
            {
                if (cue == null || cue.EndMs <= cue.StartMs) continue;
                int start = (int)(Math.Max(0, cue.StartMs) / BinMs);
                int end = (int)((cue.EndMs + BinMs - 1) / BinMs);
                if (start >= len) continue;
                if (end > len) end = len;
                for (int i = start; i < end; i++) mask[i] = 1;
            }
            return mask;
        }

        private static Result SearchAndDecide(List<WindowData> windowData, byte[] subtitleMask)
        {
            var result = new Result();
            const int bStep = 100;
            int bCount = (MaxDelayMs * 2) / bStep + 1;
            double[] coarseScores = new double[CoarseScales.Length * bCount];
            for (int i = 0; i < coarseScores.Length; i++) coarseScores[i] = -2.0;

            double bestCoarse = -2.0;
            double bestA = 1.0, bestB = 0.0;
            int bestScaleIdx = 0, bestBIdx = 0;
            double bestMinR = -2.0;

            for (int si = 0; si < CoarseScales.Length; si++)
            {
                double a = CoarseScales[si];
                int row = si * bCount;
                for (int bi = 0; bi < bCount; bi++)
                {
                    double b = -MaxDelayMs + bi * bStep;
                    double avg, minR;
                    if (!Evaluate(windowData, subtitleMask, a, b, out avg, out minR)) continue;
                    coarseScores[row + bi] = avg;
                    if (avg > bestCoarse)
                    {
                        bestCoarse = avg;
                        bestA = a;
                        bestB = b;
                        bestScaleIdx = si;
                        bestBIdx = bi;
                        bestMinR = minR;
                    }
                }
            }
            if (bestCoarse <= -1.5)
            {
                result.Detail = "no usable correlation";
                P2PDiagnostics.Log("[sub-autosync] " + result.Detail);
                return result;
            }

            double secondScore = -2.0;
            for (int si = 0; si < CoarseScales.Length; si++)
            {
                if (Math.Abs(si - bestScaleIdx) <= 2) continue;
                int row = si * bCount;
                for (int bi = 0; bi < bCount; bi++)
                {
                    double s = coarseScores[row + bi];
                    if (s > secondScore) secondScore = s;
                }
            }
            for (int si = Math.Max(0, bestScaleIdx - 2); si <= Math.Min(CoarseScales.Length - 1, bestScaleIdx + 2); si++)
            {
                int row = si * bCount;
                for (int bi = 0; bi < bCount; bi++)
                {
                    if (Math.Abs(bi - bestBIdx) <= 50) continue;
                    double s = coarseScores[row + bi];
                    if (s > secondScore) secondScore = s;
                }
            }

            double anchorMs = (windowData[0].Plan.StartMs + windowData[1].Plan.StartMs) / 2.0;
            double subAnchor = (anchorMs - bestB) / bestA;
            double dAnchor = anchorMs - subAnchor;

            double refinedA = bestA, refinedD = dAnchor, refinedScore = bestCoarse;
            double refinedMinR = bestMinR;
            Refine(windowData, subtitleMask, anchorMs, bestA, dAnchor, 0.008, 0.001, 150, 25,
                ref refinedA, ref refinedD, ref refinedScore, ref refinedMinR);
            Refine(windowData, subtitleMask, anchorMs, refinedA, refinedD, 0.0012, 0.0001, 30, 5,
                ref refinedA, ref refinedD, ref refinedScore, ref refinedMinR);
            Refine(windowData, subtitleMask, anchorMs, refinedA, refinedD, 0.0002, 0.00002, 8, 2,
                ref refinedA, ref refinedD, ref refinedScore, ref refinedMinR);

            double constD = refinedD;
            double constScore = -2.0;
            for (double d = refinedD - 120; d <= refinedD + 120; d += 10)
            {
                double avg, minR;
                if (!Evaluate(windowData, subtitleMask, 1.0, d, out avg, out minR)) continue;
                if (avg > constScore)
                {
                    constScore = avg;
                    constD = d;
                }
            }

            double finalA = refinedA;
            double finalB = refinedA * refinedD + anchorMs * (1.0 - refinedA);
            bool useConstant = constScore >= refinedScore - 0.015;
            if (useConstant)
            {
                finalA = 1.0;
                finalB = constD;
            }

            double finalAvg, finalMin;
            if (!Evaluate(windowData, subtitleMask, finalA, finalB, out finalAvg, out finalMin))
            {
                finalAvg = -2.0;
                finalMin = -2.0;
            }
            double margin = finalAvg - secondScore;
            bool confident = finalAvg >= 0.18 && margin >= 0.055 && finalMin >= 0.05;
            result.Success = confident;
            result.Scale = finalA;
            result.InterceptMs = finalB;
            result.OffsetMs = (long)Math.Round(finalB);
            result.Score = finalAvg;
            result.RunnerUpScore = secondScore;
            result.Detail =
                $"scale={finalA:F5} intercept={finalB:F0}ms constant={useConstant} score={finalAvg:F3} minR={finalMin:F3} " +
                $"second={secondScore:F3} margin={margin:F3} windows={windowData[0].Plan.StartMs},{windowData[1].Plan.StartMs}";
            P2PDiagnostics.Log($"[sub-autosync] {(confident ? "OK" : "LOW-CONFIDENCE")} {result.Detail}");
            return result;
        }

        private static void Refine(
            List<WindowData> windows,
            byte[] subtitleMask,
            double anchorMs,
            double baseA,
            double baseD,
            double aRadius,
            double aStep,
            double dRadiusMs,
            double dStepMs,
            ref double bestA,
            ref double bestD,
            ref double bestScore,
            ref double bestMinR)
        {
            int aSteps = (int)Math.Round(aRadius * 2 / aStep);
            int dSteps = (int)Math.Round(dRadiusMs * 2 / dStepMs);
            for (int ai = 0; ai <= aSteps; ai++)
            {
                double a = baseA - aRadius + ai * aStep;
                if (a < 0.85 || a > 1.18) continue;
                for (int di = 0; di <= dSteps; di++)
                {
                    double d = baseD - dRadiusMs + di * dStepMs;
                    double b = a * d + anchorMs * (1.0 - a);
                    double avg, minR;
                    if (!Evaluate(windows, subtitleMask, a, b, out avg, out minR)) continue;
                    if (avg > bestScore)
                    {
                        bestScore = avg;
                        bestA = a;
                        bestD = d;
                        bestMinR = minR;
                    }
                }
            }
        }

        private static bool Evaluate(
            List<WindowData> windows,
            byte[] subtitleMask,
            double scale,
            double interceptMs,
            out double average,
            out double minR)
        {
            average = -2.0;
            minR = -2.0;
            if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) return false;
            double total = 0;
            double lowest = double.MaxValue;
            double invScale = 1.0 / scale;
            double scaleBin = scale * BinMs;
            int maskLen = subtitleMask.Length;
            for (int w = 0; w < windows.Count; w++)
            {
                var data = windows[w];
                float[] env = data.Envelope;
                int n = env.Length;
                double pos = (data.Plan.StartMs - interceptMs) / scaleBin;
                int sumM = 0;
                double sumME = 0;
                for (int i = 0; i < n; i++)
                {
                    int idx = pos >= 0 ? (int)pos : -1;
                    if (idx >= 0 && idx < maskLen && subtitleMask[idx] != 0)
                    {
                        sumM++;
                        sumME += env[i];
                    }
                    pos += invScale;
                }
                if (sumM < n * 0.05 || sumM > n * 0.95) return false;
                double denom = sumM - (double)sumM * sumM / n;
                if (denom <= 1e-6) return false;
                double r = sumME / Math.Sqrt(denom);
                total += r;
                if (r < lowest) lowest = r;
            }
            average = total / windows.Count;
            minR = lowest;
            return true;
        }

        public static string WriteRetimedSubtitleFile(string sourcePath, double scale, double interceptMs, string outputDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;
                if (string.IsNullOrWhiteSpace(outputDir)) outputDir = Path.GetTempPath();
                string text = File.ReadAllText(sourcePath);
                bool ass = IsAssText(text, sourcePath);
                string output;
                if (ass)
                {
                    var sb = new StringBuilder(text.Length + 1024);
                    foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
                    {
                        if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
                        {
                            sb.Append(line).Append('\n');
                            continue;
                        }
                        int colon = line.IndexOf(':');
                        string rest = line.Substring(colon + 1);
                        var parts = rest.Split(',');
                        if (parts.Length < 10)
                        {
                            sb.Append(line).Append('\n');
                            continue;
                        }
                        long s = ParseTimestamp(parts[1]);
                        long e = ParseTimestamp(parts[2]);
                        long ns = MapTime(s, scale, interceptMs);
                        long ne = Math.Max(ns + 50, MapTime(e, scale, interceptMs));
                        parts[1] = " " + FormatAssTime(ns);
                        parts[2] = FormatAssTime(ne);
                        sb.Append(line.Substring(0, colon + 1)).Append(string.Join(",", parts)).Append('\n');
                    }
                    output = sb.ToString();
                }
                else
                {
                    output = TimingRegex.Replace(text, m =>
                    {
                        string rawStart = m.Groups["start"].Value;
                        char sep = rawStart.IndexOf('.') >= 0 ? '.' : ',';
                        long s = ParseTimestamp(rawStart);
                        long e = ParseTimestamp(m.Groups["end"].Value);
                        long ns = MapTime(s, scale, interceptMs);
                        long ne = Math.Max(ns + 100, MapTime(e, scale, interceptMs));
                        bool shortForm = CountChar(rawStart, ':') == 1;
                        return FormatSrtTime(ns, sep, shortForm) + " --> " + FormatSrtTime(ne, sep, shortForm);
                    });
                }
                string ext = Path.GetExtension(sourcePath);
                if (string.IsNullOrWhiteSpace(ext)) ext = ".srt";
                string file = Path.Combine(outputDir, "nuvio_sub_synced_" + Guid.NewGuid().ToString("N") + ext);
                File.WriteAllText(file, output, new UTF8Encoding(false));
                return file;
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[sub-autosync] retime write failed", ex);
                return null;
            }
        }

        private static int CountChar(string value, char c)
        {
            int n = 0;
            if (value != null) for (int i = 0; i < value.Length; i++) if (value[i] == c) n++;
            return n;
        }

        private static long MapTime(long subtitleMs, double scale, double interceptMs)
        {
            double mapped = scale * subtitleMs + interceptMs;
            if (double.IsNaN(mapped) || double.IsInfinity(mapped)) return 0;
            if (mapped < 0) return 0;
            return (long)Math.Round(mapped);
        }

        private static string FormatSrtTime(long ms, char sep, bool shortForm)
        {
            var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            int hours = (int)ts.TotalHours;
            if (shortForm)
                return ts.Minutes.ToString("00") + ":" + ts.Seconds.ToString("00") + sep + ts.Milliseconds.ToString("000");
            return hours.ToString("00") + ":" + ts.Minutes.ToString("00") + ":" + ts.Seconds.ToString("00") +
                   sep + ts.Milliseconds.ToString("000");
        }

        private static string FormatAssTime(long ms)
        {
            var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return ((int)ts.TotalHours).ToString() + ":" + ts.Minutes.ToString("00") + ":" +
                   ts.Seconds.ToString("00") + "." + (ts.Milliseconds / 10).ToString("00");
        }
    }
}
