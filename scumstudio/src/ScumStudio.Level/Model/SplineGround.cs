using ScumStudio.Core.Geometry;
using ScumStudio.Core.Mathematics;

namespace ScumStudio.Level.Model;

/// <summary>
/// How far the joints of a shaped object made of several pieces are raised or lowered (Follow the ground; Discord, a
/// user: "half of this road is under map, and other half above flying"): a height, cm, and a slope, cm per its whole
/// length, at each of the <see cref="Heights"/>.Count joints spread evenly along it. Its two ends are never moved by it
/// (their own edits put them on the ground), so welds and end handles stay as they are. Between the joints the heights
/// run along one smooth curve through the joint heights and slopes, which a shape cut into another number of pieces
/// since takes its joints from.
/// </summary>
/// <param name="Heights">Height of each joint between the ends, cm (positive up), first joint first.</param>
/// <param name="Slopes">How fast the height changes there, cm per the object's whole length.</param>
public sealed record GroundProfile(IReadOnlyList<float> Heights, IReadOnlyList<float> Slopes)
{
    /// <summary>True when the lists match and hold usable numbers.</summary>
    public bool IsValid =>
        Heights.Count == Slopes.Count && Heights.Count is > 0 and < SplineTiles.MaxPieces
        && Heights.All(h => float.IsFinite(h) && MathF.Abs(h) < 1_000_000f) && Slopes.All(s => float.IsFinite(s) && MathF.Abs(s) < 100_000_000f);

    /// <summary>Height and slope (cm per whole length) at <paramref name="fraction"/> of the length (0 at the start, 1 at the end).</summary>
    public (float Height, float Slope) At(float fraction)
    {
        var spans = Heights.Count + 1;
        var x = Math.Clamp(fraction, 0f, 1f) * spans;
        var i = Math.Min((int)x, spans - 1);
        var u = x - i;
        var (h0, m0) = Knot(i);
        var (h1, m1) = Knot(i + 1);
        var (d0, d1) = (m0 / spans, m1 / spans);
        var (u2, u3) = (u * u, u * u * u);
        var height = ((2 * u3) - (3 * u2) + 1) * h0 + (u3 - (2 * u2) + u) * d0 + ((-2 * u3) + (3 * u2)) * h1 + (u3 - u2) * d1;
        var rate = ((6 * u2) - (6 * u)) * h0 + ((3 * u2) - (4 * u) + 1) * d0 + ((-6 * u2) + (6 * u)) * h1 + ((3 * u2) - (2 * u)) * d1;
        return (height, rate * spans);

        (float, float) Knot(int k) => k <= 0 || k >= spans ? (0f, 0f) : (Heights[k - 1], Slopes[k - 1]);
    }

    /// <summary>True when both are the same within rounding (null: no profile).</summary>
    public static bool AreNearly(GroundProfile? a, GroundProfile? b) =>
        a is null || b is null
            ? a is null && b is null
            : a.Heights.Count == b.Heights.Count && a.Slopes.Count == b.Slopes.Count
              && a.Heights.Zip(b.Heights).All(p => MathF.Abs(p.First - p.Second) < 0.05f)
              && a.Slopes.Zip(b.Slopes).All(p => MathF.Abs(p.First - p.Second) < 0.5f);

    /// <inheritdoc />
    public bool Equals(GroundProfile? other) => other is not null && Heights.SequenceEqual(other.Heights) && Slopes.SequenceEqual(other.Slopes);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Heights.Count, Heights.Count > 0 ? Heights[0] : 0f);
}

/// <summary>
/// A shaped object laid along the ground: the joints of its pieces (<see cref="SplineTiles"/>) raised by its
/// <see cref="GroundProfile"/>, and the shape that puts its ends and every joint on the ground (Follow the ground).
/// Component space of the object (its root at scale 1, upright).
/// </summary>
public static class SplineGround
{
    /// <summary>
    /// <paramref name="pieces"/> (one curve of <paramref name="length"/> cm cut into equal lengths) with each joint raised
    /// by <paramref name="profile"/> and the tangents through it climbing by the profile's slope, the same on both sides of
    /// a joint (no kink).
    /// </summary>
    public static IReadOnlyList<SplineMeshParams> Apply(IReadOnlyList<SplineMeshParams> pieces, float length, GroundProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        if (profile is null || pieces.Count == 0 || length < 1f)
        {
            return pieces;
        }

        var n = pieces.Count;
        var knots = Enumerable.Range(0, n + 1).Select(j => profile.At((float)j / n)).ToArray();
        var draped = new SplineMeshParams[n];
        for (var i = 0; i < n; i++)
        {
            // The tangent is the piece's speed along the curve: a slope per length adds that much climb per its length.
            var p = pieces[i];
            draped[i] = p with
            {
                StartPos = p.StartPos + (FVector.Up * knots[i].Height),
                EndPos = p.EndPos + (FVector.Up * knots[i + 1].Height),
                StartTangent = p.StartTangent + (FVector.Up * (knots[i].Slope * p.StartTangent.Size() / length)),
                EndTangent = p.EndTangent + (FVector.Up * (knots[i + 1].Slope * p.EndTangent.Size() / length)),
            };
        }

        return draped;
    }

    /// <summary>
    /// <paramref name="shape"/> laid along the ground: its two ends at the heights <paramref name="target"/> gives for them
    /// and leaving as steeply as the ground runs there (the push handles next to them raised or lowered), and every joint
    /// between its pieces at its height, climbing as the ground does there (<see cref="GroundProfile"/>). Its bend, pushes
    /// sideways and widths stay. Null with no height for some joint (no ground there) or longer legs (stood upright).
    /// </summary>
    /// <param name="meshBounds">The mesh's bounds.</param>
    /// <param name="scale">The actor's scale.</param>
    /// <param name="shape">Its shape now (a profile it has is replaced).</param>
    /// <param name="target">The height (component space, cm) a joint at a point goes to, or null where there is no ground.</param>
    public static Editing.BendValue? Follow(BoundingBox meshBounds, FVector scale, Editing.BendValue shape, Func<FVector, float?> target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (shape.HasLegs)
        {
            return null;
        }

        // The ends onto the ground first: that moves the joints between them a little along the curve.
        var step = MathF.Max(10f, MathF.Min(200f, BendShape.PieceLength(meshBounds, scale) / 4f));
        var shaped = shape with { Ground = null };
        var pieces = BendShape.Pieces(meshBounds, scale, shaped);
        if (Targets(pieces, target, step) is not { } ends)
        {
            return null;
        }

        shaped = shaped with
        {
            Start = shaped.Start with { Move = shaped.Start.Move + (FVector.Up * (ends[0].Height - pieces[0].StartPos.Z)) },
            End = shaped.End with { Move = shaped.End.Move + (FVector.Up * (ends[^1].Height - pieces[^1].EndPos.Z)) },
        };

        // Leaving the ends as the ground runs: the inner control points raised or lowered (which turns only the tangents' climb).
        var flat = BendShape.For(meshBounds, scale, shaped with { Start = shaped.Start with { Lift = 0f }, End = shaped.End with { Lift = 0f } });
        shaped = shaped with
        {
            Start = shaped.Start with { Lift = (Rise(flat.StartTangent, ends[0].Grade) - flat.StartTangent.Z) / 3f },
            End = shaped.End with { Lift = (flat.EndTangent.Z - Rise(flat.EndTangent, ends[^1].Grade)) / 3f },
        };

        // Every joint between the pieces onto the ground, relative to the curve as it now runs.
        var curve = BendShape.For(meshBounds, scale, shaped);
        pieces = SplineTiles.Split(curve, BendShape.PieceLength(meshBounds, scale));
        if (pieces.Count < 2)
        {
            return shaped;
        }

        if (Targets(pieces, target, step) is not { } joints)
        {
            return null;
        }

        var length = SplineTiles.Length(curve);
        var raise = new float[pieces.Count - 1];
        var climb = new float[pieces.Count - 1];
        for (var j = 1; j < pieces.Count; j++)
        {
            var t = pieces[j].StartTangent;
            raise[j - 1] = joints[j].Height - pieces[j].StartPos.Z;
            climb[j - 1] = (Rise(t, joints[j].Grade) - t.Z) * length / MathF.Max(t.Size(), 1e-3f);
        }

        return shaped with { Ground = raise.All(h => MathF.Abs(h) < 0.05f) && climb.All(s => MathF.Abs(s) < 0.5f) ? null : new GroundProfile(raise, climb) };
    }

    /// <summary>The climb (Z) of a tangent of <paramref name="tangent"/>'s run at <paramref name="grade"/> (rise per cm across the ground).</summary>
    private static float Rise(FVector tangent, float grade) => tangent.Size2D() * grade;

    /// <summary>
    /// Where each joint of <paramref name="pieces"/> (both ends included) goes: <paramref name="target"/>'s height, and the
    /// ground's grade along the curve there (measured <paramref name="step"/> cm before and after it). The grade is held
    /// within three times the steeper of the straight climbs to the neighbouring joints, plus 5 %, so a bump right at a
    /// joint cannot tip the pieces beside it. Null when a joint has no height.
    /// </summary>
    private static (float Height, float Grade)[]? Targets(IReadOnlyList<SplineMeshParams> pieces, Func<FVector, float?> target, float step)
    {
        var n = pieces.Count;
        var at = new FVector[n + 1];
        var heights = new float[n + 1];
        for (var j = 0; j <= n; j++)
        {
            at[j] = j < n ? pieces[j].StartPos : pieces[^1].EndPos;
            if (target(at[j]) is not { } z)
            {
                return null;
            }

            heights[j] = z;
        }

        var result = new (float Height, float Grade)[n + 1];
        for (var j = 0; j <= n; j++)
        {
            var tangent = j < n ? pieces[j].StartTangent : pieces[^1].EndTangent;
            var way = new FVector(tangent.X, tangent.Y, 0f).GetSafeNormal();
            var (ahead, behind) = (target(at[j] + (way * step)), target(at[j] - (way * step)));
            var grade = ahead is { } a && behind is { } b ? (a - b) / (2f * step)
                : ahead is { } a1 ? (a1 - heights[j]) / step
                : behind is { } b1 ? (heights[j] - b1) / step
                : 0f;
            var steepest = 0f;
            foreach (var k in new[] { j - 1, j + 1 })
            {
                if (k >= 0 && k <= n && (at[k] - at[j]).Size2D() is var run and > 1f)
                {
                    steepest = MathF.Max(steepest, MathF.Abs(heights[k] - heights[j]) / run);
                }
            }

            var limit = (3f * steepest) + 0.05f;
            result[j] = (heights[j], Math.Clamp(grade, -limit, limit));
        }

        return result;
    }
}
