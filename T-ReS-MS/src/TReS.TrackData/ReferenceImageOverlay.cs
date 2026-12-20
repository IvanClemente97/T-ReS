using System;
using System.Collections.Generic;

namespace TReS.TrackData;

/// <summary>
/// One calibration point on a reference image. ImageX/ImageY are pixels in
/// the image (origin top-left, Y downwards, as every image editor reports
/// them). The same physical spot on the circuit is identified either by its
/// world/track-plane coordinates (WorldX/WorldY, in metres, the same space
/// the learned outline and the car positions live in) or by its lap progress
/// (LapProgress, 0 at start/finish, 0.5 halfway round the lap by arc
/// length). A point may carry both; world coordinates win when resolving.
/// </summary>
public sealed record ReferenceCalibrationPoint(
    double ImageX,
    double ImageY,
    double? WorldX,
    double? WorldY,
    double? LapProgress);

/// <summary>
/// A user-supplied reference image of a circuit (for example the official
/// track map) plus whatever calibration data the user provided to place it
/// over the learned outline. The image file itself is never shipped with the
/// app: it lives in the user's tracks folder next to the JSON that declares
/// it, and <see cref="ImagePath"/> is that resolved absolute path.
///
/// Calibration can come from, in order of preference when resolving: a direct
/// image-to-world transform, calibration points with world coordinates,
/// calibration points with lap progress (resolved against a learned/catalog
/// centerline), or a vector outline traced over the image in pixels.
/// </summary>
public sealed record TrackReferenceImage(
    string SimulatorId,
    string TrackId,
    string DisplayName,
    string? Layout,
    string ImagePath,
    double Opacity,
    IReadOnlyList<ReferenceCalibrationPoint> CalibrationPoints,
    IReadOnlyList<TrackCoordinate> VectorOutline,
    SimilarityTransform2D? DirectTransform);

/// <summary>
/// A reference image with its image-pixels-to-world-metres transform worked
/// out. <see cref="RmsErrorMeters"/> is how far the calibration data sits
/// from the fitted transform on average; it is null for a direct transform,
/// where there is nothing to measure the fit against. <see cref="Method"/>
/// is a short Spanish label for the UI.
/// </summary>
public sealed record ResolvedReferenceOverlay(
    TrackReferenceImage Reference,
    SimilarityTransform2D ImageToWorld,
    double? RmsErrorMeters,
    string Method);

public static class ReferenceImageOverlay
{
    /// <summary>
    /// Works out how to place <paramref name="reference"/> over the world
    /// coordinates of <paramref name="learnedOrCatalogDefinition"/> (the
    /// learned outline when there is one, otherwise a catalog definition).
    /// Priority: direct transform, then calibration points with world
    /// coordinates, then calibration points with lap progress, then the
    /// vector outline fitted by arc length. The last two need a definition;
    /// without one the error says so instead of guessing.
    ///
    /// A raster image on its own carries no coordinates, so with none of
    /// these calibration inputs there is nothing honest to resolve and this
    /// returns false with an explanation.
    /// </summary>
    public static bool TryResolveReferenceOverlay(
        TrackReferenceImage reference,
        TrackDefinition? learnedOrCatalogDefinition,
        out ResolvedReferenceOverlay? resolved,
        out string? error)
    {
        resolved = null;
        error = null;

        if (reference is null)
        {
            error = "falta la imagen de referencia.";
            return false;
        }

        string? firstFailure = null;

        if (reference.DirectTransform is not null)
        {
            if (reference.DirectTransform.IsValid)
            {
                resolved = new ResolvedReferenceOverlay(
                    reference, reference.DirectTransform, null, "transformación directa");
                return true;
            }

            firstFailure = "la transformación directa no es válida (escala cero o valores no finitos).";
        }

        var calibrationPoints = reference.CalibrationPoints ?? Array.Empty<ReferenceCalibrationPoint>();

        // Calibration points pinned to world coordinates need no definition:
        // image pixels -> world metres directly.
        var worldPairs = new List<(TrackCoordinate Source, TrackCoordinate Destination)>();
        foreach (var point in calibrationPoints)
        {
            if (point.WorldX is double worldX && point.WorldY is double worldY &&
                double.IsFinite(point.ImageX) && double.IsFinite(point.ImageY) &&
                double.IsFinite(worldX) && double.IsFinite(worldY))
            {
                worldPairs.Add((
                    new TrackCoordinate(point.ImageX, point.ImageY),
                    new TrackCoordinate(worldX, worldY)));
            }
        }

        if (worldPairs.Count >= 2)
        {
            if (SimilarityTransform2D.TryFit(worldPairs, out var transform, out var rms) &&
                transform is not null)
            {
                resolved = new ResolvedReferenceOverlay(
                    reference, transform, rms, "puntos de calibración");
                return true;
            }

            firstFailure ??=
                "los puntos de calibración con coordenadas del mundo no definen una transformación " +
                "(¿dos puntos en el mismo píxel?).";
        }

        // Calibration points pinned by lap progress: the destination of each
        // point is that fraction of arc length along the definition's
        // centerline, which is why the learned outline must start at
        // start/finish for this to line up with real lap progress.
        var progressPoints = new List<ReferenceCalibrationPoint>();
        foreach (var point in calibrationPoints)
        {
            if (point.LapProgress is double progress &&
                double.IsFinite(point.ImageX) && double.IsFinite(point.ImageY) &&
                double.IsFinite(progress) && progress is >= 0 and <= 1)
            {
                progressPoints.Add(point);
            }
        }

        if (progressPoints.Count >= 2)
        {
            if (learnedOrCatalogDefinition is null)
            {
                firstFailure ??=
                    "los puntos por fracción de vuelta necesitan el trazado aprendido (o una definición " +
                    "del catálogo) de este circuito: da primero una vuelta completa para aprenderlo.";
            }
            else
            {
                var progressPairs = new List<(TrackCoordinate Source, TrackCoordinate Destination)>();
                var projectionFailed = false;
                foreach (var point in progressPoints)
                {
                    if (!TrackMapProjection.TryProjectProgress(
                            learnedOrCatalogDefinition, point.LapProgress!.Value, out var destination))
                    {
                        projectionFailed = true;
                        break;
                    }

                    progressPairs.Add((
                        new TrackCoordinate(point.ImageX, point.ImageY), destination));
                }

                if (projectionFailed)
                {
                    firstFailure ??=
                        "el trazado aportado no permite proyectar fracciones de vuelta " +
                        "(centerline demasiado corta o no finita).";
                }
                else if (SimilarityTransform2D.TryFit(progressPairs, out var transform, out var rms) &&
                         transform is not null)
                {
                    resolved = new ResolvedReferenceOverlay(
                        reference, transform, rms, "puntos por fracción de vuelta");
                    return true;
                }
                else
                {
                    firstFailure ??=
                        "los puntos por fracción de vuelta no definen una transformación " +
                        "(¿dos puntos en el mismo píxel o en la misma fracción?).";
                }
            }
        }

        var vectorOutline = reference.VectorOutline ?? Array.Empty<TrackCoordinate>();
        if (vectorOutline.Count >= 8)
        {
            if (learnedOrCatalogDefinition is null)
            {
                firstFailure ??=
                    "el contorno vectorial necesita el trazado aprendido (o una definición del " +
                    "catálogo) de este circuito: da primero una vuelta completa para aprenderlo.";
            }
            else if (SimilarityTransform2D.TryFitClosedLoops(
                         vectorOutline, learnedOrCatalogDefinition.Centerline,
                         out var transform, out var rms) &&
                     transform is not null)
            {
                resolved = new ResolvedReferenceOverlay(
                    reference, transform, rms, "contorno vectorial ajustado por longitud de arco");
                return true;
            }
            else
            {
                firstFailure ??=
                    "el contorno vectorial no se pudo ajustar al trazado (¿puntos repetidos o trazado inválido?).";
            }
        }

        error = firstFailure ??
            "la imagen no trae calibración suficiente: hacen falta una transformación directa, " +
            "al menos 2 puntos de calibración (recomendado 3-4) o un contorno vectorial de " +
            $"al menos 8 puntos (hay {calibrationPoints.Count} puntos y {vectorOutline.Count} del contorno). " +
            "Una imagen por sí sola no trae coordenadas, así que no hay calibración automática posible.";
        return false;
    }
}
