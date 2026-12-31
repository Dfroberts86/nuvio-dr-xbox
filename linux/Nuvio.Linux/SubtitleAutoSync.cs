using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Nuvio.Core.Services;

namespace Nuvio.Linux;

/// <summary>
/// Automatic alignment for add-on subtitles. Two short low-bitrate audio
/// windows are sampled with ffmpeg; their RMS envelopes are correlated against
/// the subtitle activity timeline while jointly searching subtitle offset and
/// frame-rate stretch (videoTime = scale * subtitleTime + intercept).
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
        public bool NeedsRetime => Success && Math.Abs(Scale - 1.0) >= 0.0005;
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

    private sealed class BoundaryWindow
    {
        public WindowPlan Plan { get; set; }
        public long[] Starts { get; set; }
    }

    private sealed class StartPair
    {
        public long SubMs { get; set; }
        public long VideoMs { get; set; }
        public int WindowIndex { get; set; }
    }

    private const int SampleRate = 8000;
    private const int BinMs = 50;
    private const int MaxDelayMs = 300000;
    private const int AudioWindowMs = 20000;

    private static readonly Regex TimingRegex = new(
        @"(?<start>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}|\d{1,2}:\d{2}[,.]\d{1,3})\s*-->\s*(?<end>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3}|\d{1,2}:\d{2}[,.]\d{1,3})",
        RegexOptions.Compiled);

    private static readonly double[] CoarseScales = BuildCoarseScales();

    private static double[] BuildCoarseScales()
    {
        var list = new List<double> { 1.0, 0.96, 0.959041, 0.999, 1.001, 1.04, 1.041667, 1.042708 };
        for (double s = 0.92; s <= 1.0801; s += 0.01) list.Add(Math.Round(s, 4));
        return list.Distinct().OrderBy(x => x).ToArray();
    }

    // ---------------------------------------------------------------------
    // Subtitle parsing / rewriting
    // ---------------------------------------------------------------------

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
                    var parts = rest.Split(',', 4);
                    if (parts.Length < 3) continue;
                    long start = ParseTimestamp(parts[0]);
                    long end = ParseTimestamp(parts[1]);
                    if (start >= 0 && end > start)
                        cues.Add(new Cue { StartMs = start, EndMs = end });
                }
            }
            else
            {
                // Many "SRT" add-on files are actually WebVTT or have stray
                // BOM/notes; the timing regex handles both without caring.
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

    // ---------------------------------------------------------------------
    // Main entry point
    // ---------------------------------------------------------------------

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
        var plans = PlanWindows(cues, duration);
        if (plans.Count < 2)
        {
            result.Detail = "video/cues too short for two-window sync";
            return result;
        }

        byte[] subtitleMask = BuildSubtitleMask(cues, duration);
        if (subtitleMask == null || subtitleMask.Length < 100)
        {
            result.Detail = "subtitle timeline empty";
            return result;
        }

        // Best case: the stream has an embedded subtitle track. Its cue
        // timings are already exact for this release, so matching the add-on
        // subtitle's cue pattern against it is far more reliable (and avoids
        // music/effects confusing speech detection).
        Result embeddedResult = null;
        try
        {
            embeddedResult = await TryComputeFromEmbeddedAsync(
                streamUrl, duration, plans, cues, requestHeaders, cancellationToken);
            if (embeddedResult.Success) return embeddedResult;
        }
        catch (OperationCanceledException)
        {
            result.Detail = "cancelled";
            return result;
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[sub-autosync] embedded reference failed", ex);
        }

        // Fallback: use audio envelope correlation from two short mounted
        // windows when no usable embedded subtitle track exists.
        var windowData = new List<WindowData>();
        foreach (var plan in plans)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                result.Detail = "cancelled";
                return result;
            }
            byte[] pcm;
            string ffmpegError;
            try
            {
                (pcm, ffmpegError) = await ExtractAudioAsync(
                    streamUrl, plan.StartMs, plan.LengthMs, requestHeaders, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                result.Detail = "cancelled";
                return result;
            }
            catch (Exception ex)
            {
                result.Detail = "ffmpeg unavailable/failed: " + ex.Message;
                P2PDiagnostics.Log("[sub-autosync] " + result.Detail);
                return result;
            }
            float[] envelope = BuildEnvelope(pcm);
            if (envelope == null || envelope.Length < 100)
            {
                result.Detail = $"not enough audio data at {plan.StartMs}ms (ffmpeg={Truncate(ffmpegError, 120)})";
                P2PDiagnostics.Log("[sub-autosync] " + result.Detail);
                return result;
            }
            windowData.Add(new WindowData { Plan = plan, Envelope = envelope });
            P2PDiagnostics.Log(
                $"[sub-autosync] audio window#{plan.Index} start={plan.StartMs}ms bins={envelope.Length}");
        }

        var audioResult = SearchAndDecide(windowData, subtitleMask, "audio");
        if (!audioResult.Success && embeddedResult != null && !string.IsNullOrWhiteSpace(embeddedResult.Detail))
            audioResult.Detail += " | embedded: " + embeddedResult.Detail;
        return audioResult;
    }

    private static async Task<Result> TryComputeFromEmbeddedAsync(
        string streamUrl,
        long durationMs,
        List<WindowPlan> fallbackPlans,
        List<Cue> externalCues,
        IDictionary<string, string> requestHeaders,
        CancellationToken cancellationToken)
    {
        long[] extStarts = externalCues
            .Where(c => c != null)
            .Select(c => c.StartMs)
            .Distinct()
            .OrderBy(x => x)
            .ToArray();
        if (extStarts.Length < 4)
            return new Result { Success = false, Detail = "too few external cue starts" };

        var candidatePairs = BuildEmbeddedWindowPairs(durationMs, fallbackPlans);
        if (candidatePairs.Count == 0)
            return new Result { Success = false, Detail = "no video window candidates" };

        Result bestFailure = null;
        int attempts = 0;
        foreach (var plans in candidatePairs)
        {
            if (attempts++ >= 2) break;
            if (cancellationToken.IsCancellationRequested) throw new OperationCanceledException(cancellationToken);

            var task1 = ExtractEmbeddedCuesAsync(streamUrl, plans[0].StartMs, plans[0].LengthMs, requestHeaders, cancellationToken);
            var task2 = ExtractEmbeddedCuesAsync(streamUrl, plans[1].StartMs, plans[1].LengthMs, requestHeaders, cancellationToken);
            List<Cue>[] extracted;
            try
            {
                extracted = await Task.WhenAll(task1, task2);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                P2PDiagnostics.LogException("[sub-autosync] embedded window extraction failed", ex);
                continue;
            }

            var windows = new List<BoundaryWindow>();
            bool valid = true;
            string invalidReason = string.Empty;
            for (int i = 0; i < plans.Count; i++)
            {
                var segments = BuildEmbeddedSegments(extracted[i], plans[i]);
                long activeMs = 0;
                foreach (var seg in segments) activeMs += seg.End - seg.Start;
                double activeRatio = plans[i].LengthMs > 0 ? (double)activeMs / plans[i].LengthMs : 0;
                if (segments.Count < 2 || activeRatio < 0.05 || activeRatio > 0.90)
                {
                    valid = false;
                    invalidReason =
                        $"window#{i + 1} at {plans[i].StartMs}ms segments={segments.Count} active={activeRatio:F2}";
                    break;
                }
                windows.Add(new BoundaryWindow
                {
                    Plan = plans[i],
                    Starts = segments.Select(x => x.Start).ToArray()
                });
                P2PDiagnostics.Log(
                    $"[sub-autosync] embedded boundary window#{i + 1} start={plans[i].StartMs}ms len={plans[i].LengthMs}ms segments={segments.Count} active={activeRatio:F2}");
            }
            if (!valid)
            {
                P2PDiagnostics.Log("[sub-autosync] embedded window rejected: " + invalidReason);
                bestFailure = new Result { Success = false, Detail = invalidReason };
                continue;
            }

            var boundaryResult = SearchEmbeddedBoundaries(windows, extStarts);
            if (boundaryResult.Success) return boundaryResult;
            bestFailure = boundaryResult;
        }
        return bestFailure ?? new Result { Success = false, Detail = "no usable embedded reference windows" };
    }

    private static List<List<WindowPlan>> BuildEmbeddedWindowPairs(long durationMs, List<WindowPlan> fallbackPlans)
    {
        const int windowMs = 25000;
        long span = durationMs;
        if (span <= 0 && fallbackPlans != null && fallbackPlans.Count >= 2)
            span = fallbackPlans[^1].StartMs + Math.Max(60000, fallbackPlans[^1].LengthMs);
        var pairs = new List<List<WindowPlan>>();
        if (span <= 0) return pairs;
        long maxStart = span - windowMs - 2000;
        if (maxStart < 5000) return pairs;

        void AddPair(double f1, double f2)
        {
            long s1 = Math.Clamp((long)(span * f1), 5000, maxStart);
            long s2 = Math.Clamp((long)(span * f2), 5000, maxStart);
            if (Math.Abs(s2 - s1) < windowMs * 2) return;
            foreach (var existing in pairs)
            {
                if (Math.Abs(existing[0].StartMs - s1) < 1000 && Math.Abs(existing[1].StartMs - s2) < 1000)
                    return;
            }
            pairs.Add(new List<WindowPlan>
            {
                new WindowPlan { StartMs = s1, LengthMs = windowMs, Index = 1 },
                new WindowPlan { StartMs = s2, LengthMs = windowMs, Index = 2 }
            });
        }

        AddPair(0.15, 0.60);
        AddPair(0.30, 0.74);
        AddPair(0.10, 0.50);
        AddPair(0.25, 0.68);
        AddPair(0.40, 0.80);
        return pairs;
    }

    private static Result SearchEmbeddedBoundaries(List<BoundaryWindow> windows, long[] extStarts)
    {
        var result = new Result();
        const double coarseTolMs = 1200.0;
        const int bStep = 100;
        int bCount = (MaxDelayMs * 2) / bStep + 1;
        double[] coarseScores = new double[CoarseScales.Length * bCount];
        for (int i = 0; i < coarseScores.Length; i++) coarseScores[i] = -2.0;

        double bestCoarse = -2.0;
        double bestA = 1.0, bestB = 0.0;
        int bestScaleIdx = 0, bestBIdx = 0;
        for (int si = 0; si < CoarseScales.Length; si++)
        {
            double a = CoarseScales[si];
            int row = si * bCount;
            for (int bi = 0; bi < bCount; bi++)
            {
                double b = -MaxDelayMs + bi * bStep;
                if (!EvaluateBoundaries(windows, extStarts, a, b, coarseTolMs, out double avg, out _)) continue;
                coarseScores[row + bi] = avg;
                if (avg > bestCoarse)
                {
                    bestCoarse = avg;
                    bestA = a;
                    bestB = b;
                    bestScaleIdx = si;
                    bestBIdx = bi;
                }
            }
        }
        if (bestCoarse <= -1.5)
        {
            result.Detail = "no boundary correlation";
            P2PDiagnostics.Log("[sub-autosync] source=embedded-boundary: " + result.Detail);
            return result;
        }

        double secondScore = -2.0;
        for (int si = 0; si < CoarseScales.Length; si++)
        {
            if (Math.Abs(si - bestScaleIdx) <= 2) continue;
            int row = si * bCount;
            for (int bi = 0; bi < bCount; bi++)
            {
                double sc = coarseScores[row + bi];
                if (sc > secondScore) secondScore = sc;
            }
        }
        for (int si = Math.Max(0, bestScaleIdx - 2); si <= Math.Min(CoarseScales.Length - 1, bestScaleIdx + 2); si++)
        {
            int row = si * bCount;
            for (int bi = 0; bi < bCount; bi++)
            {
                if (Math.Abs(bi - bestBIdx) <= 50) continue;
                double sc = coarseScores[row + bi];
                if (sc > secondScore) secondScore = sc;
            }
        }
        double coarseMargin = bestCoarse - secondScore;

        if (!RefineEmbeddedPairs(windows, extStarts, bestA, bestB,
                out double fitA, out double fitB, out double fitRms, out int pairCount,
                out bool bothWindows, out bool usedConstant, out double constRms, out double linearRms))
        {
            result.Detail =
                $"boundary fit failed coarse={bestCoarse:F3} second={secondScore:F3} margin={coarseMargin:F3}";
            P2PDiagnostics.Log("[sub-autosync] LOW-CONFIDENCE source=embedded-boundary " + result.Detail);
            return result;
        }

        if (!EvaluateBoundaries(windows, extStarts, fitA, fitB, 500.0, out double finalScore, out double minWindow))
        {
            result.Detail = "final boundary evaluation failed";
            P2PDiagnostics.Log("[sub-autosync] LOW-CONFIDENCE source=embedded-boundary " + result.Detail);
            return result;
        }

        bool confident = bothWindows && pairCount >= 4 &&
                         fitRms <= 300.0 &&
                         finalScore >= 0.35 &&
                         minWindow >= 0.15 &&
                         bestCoarse >= 0.30 &&
                         coarseMargin >= 0.06;
        result.Success = confident;
        result.Scale = fitA;
        result.InterceptMs = fitB;
        result.OffsetMs = (long)Math.Round(fitB);
        result.Score = finalScore;
        result.RunnerUpScore = secondScore;
        result.Detail =
            $"source=embedded-boundary scale={fitA:F6} intercept={fitB:F0}ms constant={usedConstant} " +
            $"score={finalScore:F3} minWin={minWindow:F3} coarse={bestCoarse:F3} second={secondScore:F3} " +
            $"margin={coarseMargin:F3} pairs={pairCount} both={bothWindows} rms={fitRms:F0}ms " +
            $"linRms={linearRms:F0}ms constRms={constRms:F0}ms " +
            $"windows={windows[0].Plan.StartMs},{windows[1].Plan.StartMs}";
        P2PDiagnostics.Log($"[sub-autosync] {(confident ? "OK" : "LOW-CONFIDENCE")} {result.Detail}");
        return result;
    }

    private static bool RefineEmbeddedPairs(
        List<BoundaryWindow> windows,
        long[] extStarts,
        double startA,
        double startB,
        out double finalA,
        out double finalB,
        out double fitRms,
        out int pairCount,
        out bool bothWindows,
        out bool usedConstant,
        out double constRms,
        out double linearRms)
    {
        finalA = startA;
        finalB = startB;
        fitRms = 9999;
        pairCount = 0;
        bothWindows = false;
        usedConstant = false;
        constRms = 9999;
        linearRms = 9999;

        double a = startA, b = startB;
        List<StartPair> bestPairs = null;
        double bestRms = 9999;
        for (int pass = 0; pass < 3; pass++)
        {
            double tol = pass == 0 ? 1200 : (pass == 1 ? 600 : 350);
            var pairs = CollectStartPairs(windows, extStarts, a, b, tol);
            if (pairs.Count < 4) break;
            var inliers = FilterAndFitLinear(pairs, ref a, ref b, out double rms);
            if (inliers.Count < 4) break;
            bestPairs = inliers;
            bestRms = rms;
        }
        if (bestPairs == null || bestPairs.Count < 4) return false;

        // Constant-offset fit on the same inlier pairs.
        var diffs = bestPairs.Select(p => (double)p.VideoMs - p.SubMs).OrderBy(x => x).ToList();
        double medianDiff = diffs[diffs.Count / 2];
        if (diffs.Count % 2 == 0) medianDiff = (diffs[diffs.Count / 2 - 1] + medianDiff) / 2.0;
        double constSq = 0;
        double linSq = 0;
        foreach (var pair in bestPairs)
        {
            double ec = pair.VideoMs - (pair.SubMs + medianDiff);
            double el = pair.VideoMs - (a * pair.SubMs + b);
            constSq += ec * ec;
            linSq += el * el;
        }
        constRms = Math.Sqrt(constSq / bestPairs.Count);
        linearRms = Math.Sqrt(linSq / bestPairs.Count);

        if (constRms <= linearRms + 20.0 || Math.Abs(a - 1.0) < 0.0004)
        {
            finalA = 1.0;
            finalB = medianDiff;
            fitRms = constRms;
            usedConstant = true;
        }
        else
        {
            if (a < 0.85 || a > 1.18) return false;
            // One more rematch at the linear fit's tighter tolerance.
            var rematched = CollectStartPairs(windows, extStarts, a, b, 500);
            if (rematched.Count >= 4)
            {
                var refined = FilterAndFitLinear(rematched, ref a, ref b, out double rms2);
                if (refined.Count >= 4 && refined.Count >= bestPairs.Count - 1)
                {
                    bestPairs = refined;
                    bestRms = rms2;
                }
            }
            finalA = a;
            finalB = b;
            fitRms = bestRms;
            usedConstant = false;
        }
        pairCount = bestPairs.Count;
        bool w0 = bestPairs.Any(p => p.WindowIndex == 0);
        bool w1 = bestPairs.Any(p => p.WindowIndex == 1);
        bothWindows = w0 && w1;
        return true;
    }

    private static List<StartPair> CollectStartPairs(
        List<BoundaryWindow> windows,
        long[] extStarts,
        double a,
        double b,
        double toleranceMs)
    {
        var pairs = new List<StartPair>();
        if (a <= 0) return pairs;
        for (int wi = 0; wi < windows.Count; wi++)
        {
            var win = windows[wi];
            long[] embStarts = win.Starts;
            if (embStarts == null || embStarts.Length == 0) continue;
            long winStart = win.Plan.StartMs;
            long winEnd = win.Plan.StartMs + win.Plan.LengthMs;
            double loSub = (winStart - toleranceMs - b) / a;
            double hiSub = (winEnd + toleranceMs - b) / a;
            int l = LowerBound(extStarts, loSub);
            int r = LowerBound(extStarts, hiSub);
            int i = 0, j = l;
            while (i < embStarts.Length && j < r)
            {
                double mapped = a * extStarts[j] + b;
                double diff = mapped - embStarts[i];
                if (Math.Abs(diff) <= toleranceMs)
                {
                    pairs.Add(new StartPair
                    {
                        SubMs = extStarts[j],
                        VideoMs = embStarts[i],
                        WindowIndex = wi
                    });
                    i++;
                    j++;
                }
                else if (mapped < embStarts[i])
                {
                    j++;
                }
                else
                {
                    i++;
                }
            }
        }
        return pairs;
    }

    private static List<StartPair> FilterAndFitLinear(
        List<StartPair> pairs,
        ref double a,
        ref double b,
        out double rms)
    {
        var current = new List<StartPair>(pairs);
        double fitA = a, fitB = b;
        rms = 9999;
        for (int iter = 0; iter < 5; iter++)
        {
            if (current.Count < 4) break;
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            int n = current.Count;
            foreach (var p in current)
            {
                sx += p.SubMs;
                sy += p.VideoMs;
                sxx += (double)p.SubMs * p.SubMs;
                sxy += (double)p.SubMs * p.VideoMs;
            }
            double mx = sx / n, my = sy / n;
            double denom = sxx - sx * sx / n;
            if (Math.Abs(denom) < 1e-6) break;
            fitA = (sxy - sx * sy / n) / denom;
            fitB = my - fitA * mx;
            if (fitA < 0.80 || fitA > 1.25) break;
            var residuals = new double[n];
            double sumsq = 0;
            for (int i = 0; i < n; i++)
            {
                double res = current[i].VideoMs - (fitA * current[i].SubMs + fitB);
                residuals[i] = Math.Abs(res);
                sumsq += res * res;
            }
            rms = Math.Sqrt(sumsq / n);
            var sorted = (double[])residuals.Clone();
            Array.Sort(sorted);
            double median = sorted[n / 2];
            double threshold = Math.Max(300.0, median * 3.0);
            var next = new List<StartPair>();
            for (int i = 0; i < n; i++)
                if (residuals[i] <= threshold) next.Add(current[i]);
            if (next.Count == current.Count || next.Count < 4) break;
            current = next;
        }
        a = fitA;
        b = fitB;
        return current;
    }

    private static bool EvaluateBoundaries(
        List<BoundaryWindow> windows,
        long[] extStarts,
        double a,
        double b,
        double toleranceMs,
        out double average,
        out double minWindow)
    {
        average = -2.0;
        minWindow = -2.0;
        if (a <= 0 || extStarts == null || extStarts.Length == 0) return false;
        double total = 0;
        double lowest = double.MaxValue;
        for (int wi = 0; wi < windows.Count; wi++)
        {
            var win = windows[wi];
            long[] emb = win.Starts;
            if (emb == null || emb.Length < 2) return false;
            long winStart = win.Plan.StartMs;
            long winEnd = win.Plan.StartMs + win.Plan.LengthMs;
            double sumEmb = 0;
            for (int i = 0; i < emb.Length; i++)
            {
                double targetSub = (emb[i] - b) / a;
                int idx = LowerBound(extStarts, targetSub);
                double bestErr = double.MaxValue;
                if (idx < extStarts.Length)
                    bestErr = Math.Abs(a * extStarts[idx] + b - emb[i]);
                if (idx > 0)
                    bestErr = Math.Min(bestErr, Math.Abs(a * extStarts[idx - 1] + b - emb[i]));
                if (bestErr < toleranceMs)
                {
                    double x = 1.0 - bestErr / toleranceMs;
                    sumEmb += x * x;
                }
            }
            double loSub = (winStart - b) / a;
            double hiSub = (winEnd - b) / a;
            int l = LowerBound(extStarts, loSub);
            int r = LowerBound(extStarts, hiSub);
            int nExt = r - l;
            if (nExt < 1) return false;
            double sumExt = 0;
            for (int j = l; j < r; j++)
            {
                double mapped = a * extStarts[j] + b;
                int idx = LowerBound(emb, mapped);
                double bestErr = double.MaxValue;
                if (idx < emb.Length) bestErr = Math.Abs(emb[idx] - mapped);
                if (idx > 0) bestErr = Math.Min(bestErr, Math.Abs(emb[idx - 1] - mapped));
                if (bestErr < toleranceMs)
                {
                    double x = 1.0 - bestErr / toleranceMs;
                    sumExt += x * x;
                }
            }
            double score = (sumEmb + sumExt) / (emb.Length + nExt);
            total += score;
            if (score < lowest) lowest = score;
        }
        average = total / windows.Count;
        minWindow = lowest;
        return true;
    }

    private static int LowerBound(long[] values, double target)
    {
        int lo = 0, hi = values.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (values[mid] < target) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private static List<(long Start, long End)> BuildEmbeddedSegments(List<Cue> embeddedCues, WindowPlan plan)
    {
        var segments = new List<(long Start, long End)>();
        if (embeddedCues == null || embeddedCues.Count == 0) return segments;
        long endMs = plan.StartMs + plan.LengthMs;
        var clipped = new List<(long Start, long End)>();
        foreach (var cue in embeddedCues)
        {
            if (cue == null || cue.EndMs <= cue.StartMs) continue;
            long s = Math.Max(cue.StartMs, plan.StartMs);
            long e = Math.Min(cue.EndMs, endMs);
            if (e > s) clipped.Add((s, e));
        }
        clipped.Sort((x, y) => x.Start.CompareTo(y.Start));
        foreach (var seg in clipped)
        {
            if (segments.Count > 0 && seg.Start <= segments[^1].End + 100)
            {
                var last = segments[^1];
                if (seg.End > last.End) segments[^1] = (last.Start, seg.End);
            }
            else
            {
                segments.Add(seg);
            }
        }
        return segments;
    }

    private static Result SearchAndDecide(List<WindowData> windowData, byte[] subtitleMask, string source)
    {
        var result = new Result();
        // Coarse global search over common scale candidates and +/- 5min offset.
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
                if (!Evaluate(windowData, subtitleMask, a, b, out double avg, out double minR)) continue;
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
            P2PDiagnostics.Log($"[sub-autosync] {source}: {result.Detail}");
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
        double constMinR = -2.0;
        for (double d = refinedD - 120; d <= refinedD + 120; d += 10)
        {
            if (!Evaluate(windowData, subtitleMask, 1.0, d, out double avg, out double minR)) continue;
            if (avg > constScore)
            {
                constScore = avg;
                constD = d;
                constMinR = minR;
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

        if (!Evaluate(windowData, subtitleMask, finalA, finalB, out double finalAvg, out double finalMin))
        {
            finalAvg = -2.0;
            finalMin = -2.0;
        }
        double margin = finalAvg - secondScore;
        // Embedded cue pattern matching should be nearly exact; audio
        // envelope matching is noisier so it keeps the same modest floor but
        // both must have a clear separation from the next-best alignment.
        double minScoreThreshold = source == "embedded" ? 0.30 : 0.18;
        double minMargin = source == "embedded" ? 0.08 : 0.055;
        bool confident = finalAvg >= minScoreThreshold && margin >= minMargin && finalMin >= 0.05;
        result.Success = confident;
        result.Scale = finalA;
        result.InterceptMs = finalB;
        result.OffsetMs = (long)Math.Round(finalB);
        result.Score = finalAvg;
        result.RunnerUpScore = secondScore;
        result.Detail =
            $"source={source} scale={finalA:F5} intercept={finalB:F0}ms constant={useConstant} refined={refinedScore:F3} " +
            $"score={finalAvg:F3} minR={finalMin:F3} second={secondScore:F3} margin={margin:F3} " +
            $"windows={windowData[0].Plan.StartMs},{windowData[1].Plan.StartMs}";
        P2PDiagnostics.Log($"[sub-autosync] {(confident ? "OK" : "LOW-CONFIDENCE")} {result.Detail}");
        return result;
    }

    // ---------------------------------------------------------------------
    // Embedded subtitle reference extraction (PGS or text)
    // ---------------------------------------------------------------------

    private static async Task<List<Cue>> ExtractEmbeddedCuesAsync(
        string streamUrl,
        long startMs,
        long lengthMs,
        IDictionary<string, string> requestHeaders,
        CancellationToken cancellationToken)
    {
        // First try PGS (the common Blu-ray remux case) as raw SUP packets.
        var supResult = await RunFfmpegCaptureAsync(
            streamUrl,
            startMs,
            lengthMs,
            requestHeaders,
            copyTimestamps: true,
            outputArgs: new[] { "-map", "0:s:0", "-c:s", "copy", "-f", "sup", "pipe:1" },
            maxBytes: 16 * 1024 * 1024,
            cancellationToken);
        var pgsCues = ParsePgsSup(supResult.Data, startMs, startMs + lengthMs);
        if (pgsCues.Count > 0) return pgsCues;

        // If the embedded track is text (SRT/ASS/mov_text), convert that short
        // range to SRT and parse its timestamp lines.
        var srtResult = await RunFfmpegCaptureAsync(
            streamUrl,
            startMs,
            lengthMs,
            requestHeaders,
            copyTimestamps: true,
            outputArgs: new[] { "-map", "0:s:0", "-c:s", "srt", "-f", "srt", "pipe:1" },
            maxBytes: 4 * 1024 * 1024,
            cancellationToken);
        var text = Encoding.UTF8.GetString(srtResult.Data ?? Array.Empty<byte>());
        var textCues = new List<Cue>();
        foreach (Match m in TimingRegex.Matches(text))
        {
            long s = ParseTimestamp(m.Groups["start"].Value);
            long e = ParseTimestamp(m.Groups["end"].Value);
            if (s >= 0 && e > s) textCues.Add(new Cue { StartMs = s, EndMs = e });
        }
        return textCues;
    }

    private static List<Cue> ParsePgsSup(byte[] data, long windowStartMs, long windowEndMs)
    {
        var cues = new List<Cue>();
        if (data == null || data.Length < 14) return cues;
        long? activeStart = null;
        long lastPtsMs = -1;
        int o = 0;
        while (o + 13 <= data.Length)
        {
            if (data[o] != 0x50 || data[o + 1] != 0x47)
            {
                o++;
                continue;
            }
            long pts = ((long)data[o + 2] << 24) | ((long)data[o + 3] << 16) |
                       ((long)data[o + 4] << 8) | data[o + 5];
            byte type = data[o + 10];
            int size = (data[o + 11] << 16) | (data[o + 12] << 8) | data[o + 13];
            int payload = o + 14;
            if (size < 0 || payload + size > data.Length) break;
            if (type == 0x16 && size >= 11) // PCS
            {
                long tMs = (long)Math.Round(pts * 1000.0 / 90000.0);
                if (tMs >= 0) lastPtsMs = tMs;
                int objects = data[payload + 10];
                if (objects > 0)
                {
                    if (activeStart.HasValue)
                    {
                        if (tMs - activeStart.Value > 80)
                        {
                            if (tMs > activeStart.Value)
                                cues.Add(new Cue { StartMs = activeStart.Value, EndMs = tMs });
                            activeStart = tMs;
                        }
                    }
                    else
                    {
                        activeStart = tMs;
                    }
                }
                else if (activeStart.HasValue)
                {
                    if (tMs > activeStart.Value)
                        cues.Add(new Cue { StartMs = activeStart.Value, EndMs = tMs });
                    activeStart = null;
                }
            }
            o = payload + size;
        }
        if (activeStart.HasValue)
        {
            long end = Math.Max(lastPtsMs, windowStartMs) + 1000;
            if (end > windowEndMs) end = windowEndMs;
            if (end > activeStart.Value)
                cues.Add(new Cue { StartMs = activeStart.Value, EndMs = end });
        }
        // Keep only cues that overlap the requested window and trim cues that
        // begin before/end after the seeked range.
        var clipped = new List<Cue>();
        foreach (var cue in cues)
        {
            long s = Math.Max(cue.StartMs, windowStartMs);
            long e = Math.Min(cue.EndMs, windowEndMs);
            if (e - s >= 100)
                clipped.Add(new Cue { StartMs = s, EndMs = e });
        }
        clipped.Sort((a, b) => a.StartMs.CompareTo(b.StartMs));
        return clipped;
    }

    private static async Task<(byte[] Data, string Error)> RunFfmpegCaptureAsync(
        string streamUrl,
        long startMs,
        long lengthMs,
        IDictionary<string, string> requestHeaders,
        bool copyTimestamps,
        string[] outputArgs,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        void Add(string arg) => psi.ArgumentList.Add(arg);
        Add("-hide_banner");
        Add("-loglevel"); Add("error");
        Add("-nostdin");
        Add("-reconnect"); Add("1");
        Add("-reconnect_streamed"); Add("1");
        Add("-reconnect_delay_max"); Add("2");
        Add("-user_agent"); Add(AppInfo.UserAgent);
        if (requestHeaders != null)
        {
            foreach (var kv in requestHeaders)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                {
                    Add("-referer"); Add(kv.Value.Trim());
                }
            }
        }
        if (copyTimestamps) Add("-copyts");
        Add("-ss"); Add((startMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        Add("-i"); Add(streamUrl);
        if (copyTimestamps)
        {
            // For subtitle transcoding ffmpeg ignores an input-side -t and
            // would read to EOF; with -copyts an output -to is absolute and
            // stops right after the sampled window.
            Add("-to"); Add(((startMs + lengthMs) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        }
        else
        {
            Add("-t"); Add((lengthMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        }
        foreach (var arg in outputArgs) Add(arg);

        using var process = new Process { StartInfo = psi };
        if (!process.Start()) return (Array.Empty<byte>(), "could not start ffmpeg");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
        using var killReg = timeoutCts.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });
        var errorTask = process.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                int read = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token);
                if (read <= 0) break;
                ms.Write(buffer, 0, read);
                if (ms.Length > maxBytes) break;
            }
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return (Array.Empty<byte>(), "ffmpeg timed out");
        }
        string error = string.Empty;
        try { error = await errorTask; } catch { }
        if (process.ExitCode != 0) error = $"exit={process.ExitCode} {error}";
        return (ms.ToArray(), error);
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
                if (!Evaluate(windows, subtitleMask, a, b, out double avg, out double minR)) continue;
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

    private static float[] BuildEnvelope(byte[] pcm)
    {
        if (pcm == null || pcm.Length < 4000) return null;
        int samples = pcm.Length / 2;
        int samplesPerBin = SampleRate * BinMs / 1000;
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
        maxTime += MaxDelayMs + 10000;
        int len = (int)Math.Min(600000, (maxTime / BinMs) + 1);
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

    private static List<WindowPlan> PlanWindows(List<Cue> cues, long durationMs)
    {
        long cueMax = 0;
        foreach (var cue in cues) if (cue != null && cue.EndMs > cueMax) cueMax = cue.EndMs;
        long span = durationMs > 0 ? Math.Min(durationMs, Math.Max(cueMax, 60000)) : cueMax;
        long minStart = 15000;
        long maxStart = durationMs > 0
            ? Math.Max(minStart, durationMs - AudioWindowMs - 2000)
            : Math.Max(minStart, cueMax - AudioWindowMs);
        if (maxStart < minStart || span < 60000) return new List<WindowPlan>();

        long r1Lo = Math.Clamp((long)(span * 0.08), minStart, maxStart);
        long r1Hi = Math.Clamp((long)(span * 0.35), minStart, maxStart);
        long r2Lo = Math.Clamp((long)(span * 0.55), minStart, maxStart);
        long r2Hi = Math.Clamp((long)(span * 0.85), minStart, maxStart);
        if (r1Hi <= r1Lo) r1Hi = Math.Min(maxStart, r1Lo + 1000);
        if (r2Hi <= r2Lo) r2Hi = Math.Min(maxStart, r2Lo + 1000);

        long start1 = ChooseDenseWindow(cues, r1Lo, r1Hi);
        long start2 = ChooseDenseWindow(cues, r2Lo, r2Hi);
        if (start1 < 0 && start2 < 0) return new List<WindowPlan>();
        if (start1 < 0) start1 = Math.Max(minStart, Math.Min(maxStart, start2 - AudioWindowMs * 4));
        if (start2 < 0) start2 = Math.Max(minStart, Math.Min(maxStart, start1 + AudioWindowMs * 4));
        if (start1 < 0 || start2 < 0) return new List<WindowPlan>();
        if (Math.Abs(start2 - start1) < AudioWindowMs * 3)
        {
            if (start1 <= maxStart - AudioWindowMs * 4) start2 = start1 + AudioWindowMs * 4;
            else if (start2 >= minStart + AudioWindowMs * 4) start1 = start2 - AudioWindowMs * 4;
            else return new List<WindowPlan>();
        }
        if (start1 > start2) (start1, start2) = (start2, start1);
        return new List<WindowPlan>
        {
            new() { StartMs = start1, LengthMs = AudioWindowMs, Index = 1 },
            new() { StartMs = start2, LengthMs = AudioWindowMs, Index = 2 }
        };
    }

    private static long ChooseDenseWindow(List<Cue> cues, long lo, long hi)
    {
        long bestStart = -1;
        double bestScore = double.MinValue;
        for (long start = lo; start <= hi; start += 1000)
        {
            long end = start + AudioWindowMs;
            double active = 0;
            int starts = 0;
            foreach (var cue in cues)
            {
                if (cue == null) continue;
                if (cue.StartMs >= start && cue.StartMs < end) starts++;
                long a = Math.Max(cue.StartMs, start);
                long b = Math.Min(cue.EndMs, end);
                if (b > a) active += b - a;
            }
            if (starts < 2) continue;
            double ratio = active / AudioWindowMs;
            if (ratio < 0.10 || ratio > 0.88) continue;
            double balance = Math.Min(ratio, 1.0 - ratio);
            double score = balance * 4.0 + Math.Min(starts, 8) * 0.10;
            if (score > bestScore)
            {
                bestScore = score;
                bestStart = start;
            }
        }
        return bestStart;
    }

    // ---------------------------------------------------------------------
    // ffmpeg extraction
    // ---------------------------------------------------------------------

    private static async Task<(byte[] Pcm, string Error)> ExtractAudioAsync(
        string streamUrl,
        long audioStartMs,
        long audioWindowMs,
        IDictionary<string, string> requestHeaders,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        void Add(string arg) => psi.ArgumentList.Add(arg);

        Add("-hide_banner");
        Add("-loglevel"); Add("error");
        Add("-nostdin");
        Add("-reconnect"); Add("1");
        Add("-reconnect_streamed"); Add("1");
        Add("-reconnect_delay_max"); Add("2");
        Add("-user_agent"); Add(AppInfo.UserAgent);
        if (requestHeaders != null)
        {
            foreach (var kv in requestHeaders)
            {
                if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                if (string.Equals(kv.Key, "Referer", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Key, "Referrer", StringComparison.OrdinalIgnoreCase))
                {
                    Add("-referer"); Add(kv.Value.Trim());
                }
            }
        }
        Add("-ss"); Add((audioStartMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        Add("-t"); Add((audioWindowMs / 1000.0).ToString("0.###", CultureInfo.InvariantCulture));
        Add("-i"); Add(streamUrl);
        Add("-vn"); Add("-sn"); Add("-dn");
        Add("-ac"); Add("1");
        Add("-ar"); Add(SampleRate.ToString(CultureInfo.InvariantCulture));
        Add("-f"); Add("s16le");
        Add("-acodec"); Add("pcm_s16le");
        Add("pipe:1");

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
            throw new InvalidOperationException("could not start ffmpeg");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(45));
        using var killReg = timeoutCts.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        var errorTask = process.StandardError.ReadToEndAsync();
        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                int read = await process.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeoutCts.Token);
                if (read <= 0) break;
                ms.Write(buffer, 0, read);
                if (ms.Length > 16 * 1024 * 1024) break;
            }
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            return (Array.Empty<byte>(), "ffmpeg timed out");
        }
        string error = string.Empty;
        try { error = await errorTask; } catch { }
        if (process.ExitCode != 0)
            error = $"exit={process.ExitCode} {error}";
        return (ms.ToArray(), error);
    }

    // ---------------------------------------------------------------------
    // Retimed subtitle output
    // ---------------------------------------------------------------------

    public static string WriteRetimedSubtitleFile(string sourcePath, double scale, double interceptMs)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return null;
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
                    char sep = rawStart.Contains('.') ? '.' : ',';
                    long s = ParseTimestamp(rawStart);
                    long e = ParseTimestamp(m.Groups["end"].Value);
                    long ns = MapTime(s, scale, interceptMs);
                    long ne = Math.Max(ns + 100, MapTime(e, scale, interceptMs));
                    bool shortForm = rawStart.Count(c => c == ':') == 1;
                    return FormatSrtTime(ns, sep, shortForm) + " --> " + FormatSrtTime(ne, sep, shortForm);
                });
            }
            string ext = Path.GetExtension(sourcePath);
            if (string.IsNullOrWhiteSpace(ext)) ext = ".srt";
            string dir = Path.GetTempPath();
            string file = Path.Combine(dir, $"nuvio_sub_synced_{Guid.NewGuid():N}{ext}");
            File.WriteAllText(file, output, new UTF8Encoding(false));
            return file;
        }
        catch (Exception ex)
        {
            P2PDiagnostics.LogException("[sub-autosync] retime write failed", ex);
            return null;
        }
    }

    private static long MapTime(long subtitleMs, double scale, double interceptMs)
    {
        double mapped = scale * subtitleMs + interceptMs;
        if (double.IsNaN(mapped) || double.IsInfinity(mapped)) return 0;
        return Math.Max(0, (long)Math.Round(mapped));
    }

    private static string FormatSrtTime(long ms, char sep, bool shortForm)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        int hours = (int)ts.TotalHours;
        if (shortForm)
            return $"{ts.Minutes:00}:{ts.Seconds:00}{sep}{ts.Milliseconds:000}";
        return $"{hours:00}:{ts.Minutes:00}:{ts.Seconds:00}{sep}{ts.Milliseconds:000}";
    }

    private static string FormatAssTime(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        value = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return value.Length <= max ? value : value.Substring(0, max);
    }
}
