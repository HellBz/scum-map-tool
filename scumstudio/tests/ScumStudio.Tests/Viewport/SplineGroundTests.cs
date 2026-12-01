using System.Numerics;
using System.Text.Json;
using ScumStudio.Core.Geometry;
using ScumStudio.Core.Mathematics;
using ScumStudio.Level.Editing;
using ScumStudio.Level.Model;
using ScumStudio.Level.Serialization;
using Xunit.Abstractions;

namespace ScumStudio.Tests.Viewport;

/// <summary>
/// Follow the ground and Split in two (Discord, a user: "Its possible to add more spline point? I have only 2 ... half of
/// this road is under map, and other half above flying"): every joint of a long road on uneven ground, no kink, the shape
/// journaled, carried by copies, and cut in two where it was.
/// </summary>
public sealed class SplineGroundTests(ITestOutputHelper output)
{
    // The game's Asphalt_Road_02: 11.72 m long on X, 6.28 m wide, 3.46 cm under its pivot to 8 cm over it.
    private static readonly BoundingBox Road = new(new Vector3(-585.95f, -313.82f, -3.46f), new Vector3(585.95f, 313.81f, 8f));

    /// <summary>Uneven ground (component space, cm): a long rise and a 60 m wave across the road's way.</summary>
    private static float Ground(FVector p) => (0.04f * p.X) + (250f * MathF.Sin(p.X / 950f)) + (40f * MathF.Cos(p.Y / 700f));

    /// <summary>The road made 60 m long by dragging its end handle on (as the user did): one straight curve cut into five pieces.</summary>
    private static BendValue Long => new(0f, End: new SplineEnd(new FVector(6000f - Road.Size.X, 0f, 0f)));

    [Fact]
    public void EveryJointOfALongRoadLiesOnTheGroundWithoutKinks()
    {
        var before = BendShape.Pieces(Road, FVector.One, Long);
        Assert.Equal(5, before.Count);
        var under = Joints(before).Select(j => j.Z + Road.Min.Z - Ground(j)).ToList();
        output.WriteLine($"before: bottom over the ground at the joints {string.Join(", ", under.Select(d => d.ToString("0")))} cm");
        Assert.Contains(under, d => d < -100f); // the straight road runs under the ground at one end
        Assert.Contains(under, d => d > 100f); // and floats at the other

        var followed = SplineGround.Follow(Road, FVector.One, Long, p => Ground(p) - Road.Min.Z)!.Value;
        var pieces = BendShape.Pieces(Road, FVector.One, followed);
        Assert.Equal(5, pieces.Count);
        Assert.NotNull(followed.Ground);
        Assert.Equal(4, followed.Ground!.Heights.Count);

        // Every joint (both ends too) with its bottom on the ground, within a few millimetres.
        var off = Joints(pieces).Select(j => j.Z + Road.Min.Z - Ground(j)).ToList();
        output.WriteLine($"after: {string.Join(", ", off.Select(d => d.ToString("0.00")))} cm");
        Assert.All(off, d => Assert.InRange(d, -0.5f, 0.5f));

        // No kink: each joint leaves the way the piece before it came in.
        for (var i = 0; i + 1 < pieces.Count; i++)
        {
            Assert.True(FVector.Distance(pieces[i].EndPos, pieces[i + 1].StartPos) < 0.01f);
            Assert.True(Angle(pieces[i].EndTangent, pieces[i + 1].StartTangent) < 0.05f, $"joint {i + 1}: {Angle(pieces[i].EndTangent, pieces[i + 1].StartTangent):0.000} deg");
        }

        // Between the joints the road stays close to this smooth ground (the joints are 12 m apart).
        var worst = pieces.SelectMany(p => Enumerable.Range(0, 33).Select(k => SplineMeshDeformer.SplineEvalPos(p.StartPos, p.StartTangent, p.EndPos, p.EndTangent, k / 32f)))
            .Max(q => MathF.Abs(q.Z + Road.Min.Z - Ground(q)));
        output.WriteLine($"worst between the joints: {worst:0.0} cm");
        Assert.True(worst < 5f, $"{worst} cm");

        // The ends were put there by the ends' own edits: the profile never moves them (welds and end handles stay right).
        Assert.Equal((0f, 0f), followed.Ground.At(0f));
        Assert.Equal((0f, 0f), followed.Ground.At(1f));
        Assert.True(FVector.Distance(pieces[0].StartPos, BendShape.For(Road, FVector.One, followed).StartPos) < 0.01f);
    }

    [Fact]
    public void ARoadStretchedByItsScaleStaysOnePieceWithOnlyItsEndsOnTheGround()
    {
        // The Length slider scales the piece: one stretched piece without joints, so only its two ends can follow the ground.
        var scale = new FVector(6000f / Road.Size.X, 1f, 1f);
        var followed = SplineGround.Follow(Road, scale, default, p => Ground(p) - Road.Min.Z)!.Value;
        var piece = Assert.Single(BendShape.Pieces(Road, scale, followed));
        Assert.Null(followed.Ground);
        Assert.InRange(piece.StartPos.Z + Road.Min.Z - Ground(piece.StartPos), -0.5f, 0.5f);
        Assert.InRange(piece.EndPos.Z + Road.Min.Z - Ground(piece.EndPos), -0.5f, 0.5f);
    }

    [Fact]
    public void NoGroundUnderAJointLeavesItAsItIs()
    {
        Assert.Null(SplineGround.Follow(Road, FVector.One, Long, p => p.X > 2000f ? null : Ground(p)));
        Assert.Null(SplineGround.Follow(Road, FVector.One, Long with { Legs = 200f }, p => Ground(p))); // stood upright on longer legs
    }

    [Fact]
    public void ABumpAtAJointCannotTipThePiecesBesideIt()
    {
        // Level ground with a 1 m step up right at the second joint: measured over 2 m either side it climbs 25 %, held
        // to three times the climb to its neighbours (4.3 %) plus 5 %.
        var joint = BendShape.Pieces(Road, FVector.One, Long)[2].StartPos.X;
        float Step(FVector p) => p.X < joint - 50f ? 0f : p.X > joint + 50f ? 100f : (p.X - joint + 50f);
        var pieces = BendShape.Pieces(Road, FVector.One, SplineGround.Follow(Road, FVector.One, Long, p => Step(p) - Road.Min.Z)!.Value);
        var t = pieces[2].StartTangent;
        output.WriteLine($"grade at the step: {100f * t.Z / t.Size2D():0.0} %");
        Assert.InRange(t.Z / t.Size2D(), 0.1f, 0.18f);
        Assert.True(MathF.Abs(pieces[2].StartPos.Z + Road.Min.Z - 50f) < 0.5f); // on the ground there all the same
    }

    [Fact]
    public void TheHeightsGoThroughTheJournalUndoAndCopies()
    {
        var followed = SplineGround.Follow(Road, FVector.One, Long, p => Ground(p) - Road.Min.Z)!.Value;
        var actor = new ActorRef(ScumStudio.Tests.Level.EditOpTests.Port, "Road_1");
        var op = BendActorOp.Between(actor, default, followed);
        Assert.Equal(op, op.Inverse().Inverse());
        Assert.Equal(op, EditOp.FromJson(op.ToJson()));
        Assert.Contains("\"newGround\":{\"heights\":[", op.ToJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("oldGround", op.ToJson(), StringComparison.Ordinal); // nothing written for none

        var state = new EditState();
        Assert.Null(state.Validate(op));
        state.Apply(op);
        Assert.True(state.GetBendValue(actor).IsNearly(followed));
        Assert.Null(state.Validate(op.Inverse()));
        state.Apply(op.Inverse());
        Assert.Empty(state.Bends);
        Assert.NotNull(state.Validate(op with { NewGround = new GroundProfile([1f], [float.NaN]) }));

        // A copy (Duplicate, Paste, prefab) is laid along the ground as its source.
        state.Apply(op);
        var edits = JsonSerializer.Deserialize<ActorEdits>(JsonSerializer.Serialize(state.EditsOf(actor), LevelJson.Compact), LevelJson.Compact)!;
        var copy = new ActorRef(ScumStudio.Tests.Level.EditOpTests.Port, "Road_1_Copy");
        var carried = Assert.IsType<BendActorOp>(Assert.Single(edits.OpsOn(copy, rootMeshAndLootBaked: true)));
        Assert.Equal(followed.Ground, carried.NewGround);
        Assert.True(carried.NewValue.IsNearly(followed));

        // A prefab file keeps them: the placed copy replays the part's edits, an older reader takes its bend.
        var prefab = Prefab.FromJson(new Prefab { Name = "Road", Parts = [new PrefabPart { Kind = PrefabPartKind.StaticMesh, Mesh = "/Game/Road.Road", Bend = followed, Edits = state.EditsOf(actor) }] }.ToJson());
        Assert.Equal(followed.Ground, prefab.Parts[0].Bend!.Value.Ground);
        Assert.Equal(followed.Ground, prefab.Parts[0].Edits!.Bend!.Value.Ground);
    }

    [Fact]
    public void ARoadMadeLongerLaterKeepsItsHeightsSmooth()
    {
        var followed = SplineGround.Follow(Road, FVector.One, Long, p => Ground(p) - Road.Min.Z)!.Value;
        var longer = BendShape.Pieces(Road, FVector.One, followed with { End = followed.End with { Move = followed.End.Move + new FVector(1200f, 0f, 0f) } });
        Assert.Equal(6, longer.Count);
        for (var i = 0; i + 1 < longer.Count; i++)
        {
            Assert.True(Angle(longer[i].EndTangent, longer[i + 1].StartTangent) < 0.05f);
        }
    }

    [Fact]
    public void SplitInTwoKeepsEveryJointWhereItWas()
    {
        var followed = SplineGround.Follow(Road, FVector.One, Long, p => Ground(p) - Road.Min.Z)!.Value;
        var whole = BendShape.Pieces(Road, FVector.One, followed);
        var (first, second) = BendShape.Split(Road, FVector.One, followed)!.Value;
        var a = BendShape.Pieces(Road, FVector.One, first);
        var b = BendShape.Pieces(Road, FVector.One, second);
        Assert.Equal((2, 3), (a.Count, b.Count));
        var parts = a.Concat(b).ToList();
        var off = Apart(whole, parts);
        output.WriteLine($"split: the parts run within {off:0.00} cm of the road they were");
        Assert.True(off < 3f, $"{off} cm"); // its joints come a few cm along: each part cuts its own curve into equal lengths
        for (var i = 0; i < whole.Count; i++)
        {
            Assert.True(MathF.Abs(whole[i].StartPos.Z - parts[i].StartPos.Z) < 1f, $"joint {i}: {parts[i].StartPos} instead of {whole[i].StartPos}");
            Assert.True(FVector.Distance(whole[i].StartPos, parts[i].StartPos) < 15f, $"joint {i}: {parts[i].StartPos} instead of {whole[i].StartPos}");
        }

        // Welded: the second part starts where the first ends, the same way, as wide.
        var end = SplineEnds.Section(a[^1], Road, atEnd: true);
        var start = SplineEnds.Section(b[0], Road, atEnd: false);
        Assert.True(FVector.Distance(end.Middle, start.Middle) < 0.1f);
        Assert.True(Angle(end.Outward, -start.Outward) < 0.05f);
        Assert.Equal(end.Width, start.Width, 0.5f);
    }

    [Fact]
    public void ASinglePieceOrABentRoadSplitsAtItsMiddle()
    {
        // One piece: two halves, each the mesh squeezed to half its length, meeting at its middle.
        var (first, second) = BendShape.Split(Road, FVector.One, default)!.Value;
        var a = Assert.Single(BendShape.Pieces(Road, FVector.One, first));
        var b = Assert.Single(BendShape.Pieces(Road, FVector.One, second));
        Assert.True(FVector.Distance(a.StartPos, new FVector(Road.Min.X, 0f, 0f)) < 0.1f && FVector.Distance(b.EndPos, new FVector(Road.Max.X, 0f, 0f)) < 0.1f);
        Assert.True(FVector.Distance(a.EndPos, b.StartPos) < 0.1f && a.EndPos.Size() < 0.1f);

        // Bent 90 degrees and made 4 pieces long: the joints stay; between them a part is the cubic through them.
        var bent = new BendValue(90f, End: new SplineEnd(new FVector(3 * Road.Size.X, 0f, 0f)));
        var whole = BendShape.Pieces(Road, FVector.One, bent);
        var halves = BendShape.Split(Road, FVector.One, bent)!.Value;
        var parts = BendShape.Pieces(Road, FVector.One, halves.First).Concat(BendShape.Pieces(Road, FVector.One, halves.Second)).ToList();
        Assert.Equal(whole.Count, parts.Count);
        var off = Apart(whole, parts);
        var ends = FVector.Distance(whole[0].StartPos, parts[0].StartPos) + FVector.Distance(whole[^1].EndPos, parts[^1].EndPos);
        output.WriteLine($"bent 90 deg, {whole.Count} pieces: the parts run within {off:0.0} cm of the road they were, ends off {ends:0.00} cm");
        Assert.True(ends < 0.1f);
        Assert.True(off < 20f, $"{off} cm");
    }

    /// <summary>How far (cm) the curve of <paramref name="b"/> strays at most from the curve of <paramref name="a"/>, and back.</summary>
    private static float Apart(IReadOnlyList<SplineMeshParams> a, IReadOnlyList<SplineMeshParams> b)
    {
        static List<FVector> Line(IReadOnlyList<SplineMeshParams> pieces) =>
            pieces.SelectMany(p => Enumerable.Range(0, 64).Select(k => SplineMeshDeformer.SplineEvalPos(p.StartPos, p.StartTangent, p.EndPos, p.EndTangent, k / 64f)))
                .Append(pieces[^1].EndPos).ToList();
        static float From(FVector q, List<FVector> line) => Enumerable.Range(0, line.Count - 1).Min(i =>
        {
            var (p0, p1) = (line[i], line[i + 1]);
            var d = p1 - p0;
            var t = Math.Clamp(FVector.Dot(q - p0, d) / MathF.Max(FVector.Dot(d, d), 1e-6f), 0f, 1f);
            return FVector.Distance(q, p0 + (d * t));
        });
        var (la, lb) = (Line(a), Line(b));
        return MathF.Max(lb.Max(q => From(q, la)), la.Max(q => From(q, lb)));
    }

    private static List<FVector> Joints(IReadOnlyList<SplineMeshParams> pieces) => [.. pieces.Select(p => p.StartPos), pieces[^1].EndPos];

    private static float Angle(FVector a, FVector b) =>
        MathF.Acos(Math.Clamp(FVector.Dot(a.GetSafeNormal(), b.GetSafeNormal()), -1f, 1f)) * 180f / MathF.PI;
}
