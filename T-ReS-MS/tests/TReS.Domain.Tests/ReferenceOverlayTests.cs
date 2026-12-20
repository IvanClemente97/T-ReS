using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TReS.TrackData;
using Xunit;

namespace TReS.Domain.Tests;

public sealed class ReferenceOverlayTests
{
    [Fact]
    public void TryFit_recovers_rotation_scale_and_translation_with_small_noise()
    {
        var expected = FromScaleRotation(scale: 2, rotationDegrees: 30, 1000, -500, mirrored: false);
        var sources = new[]
        {
            new TrackCoordinate(0, 0),
            new TrackCoordinate(100, 0),
            new TrackCoordinate(0, 80),
            new TrackCoordinate(100, 80),
            new TrackCoordinate(50, 30)
        };
        var noise = new[]
        {
            new TrackCoordinate(0.3, -0.2),
            new TrackCoordinate(-0.2, 0.25),
            new TrackCoordinate(0.1, 0.3),
            new TrackCoordinate(-0.3, -0.1),
            new TrackCoordinate(0.2, 0.15)
        };
        var pairs = sources.Select((source, i) =>
        {
            var mapped = expected.Apply(source);
            return (source, new TrackCoordinate(mapped.X + noise[i].X, mapped.Y + noise[i].Y));
        }).ToArray();

        Assert.True(SimilarityTransform2D.TryFit(pairs, out var fitted, out var rms));

        Assert.NotNull(fitted);
        Assert.False(fitted!.Mirrored);
        Assert.Equal(2, fitted.Scale, precision: 2);
        Assert.Equal(30, fitted.RotationDegrees, precision: 0);
        Assert.True(rms < 0.6, $"RMS {rms} debería ser pequeño con ruido de ~0,3 m.");
        var probe = fitted.Apply(new TrackCoordinate(40, 60));
        var expectedProbe = expected.Apply(new TrackCoordinate(40, 60));
        Assert.Equal(expectedProbe.X, probe.X, precision: 0);
        Assert.Equal(expectedProbe.Y, probe.Y, precision: 0);
    }

    [Fact]
    public void TryFit_recovers_mirrored_transform_and_inverse_round_trips()
    {
        // Image pixels (Y downwards) to world metres (Y upwards) is the
        // mirrored case: it must be found, not forced into a rotation.
        var expected = FromScaleRotation(scale: 1.5, rotationDegrees: -20, 300, 700, mirrored: true);
        var sources = new[]
        {
            new TrackCoordinate(10, 20),
            new TrackCoordinate(400, 30),
            new TrackCoordinate(60, 300),
            new TrackCoordinate(380, 280)
        };
        var pairs = sources.Select(source => (source, expected.Apply(source))).ToArray();

        Assert.True(SimilarityTransform2D.TryFit(pairs, out var fitted, out var rms));

        Assert.NotNull(fitted);
        Assert.True(fitted!.Mirrored);
        Assert.Equal(1.5, fitted.Scale, precision: 6);
        Assert.Equal(-20, fitted.RotationDegrees, precision: 4);
        Assert.True(rms < 1e-6, $"RMS {rms} debería ser ~0 sin ruido.");

        var point = new TrackCoordinate(123, 45);
        var roundTrip = fitted.Inverse().Apply(fitted.Apply(point));
        Assert.Equal(point.X, roundTrip.X, precision: 6);
        Assert.Equal(point.Y, roundTrip.Y, precision: 6);
    }

    [Fact]
    public void TryFit_rejects_degenerate_inputs()
    {
        Assert.False(SimilarityTransform2D.TryFit(
            new[] { (new TrackCoordinate(0, 0), new TrackCoordinate(1, 1)) },
            out var single, out _));
        Assert.Null(single);

        // Every source point the same: scale/rotation are undefined.
        Assert.False(SimilarityTransform2D.TryFit(
            new[]
            {
                (new TrackCoordinate(5, 5), new TrackCoordinate(0, 0)),
                (new TrackCoordinate(5, 5), new TrackCoordinate(10, 0))
            },
            out _, out _));

        Assert.False(SimilarityTransform2D.TryFit(
            new[]
            {
                (new TrackCoordinate(0, 0), new TrackCoordinate(0, 0)),
                (new TrackCoordinate(double.NaN, 0), new TrackCoordinate(10, 0))
            },
            out _, out _));
    }

    [Fact]
    public void TryFitClosedLoops_recovers_transform_despite_start_shift_and_reversed_sense()
    {
        var source = IrregularLoop();
        var expected = FromScaleRotation(scale: 2.5, rotationDegrees: 40, -800, 1200, mirrored: false);

        // Destination traced from a different starting point and in the
        // opposite direction, as a hand-traced vector outline would be.
        var destination = source.Select(point => expected.Apply(point)).ToArray();
        var shifted = destination.Skip(17).Concat(destination.Take(17)).Reverse().ToArray();

        Assert.True(SimilarityTransform2D.TryFitClosedLoops(source, shifted, out var fitted, out var rms));

        Assert.NotNull(fitted);
        Assert.False(fitted!.Mirrored);
        Assert.Equal(2.5, fitted.Scale, precision: 2);
        Assert.Equal(40, fitted.RotationDegrees, precision: 1);
        Assert.True(rms < 2, $"RMS {rms} m debería ser pequeño para el mismo bucle transformado.");
        var mapped = fitted.Apply(source[0]);
        var expectedMapped = expected.Apply(source[0]);
        Assert.Equal(expectedMapped.X, mapped.X, precision: 0);
        Assert.Equal(expectedMapped.Y, mapped.Y, precision: 0);
    }

    [Fact]
    public void Catalog_loads_reference_image_without_centerline_and_resolves_image_path()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "melbourne.png"), new byte[] { 1, 2, 3 });
            File.WriteAllText(Path.Combine(directory, "a-melbourne.json"), """
                {
                  "simulatorId": "f1",
                  "trackId": "melbourne",
                  "displayName": "Melbourne",
                  "referenceImage": {
                    "file": "melbourne.png",
                    "opacity": 1.7,
                    "calibrationPoints": [
                      { "imageX": 180, "imageY": 470, "lapProgress": 0.0 },
                      { "imageX": 760, "imageY": 430, "lapProgress": 0.17 },
                      { "imageX": 420, "imageY": 90, "lapProgress": 0.64 }
                    ]
                  }
                }
                """);
            // Same identity again: the first reference wins, this is an error.
            File.WriteAllText(Path.Combine(directory, "b-duplicate.json"), """
                {
                  "simulatorId": "f1",
                  "trackId": "melbourne",
                  "displayName": "Melbourne",
                  "referenceImage": { "file": "melbourne.png", "opacity": 0.5 }
                }
                """);
            File.WriteAllText(Path.Combine(directory, "broken.json"), "{ esto no es json");
            File.WriteAllText(Path.Combine(directory, "bad-extension.json"), """
                {
                  "simulatorId": "f1",
                  "trackId": "silverstone",
                  "displayName": "Silverstone",
                  "referenceImage": { "file": "silverstone.gif" }
                }
                """);

            var catalog = TrackDefinitionCatalog.Load(directory);

            Assert.Equal(0, catalog.Count);
            var reference = Assert.Single(catalog.ReferenceImages);
            Assert.Equal(Path.Combine(directory, "melbourne.png"), reference.ImagePath);
            Assert.Equal(1, reference.Opacity); // clamped from 1.7
            Assert.Equal(3, reference.CalibrationPoints.Count);
            Assert.Contains(catalog.LoadErrors, error => error.Contains("b-duplicate.json"));
            Assert.Contains(catalog.LoadErrors, error => error.Contains("broken.json"));
            Assert.Contains(catalog.LoadErrors, error => error.Contains("bad-extension.json"));

            // The simulator reports a numeric trackId: displayName still matches.
            Assert.True(catalog.TryGetReferenceImage("f1", "0", "Melbourne", null, out var byName));
            Assert.Same(reference, byName);
            Assert.False(catalog.TryGetReferenceImage("f1", "0", "Silverstone", null, out _));
            Assert.False(catalog.TryGetReferenceImage("lmu", "melbourne", "Melbourne", null, out _));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Catalog_loads_centerline_and_reference_from_the_same_file()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "spa.json"), """
                {
                  "simulatorId": "lmu",
                  "trackId": "spa",
                  "displayName": "Spa",
                  "centerline": [ { "x": 0, "y": 0 }, { "x": 1000, "y": 0 }, { "x": 1000, "y": 500 }, { "x": 0, "y": 500 } ],
                  "referenceImage": {
                    "file": "spa.jpg",
                    "transform": { "a": 2, "b": 0, "translationX": 10, "translationY": -20, "mirrored": true }
                  }
                }
                """);

            var catalog = TrackDefinitionCatalog.Load(directory);

            Assert.Empty(catalog.LoadErrors);
            Assert.Equal(1, catalog.Count);
            var reference = Assert.Single(catalog.ReferenceImages);
            Assert.Equal(0.85, reference.Opacity); // default
            Assert.NotNull(reference.DirectTransform);
            Assert.True(reference.DirectTransform!.Mirrored);
            Assert.Equal(2, reference.DirectTransform.Scale, precision: 6);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TryResolve_prefers_direct_transform_then_world_points()
    {
        var direct = new SimilarityTransform2D(3, 0, 10, 20, Mirrored: false);
        var withDirect = MakeReference(
            calibrationPoints: new[]
            {
                new ReferenceCalibrationPoint(0, 0, 0, 0, null),
                new ReferenceCalibrationPoint(100, 0, 100, 0, null)
            },
            directTransform: direct);

        Assert.True(ReferenceImageOverlay.TryResolveReferenceOverlay(
            withDirect, null, out var resolvedDirect, out var directError));
        Assert.Null(directError);
        Assert.Equal("transformación directa", resolvedDirect!.Method);
        Assert.Null(resolvedDirect.RmsErrorMeters);
        Assert.Same(direct, resolvedDirect.ImageToWorld);

        var expected = FromScaleRotation(scale: 2, rotationDegrees: 10, 500, -300, mirrored: true);
        var imagePoints = new[]
        {
            new TrackCoordinate(0, 0),
            new TrackCoordinate(500, 0),
            new TrackCoordinate(100, 400)
        };
        var withWorldPoints = MakeReference(calibrationPoints: imagePoints.Select(point =>
        {
            var world = expected.Apply(point);
            return new ReferenceCalibrationPoint(point.X, point.Y, world.X, world.Y, null);
        }).ToArray());

        // World points resolve without any learned definition.
        Assert.True(ReferenceImageOverlay.TryResolveReferenceOverlay(
            withWorldPoints, null, out var resolved, out _));
        Assert.Equal("puntos de calibración", resolved!.Method);
        Assert.True(resolved.RmsErrorMeters < 1e-6);
        Assert.Equal(2, resolved.ImageToWorld.Scale, precision: 6);
        Assert.True(resolved.ImageToWorld.Mirrored);
    }

    [Fact]
    public void TryResolve_with_lap_progress_points_uses_definition_arc_length()
    {
        // Rectangle 1000x500, perimeter 3000: progress 0 -> (0,0),
        // 1/3 -> (1000,0), 1/2 -> (1000,500). Image points are exactly half
        // scale, so the fit must come out as scale 2, no rotation/mirror.
        var definition = new TrackDefinition("f1", "test", "Test", null, new[]
        {
            new TrackCoordinate(0, 0),
            new TrackCoordinate(1000, 0),
            new TrackCoordinate(1000, 500),
            new TrackCoordinate(0, 500)
        });
        var reference = MakeReference(calibrationPoints: new[]
        {
            new ReferenceCalibrationPoint(0, 0, null, null, 0),
            new ReferenceCalibrationPoint(500, 0, null, null, 1d / 3),
            new ReferenceCalibrationPoint(500, 250, null, null, 0.5)
        });

        Assert.True(ReferenceImageOverlay.TryResolveReferenceOverlay(
            reference, definition, out var resolved, out _));
        Assert.Equal("puntos por fracción de vuelta", resolved!.Method);
        Assert.Equal(2, resolved.ImageToWorld.Scale, precision: 4);
        Assert.False(resolved.ImageToWorld.Mirrored);
        Assert.True(resolved.RmsErrorMeters < 0.01);

        // Without a learned/catalog definition there is nothing to project
        // the fractions onto, and the error must say so.
        Assert.False(ReferenceImageOverlay.TryResolveReferenceOverlay(
            reference, null, out var unresolved, out var error));
        Assert.Null(unresolved);
        Assert.NotNull(error);
        Assert.Contains("trazado aprendido", error);
    }

    [Fact]
    public void TryResolve_with_vector_outline_fits_by_arc_length()
    {
        var outline = IrregularLoop();
        var expected = FromScaleRotation(scale: 3, rotationDegrees: -15, 100, 200, mirrored: true);
        var definition = new TrackDefinition("f1", "test", "Test", null,
            outline.Select(point => expected.Apply(point)).ToArray());
        var reference = MakeReference(vectorOutline: outline);

        Assert.True(ReferenceImageOverlay.TryResolveReferenceOverlay(
            reference, definition, out var resolved, out _));
        Assert.Equal("contorno vectorial ajustado por longitud de arco", resolved!.Method);
        Assert.Equal(3, resolved.ImageToWorld.Scale, precision: 2);
        Assert.True(resolved.ImageToWorld.Mirrored);
        Assert.True(resolved.RmsErrorMeters < 2);
    }

    [Fact]
    public void TryResolve_without_calibration_explains_that_an_image_has_no_coordinates()
    {
        var reference = MakeReference();
        Assert.False(ReferenceImageOverlay.TryResolveReferenceOverlay(
            reference, null, out _, out var error));
        Assert.NotNull(error);
        Assert.Contains("no trae coordenadas", error);
    }

    [Fact]
    public void Learned_version_defaults_to_1_for_old_files_and_reads_explicit_versions()
    {
        var directory = CreateTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(directory, "learned-old.json"), """
                {
                  "simulatorId": "f1", "trackId": "old", "displayName": "Old",
                  "learned": true,
                  "centerline": [ { "x": 0, "y": 0 }, { "x": 100, "y": 0 }, { "x": 0, "y": 100 } ]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "learned-current.json"), """
                {
                  "simulatorId": "f1", "trackId": "current", "displayName": "Current",
                  "learned": true, "learnedVersion": 2, "sampleDistanceMeters": 1.5,
                  "centerline": [ { "x": 0, "y": 0 }, { "x": 100, "y": 0 }, { "x": 0, "y": 100 } ]
                }
                """);
            File.WriteAllText(Path.Combine(directory, "catalog.json"), """
                {
                  "simulatorId": "f1", "trackId": "catalog", "displayName": "Catalog",
                  "learnedVersion": 2,
                  "centerline": [ { "x": 0, "y": 0 }, { "x": 100, "y": 0 }, { "x": 0, "y": 100 } ]
                }
                """);

            var catalog = TrackDefinitionCatalog.Load(directory);

            Assert.Empty(catalog.LoadErrors);
            Assert.True(catalog.TryGet("f1", "old", "Old", null, out var old));
            Assert.Equal(1, old!.LearnedVersion);
            Assert.True(old.LearnedVersion < LearnedTrackOutlineStore.CurrentLearnedVersion);
            Assert.True(catalog.TryGet("f1", "current", "Current", null, out var current));
            Assert.Equal(2, current!.LearnedVersion);
            Assert.Equal(LearnedTrackOutlineStore.CurrentLearnedVersion, current.LearnedVersion);
            Assert.True(catalog.TryGet("f1", "catalog", "Catalog", null, out var plain));
            Assert.Equal(0, plain!.LearnedVersion);
            Assert.False(plain.IsLearnedOutline);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Saved_learned_outline_carries_current_version_and_sample_distance()
    {
        var directory = CreateTempDirectory();
        try
        {
            var identity = new TrackIdentity("f1", "0", null, "Melbourne");
            var points = IrregularLoop();
            var path = LearnedTrackOutlineStore.Save(directory, identity, points);

            var json = File.ReadAllText(path);
            Assert.Contains("\"learnedVersion\": 2", json);
            Assert.Contains("\"sampleDistanceMeters\": 1.5", json);

            var catalog = TrackDefinitionCatalog.Load(directory);
            Assert.True(catalog.TryGet("f1", "0", "Melbourne", null, out var loaded));
            Assert.Equal(LearnedTrackOutlineStore.CurrentLearnedVersion, loaded!.LearnedVersion);

            var definition = LearnedTrackOutlineStore.ToDefinition(identity, points);
            Assert.Equal(LearnedTrackOutlineStore.CurrentLearnedVersion, definition.LearnedVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Closed_outline_starts_at_start_finish_and_reset_relearns()
    {
        var recorder = new TrackOutlineRecorder();
        var identity = new TrackIdentity("f1", "0", null, "Melbourne");
        const double radius = 500;

        // Recording starts at 40% of the lap; the closed outline must still
        // begin at start/finish (angle 0, point (radius, 0)) so projecting
        // lap progress along it matches the game's progress.
        TrackOutlineState? state = null;
        const int steps = 720;
        for (var step = 0; step <= steps && state?.IsClosed != true; step++)
        {
            var fraction = step / (double)steps;
            var progress = (0.4 + fraction) % 1;
            var angle = progress * 2 * Math.PI;
            var point = new TrackCoordinate(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
            var completedLaps = fraction >= 0.6 ? 1 : 0;
            state = recorder.Observe(identity, "f1-car:0", point, progress, completedLaps);
        }

        Assert.NotNull(state);
        Assert.True(state!.IsClosed);
        var first = state.Points[0];
        Assert.True(
            Math.Abs(first.X - radius) < 30 && Math.Abs(first.Y) < 30,
            $"El trazado debería empezar en meta ({radius}, 0) y empieza en ({first.X}, {first.Y}).");

        var definition = LearnedTrackOutlineStore.ToDefinition(identity, state.Points);
        Assert.True(TrackMapProjection.TryProjectProgress(definition, 0.25, out var quarter));
        Assert.True(
            Math.Abs(quarter.X) < 40 && Math.Abs(quarter.Y - radius) < 40,
            $"El 25% de vuelta debería caer en (0, {radius}) y cae en ({quarter.X}, {quarter.Y}).");

        // Explicit reset (the relearn button) forgets even a closed outline.
        recorder.Reset();
        var afterReset = recorder.Observe(identity, "f1-car:0",
            new TrackCoordinate(radius, 0), 0, 0);
        Assert.NotNull(afterReset);
        Assert.Single(afterReset!.Points);
        Assert.False(afterReset.IsClosed);
        Assert.Equal(1d / 72, afterReset.Coverage, precision: 6); // solo el bin de progreso 0
    }

    private static SimilarityTransform2D FromScaleRotation(
        double scale, double rotationDegrees, double translationX, double translationY, bool mirrored)
    {
        var radians = rotationDegrees * Math.PI / 180;
        return new SimilarityTransform2D(
            scale * Math.Cos(radians), scale * Math.Sin(radians),
            translationX, translationY, mirrored);
    }

    private static TrackCoordinate[] IrregularLoop()
    {
        // Asymmetric closed loop so arc-length alignment has one clear answer.
        var points = new List<TrackCoordinate>();
        const int count = 64;
        for (var i = 0; i < count; i++)
        {
            var angle = i / (double)count * 2 * Math.PI;
            var radius = 600 + (150 * Math.Cos(angle)) + (80 * Math.Sin(2 * angle));
            points.Add(new TrackCoordinate(
                Math.Cos(angle) * radius,
                Math.Sin(angle) * radius * 0.6));
        }

        return points.ToArray();
    }

    private static TrackReferenceImage MakeReference(
        IReadOnlyList<ReferenceCalibrationPoint>? calibrationPoints = null,
        IReadOnlyList<TrackCoordinate>? vectorOutline = null,
        SimilarityTransform2D? directTransform = null) =>
        new(
            "f1", "melbourne", "Melbourne", null,
            Path.Combine(Path.GetTempPath(), "melbourne.png"),
            0.85,
            calibrationPoints ?? Array.Empty<ReferenceCalibrationPoint>(),
            vectorOutline ?? Array.Empty<TrackCoordinate>(),
            directTransform);

    private static string CreateTempDirectory() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), $"tres-overlay-{Guid.NewGuid():N}")).FullName;
}
