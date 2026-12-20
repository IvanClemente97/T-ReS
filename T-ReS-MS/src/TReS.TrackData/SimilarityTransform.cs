using System;
using System.Collections.Generic;

namespace TReS.TrackData;

/// <summary>
/// A 2D similarity transform: uniform scale, rotation, translation and an
/// optional mirror. It deliberately cannot stretch one axis more than the
/// other, so fitting a reference image with it can never deform the circuit
/// proportions; any remaining mismatch is reported as RMS error instead.
///
/// Convention:
///   without mirror: x' = A*x - B*y + TranslationX, y' = B*x + A*y + TranslationY
///   with mirror:    x' = A*x + B*y + TranslationX, y' = B*x - A*y + TranslationY
/// The mirror case is what an image needs: image Y grows downwards while
/// world/track Y grows upwards, so image-to-world fits normally come out
/// mirrored. That is expected, not an error.
/// </summary>
public sealed record SimilarityTransform2D(
    double A,
    double B,
    double TranslationX,
    double TranslationY,
    bool Mirrored)
{
    /// <summary>Uniform scale factor: destination units per source unit.</summary>
    public double Scale => Math.Sqrt((A * A) + (B * B));

    /// <summary>Rotation of the (A, B) pair, in degrees, in (-180, 180].</summary>
    public double RotationDegrees => Math.Atan2(B, A) * 180d / Math.PI;

    public bool IsValid =>
        double.IsFinite(A) && double.IsFinite(B) &&
        double.IsFinite(TranslationX) && double.IsFinite(TranslationY) &&
        Scale > 0;

    public TrackCoordinate Apply(TrackCoordinate point) => Mirrored
        ? new TrackCoordinate(
            (A * point.X) + (B * point.Y) + TranslationX,
            (B * point.X) - (A * point.Y) + TranslationY)
        : new TrackCoordinate(
            (A * point.X) - (B * point.Y) + TranslationX,
            (B * point.X) + (A * point.Y) + TranslationY);

    /// <summary>The transform that undoes this one (same mirror flag).</summary>
    /// <exception cref="InvalidOperationException">The transform is degenerate (zero or non-finite scale).</exception>
    public SimilarityTransform2D Inverse()
    {
        if (!IsValid)
            throw new InvalidOperationException("Una transformación degenerada no tiene inversa.");

        var scaleSquared = (A * A) + (B * B);
        // Without mirror the matrix is [[A,-B],[B,A]] and its inverse is
        // [[A,B],[-B,A]] / (A²+B²), i.e. A' = A/S, B' = -B/S.
        // With mirror the matrix is [[A,B],[B,-A]], which is its own inverse
        // up to the scale: A' = A/S, B' = B/S.
        var inverseA = A / scaleSquared;
        var inverseB = (Mirrored ? B : -B) / scaleSquared;
        var inverse = new SimilarityTransform2D(inverseA, inverseB, 0, 0, Mirrored);
        var back = inverse.Apply(new TrackCoordinate(TranslationX, TranslationY));
        return inverse with { TranslationX = -back.X, TranslationY = -back.Y };
    }

    /// <summary>
    /// Least-squares similarity fit (2D Procrustes) over point pairs. Both the
    /// mirrored and the non-mirrored variant are fitted and the one with the
    /// lower RMS error wins (ties prefer no mirror). Needs at least two pairs,
    /// finite coordinates and source points that are not all the same point.
    /// With exactly two pairs the fit is always exact (RMS 0), so the RMS only
    /// says something about quality from three pairs upwards.
    /// </summary>
    public static bool TryFit(
        IReadOnlyList<(TrackCoordinate Source, TrackCoordinate Destination)> pairs,
        out SimilarityTransform2D? transform,
        out double rmsError)
    {
        transform = null;
        rmsError = double.NaN;

        if (pairs is null || pairs.Count < 2)
            return false;

        var plainOk = TryFitVariant(pairs, mirrored: false, out var plain, out var plainRms);
        var mirroredOk = TryFitVariant(pairs, mirrored: true, out var mirrored, out var mirroredRms);

        if (plainOk && (!mirroredOk || plainRms <= mirroredRms))
        {
            transform = plain;
            rmsError = plainRms;
            return true;
        }

        if (mirroredOk)
        {
            transform = mirrored;
            rmsError = mirroredRms;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Fits a similarity transform between two closed loops (for example a
    /// vector outline traced over a reference image, in pixels, and the
    /// learned centerline, in metres) without needing to know where either
    /// loop starts or which way round it was traced.
    ///
    /// Both loops are resampled to the same number of points by normalized
    /// arc length; every start offset and both traversal senses are tried,
    /// then the winning offset is refined to a fraction of a resampling step.
    /// The RMS error is in destination units.
    /// </summary>
    public static bool TryFitClosedLoops(
        IReadOnlyList<TrackCoordinate> sourceLoop,
        IReadOnlyList<TrackCoordinate> destinationLoop,
        out SimilarityTransform2D? transform,
        out double rmsError)
    {
        transform = null;
        rmsError = double.NaN;

        if (!ClosedLoop.TryPrepare(sourceLoop, out var source) || source is null ||
            !ClosedLoop.TryPrepare(destinationLoop, out var destination) || destination is null)
            return false;

        const int sampleCount = 128;
        var sourceSamples = new TrackCoordinate[sampleCount];
        for (var i = 0; i < sampleCount; i++)
            sourceSamples[i] = source.SampleAt(i / (double)sampleCount);

        var pairs = new (TrackCoordinate Source, TrackCoordinate Destination)[sampleCount];

        bool Evaluate(double phase, bool reversed, out SimilarityTransform2D? candidate, out double candidateRms)
        {
            for (var i = 0; i < sampleCount; i++)
            {
                var fraction = reversed
                    ? phase - (i / (double)sampleCount)
                    : phase + (i / (double)sampleCount);
                pairs[i] = (sourceSamples[i], destination.SampleAt(fraction));
            }

            return TryFit(pairs, out candidate, out candidateRms);
        }

        SimilarityTransform2D? best = null;
        var bestRms = double.PositiveInfinity;
        var bestPhase = 0d;
        var bestReversed = false;

        for (var reversedIndex = 0; reversedIndex < 2; reversedIndex++)
        {
            var reversed = reversedIndex == 1;
            for (var shift = 0; shift < sampleCount; shift++)
            {
                var phase = shift / (double)sampleCount;
                if (Evaluate(phase, reversed, out var candidate, out var candidateRms) &&
                    candidate is not null && candidateRms < bestRms)
                {
                    best = candidate;
                    bestRms = candidateRms;
                    bestPhase = phase;
                    bestReversed = reversed;
                }
            }
        }

        if (best is null)
            return false;

        // The coarse search only lands within one resampling step (1/128 of a
        // lap) of the true start offset, which alone can cost several metres
        // of RMS on a long circuit. Halve the step repeatedly around the best
        // phase so the reported RMS reflects the shape match, not the grid.
        var step = 1d / sampleCount;
        for (var refinement = 0; refinement < 10; refinement++)
        {
            step /= 2;
            foreach (var phase in new[] { bestPhase - step, bestPhase + step })
            {
                if (Evaluate(phase, bestReversed, out var candidate, out var candidateRms) &&
                    candidate is not null && candidateRms < bestRms)
                {
                    best = candidate;
                    bestRms = candidateRms;
                    bestPhase = phase;
                }
            }
        }

        transform = best;
        rmsError = bestRms;
        return true;
    }

    private static bool TryFitVariant(
        IReadOnlyList<(TrackCoordinate Source, TrackCoordinate Destination)> pairs,
        bool mirrored,
        out SimilarityTransform2D? transform,
        out double rmsError)
    {
        transform = null;
        rmsError = double.NaN;

        double sourceMeanX = 0, sourceMeanY = 0, destinationMeanX = 0, destinationMeanY = 0;
        foreach (var (source, destination) in pairs)
        {
            if (!double.IsFinite(source.X) || !double.IsFinite(source.Y) ||
                !double.IsFinite(destination.X) || !double.IsFinite(destination.Y))
                return false;

            sourceMeanX += source.X;
            sourceMeanY += source.Y;
            destinationMeanX += destination.X;
            destinationMeanY += destination.Y;
        }

        sourceMeanX /= pairs.Count;
        sourceMeanY /= pairs.Count;
        destinationMeanX /= pairs.Count;
        destinationMeanY /= pairs.Count;

        double sourceVariance = 0, aNumerator = 0, bNumerator = 0;
        foreach (var (source, destination) in pairs)
        {
            var x = source.X - sourceMeanX;
            var y = source.Y - sourceMeanY;
            var u = destination.X - destinationMeanX;
            var v = destination.Y - destinationMeanY;

            sourceVariance += (x * x) + (y * y);
            if (mirrored)
            {
                // u = A*x + B*y, v = B*x - A*y
                aNumerator += (x * u) - (y * v);
                bNumerator += (y * u) + (x * v);
            }
            else
            {
                // u = A*x - B*y, v = B*x + A*y
                aNumerator += (x * u) + (y * v);
                bNumerator += (x * v) - (y * u);
            }
        }

        // All source points identical (or numerically indistinguishable):
        // scale and rotation are undefined.
        if (!double.IsFinite(sourceVariance) || sourceVariance <= 0)
            return false;

        var a = aNumerator / sourceVariance;
        var b = bNumerator / sourceVariance;

        var withoutTranslation = new SimilarityTransform2D(a, b, 0, 0, mirrored);
        var mappedMean = withoutTranslation.Apply(new TrackCoordinate(sourceMeanX, sourceMeanY));
        var candidate = withoutTranslation with
        {
            TranslationX = destinationMeanX - mappedMean.X,
            TranslationY = destinationMeanY - mappedMean.Y
        };

        // A zero scale means every destination point was the same point:
        // that collapses the image to a dot and has no inverse.
        if (!candidate.IsValid)
            return false;

        double squaredError = 0;
        foreach (var (source, destination) in pairs)
        {
            var mapped = candidate.Apply(source);
            var dx = mapped.X - destination.X;
            var dy = mapped.Y - destination.Y;
            squaredError += (dx * dx) + (dy * dy);
        }

        var rms = Math.Sqrt(squaredError / pairs.Count);
        if (!double.IsFinite(rms))
            return false;

        transform = candidate;
        rmsError = rms;
        return true;
    }

    /// <summary>A closed polyline prepared for sampling by normalized arc length.</summary>
    private sealed class ClosedLoop
    {
        private readonly TrackCoordinate[] _points;
        private readonly double[] _segmentStarts;
        private readonly double _totalLength;

        private ClosedLoop(TrackCoordinate[] points, double[] segmentStarts, double totalLength)
        {
            _points = points;
            _segmentStarts = segmentStarts;
            _totalLength = totalLength;
        }

        public static bool TryPrepare(IReadOnlyList<TrackCoordinate>? loop, out ClosedLoop? prepared)
        {
            prepared = null;
            if (loop is null)
                return false;

            var count = loop.Count;
            if (count >= 2 && loop[^1].Equals(loop[0]))
                count--;

            if (count < 3)
                return false;

            var points = new TrackCoordinate[count];
            for (var i = 0; i < count; i++)
            {
                if (!double.IsFinite(loop[i].X) || !double.IsFinite(loop[i].Y))
                    return false;

                points[i] = loop[i];
            }

            var segmentStarts = new double[count + 1];
            var total = 0d;
            for (var i = 0; i < count; i++)
            {
                segmentStarts[i] = total;
                var next = points[(i + 1) % count];
                var dx = next.X - points[i].X;
                var dy = next.Y - points[i].Y;
                total += Math.Sqrt((dx * dx) + (dy * dy));
            }

            segmentStarts[count] = total;
            if (!double.IsFinite(total) || total <= 0)
                return false;

            prepared = new ClosedLoop(points, segmentStarts, total);
            return true;
        }

        /// <summary>Point at a fraction of the loop length; any real fraction wraps.</summary>
        public TrackCoordinate SampleAt(double fraction)
        {
            var wrapped = fraction - Math.Floor(fraction);
            var distance = wrapped * _totalLength;

            // Last segment whose start is <= distance.
            var low = 0;
            var high = _points.Length - 1;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (_segmentStarts[middle] <= distance)
                    low = middle;
                else
                    high = middle - 1;
            }

            var start = _points[low];
            var end = _points[(low + 1) % _points.Length];
            var segmentLength = _segmentStarts[low + 1] - _segmentStarts[low];
            if (segmentLength <= 0)
                return start;

            var t = (distance - _segmentStarts[low]) / segmentLength;
            return new TrackCoordinate(
                start.X + ((end.X - start.X) * t),
                start.Y + ((end.Y - start.Y) * t));
        }
    }
}
