using Konstrui.Engine;
using Konstrui.Engine.Model;
using Konstrui.Scene;

namespace Konstrui.Analysis;

/// <summary>Runs a frame through Konstrui's engine: each load case, the way it sways, and every combination with second-order effects, then the checks of each steel member.</summary>
public static class FrameAnalysis
{
    /// <summary>What the frame is leant by to find how stiff it is. How much it is taken to be out of plumb is a setting (EN 1993-1-1 5.3.2: 1 in 200, without the reductions for height and number of columns).</summary>
    private const double Plumb = 200;
    private const double Gravity = 9.81;

    /// <param name="input">The frame from Revit, with its loads and combinations.</param>
    /// <param name="engine">Konstrui's engine program.</param>
    /// <param name="progress">Told in words what is being worked out.</param>
    /// <exception cref="FrameProblemException">The frame cannot be analysed as it is; the message is for the user.</exception>
    public static async Task<FrameResults> RunAsync(FrameInput input, string engine, IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        progress?.Report("Joining the frame together…");
        var set = input.Settings;
        var s = await Task.Run(() => FrameStructure.Build(input), cancel).ConfigureAwait(false);
        var loading = await Task.Run(() => FrameLoading.Of(s), cancel).ConfigureAwait(false);
        var notes = s.Notes.Concat(loading.Notes).ToList();
        var problems = s.Problems.Concat(loading.Problems).ToList();
        var fromRevit = input.Combinations.Count > 0;
        // Without a dead load case in the file, the frame's own weight still needs a place in the combinations.
        var cases = input.Cases.Any(c => c.Nature == LoadNature.Dead) ? input.Cases : input.Cases.Append(loading.Own.Case).ToArray();
        var firstDead = Enumerable.Range(0, cases.Count).First(i => cases[i].Nature == LoadNature.Dead);
        var combinations = fromRevit ? input.Combinations : Combinations.Eurocode(cases, i => i == firstDead || i < loading.Cases.Count && !loading.Cases[i].IsEmpty);
        var strong = combinations.Where(c => c.State != LimitState.Serviceability).ToArray();
        if (input.Loads.Count == 0) notes.Insert(0, "There are no loads in the Revit file yet, so only the frame's own weight acts on it.");
        else if (!fromRevit) notes.Add("The Revit file has no load combinations, so the usual Eurocode ones are used (EN 1990, UK annex).");
        if (strong.Length == 0) problems.Add("The Revit file's combinations are all for serviceability, so strength was not checked.");
        if (fromRevit && strong.Length > 0)
        {
            var used = strong.SelectMany(c => c.Parts).Where(p => p.Factor != 0).Select(p => p.Case).ToHashSet();
            foreach (var load in loading.Cases.Where((c, i) => !c.IsEmpty && !used.Contains(i)))
                problems.Add($"{load.Case.Name} has loads but no strength combination includes it. Review Load Combinations in Revit.");
        }
        if (!fromRevit)
            foreach (var c in loading.Cases.Where(c => !c.IsEmpty && c.Case.Nature is LoadNature.Accidental or LoadNature.Seismic or LoadNature.Temperature or LoadNature.Other))
                problems.Add($"{c.Case.Name} is in none of the usual combinations. Combine it in Revit's Load Combinations.");
        if (input.Members.Any(m => input.Materials[m.Material].Concrete)) notes.Add(set.ConcreteStiffness < 1 ? $"Concrete is taken as cracked, at {set.ConcreteStiffness * 100:0.#}% of its full stiffness. Analysis Settings has the value." : "Concrete is taken at its full stiffness, uncracked. Analysis Settings has the value.");
        if (input.Members.Count(m => m.Role == MemberRole.Wall) is var walls and > 0) notes.Add($"{FrameStructure.Count(walls, "wall")} {(walls == 1 ? "stands" : "stand")} in the frame as {(walls == 1 ? "a wide column" : "wide columns")}, fixed at the foot where nothing is below.");
        if (!File.Exists(engine)) throw new FrameProblemException($"Konstrui's engine was not found at {engine}.");

        var frame = new EngineFrame(s);
        using var pool = new EnginePool(new EngineClientOptions { ExecutablePath = engine, RequestTimeout = TimeSpan.FromMinutes(10) }, Math.Clamp(Environment.ProcessorCount / 2, 1, 4));
        try
        {
            // Each case by itself.
            progress?.Report("Working out each load case…");
            var acting = loading.Cases.Append(loading.Own).Where(c => !c.IsEmpty).ToArray();
            var single = await Task.WhenAll(acting.Select(c => pool.RunAsync(e => e.Linear3dAsync(frame.With(new[] { (c, 1.0) }), cancel), cancel))).ConfigureAwait(false);
            for (var i = 0; i < acting.Length; i++)
            {
                var feet = single[i].Reactions.Aggregate(default(Point3), (t, r) => t + new Point3(r.Fx, r.Fy, r.Fz));
                if ((feet + acting[i].Total).Length > 0.001 * Math.Max(1, acting[i].Total.Length)) problems.Add($"{acting[i].Case.Name}: what the supports hold does not add up to the load. Please report this.");
            }
            var moves = acting.Select((c, i) => (c.Case, Moves: frame.Moves(single[i]))).ToArray();

            // How it sways by itself, and how stiff it is against leaning.
            progress?.Report("Working out how it sways…");
            var sways = Modes();
            var heaviest = strong.Select(c => Down(c)).MaxBy(d => d.Sum());
            var leaning = heaviest == null ? Array.Empty<LinearResults3D>() : await Task.WhenAll(new Point3[] { new(1, 0, 0), new(0, 1, 0) }.Select(w => pool.RunAsync(e => e.Linear3dAsync(frame.With(Array.Empty<(CaseLoads, double)>(), heaviest, w, Plumb), cancel), cancel))).ConfigureAwait(false);

            // Under 1 it buckles before the load is on. The engine finds that too, but goes on trying for minutes in a big frame; well under, there is no doubt.
            var stiffness = Stiffness(leaning.Select(frame.Moves).ToArray());
            if (stiffness < 0.8)
            {
                var why = GivesWay(strong.MaxBy(c => Down(c).Sum())!.Name);
                if (set.SecondOrder) throw new FrameProblemException(why);
                problems.Add(why);
            }

            // Every combination for strength, with second-order effects, the frame leaning the way that hurts.
            var todo = strong.SelectMany(c => Leans(c).Select(l => (Combination: c, l.Way, l.Name))).ToArray();
            var done = 0;
            using var enough = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            FrameCombination? gaveWay = null;
            FrameRun[] runs;
            try
            {
                runs = await Task.WhenAll(todo.Select(t => pool.RunAsync(async e =>
                {
                    var model = frame.With(Parts(t.Combination), Down(t.Combination), t.Way, set.Imperfection);
                    // A frame that stands settles in a handful of rounds; one that has not after all of them does not stand.
                    var second = set.SecondOrder ? await e.PDelta3dAsync(model, set.Iterations, set.Tolerance, enough.Token).ConfigureAwait(false) : null;
                    var r = second?.Results ?? await e.Linear3dAsync(model, enough.Token).ConfigureAwait(false);
                    if (second is { } p && (!p.Converged || !p.IsStable))
                    {
                        Interlocked.CompareExchange(ref gaveWay, t.Combination, null);
                        enough.Cancel(); // one is enough: the others would only take their time
                        enough.Token.ThrowIfCancellationRequested();
                    }
                    progress?.Report($"Combination {Interlocked.Increment(ref done)} of {todo.Length}…");
                    var run = new FrameRun(t.Combination.Name, t.Name, new ElementForces3D[s.Pieces.Length], r.Reactions, Parts(t.Combination), frame.Moves(r));
                    foreach (var f in r.ElementForces) run.Forces[f.ElementId - 1] = f;
                    return run;
                }, enough.Token))).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (gaveWay != null && !cancel.IsCancellationRequested)
            {
                throw new FrameProblemException(GivesWay(gaveWay.Name));
            }

            progress?.Report("Checking the members…");
            var live = moves.Where(m => m.Case.Nature is LoadNature.Live or LoadNature.RoofLive or LoadNature.Snow).Select(m => m.Moves).ToArray();
            var still = moves.Where(m => m.Case.Nature == LoadNature.Dead || m.Case == loading.Own.Case).Select(m => m.Moves).Concat(live).Distinct().ToArray();
            var members = await Task.Run(() => FrameChecks.Of(s, loading, runs, n => live.Sum(m => m[6 * n + 2]), n => still.Sum(m => m[6 * n + 2])), cancel).ConfigureAwait(false);
            var pushed = runs.SelectMany(r => r.Feet).Select(r => r.Fz).DefaultIfEmpty(0).ToArray();
            foreach (var why in members.Where(m => m.NotChecked != null).GroupBy(m => m.NotChecked)) notes.Add($"{FrameStructure.Count(why.Count(), "member")} not checked: {why.Key}.");
            var shapes = moves.Where(m => m.Case != loading.Own.Case).Select(m => new FrameShape(m.Case.Name, ShapeKind.Static, m.Moves)).ToList();
            var own = Array.FindIndex(moves, m => m.Case == loading.Own.Case);
            if (own >= 0) shapes.Insert(0, new("Own weight", ShapeKind.Static, moves[own].Moves));
            shapes.AddRange(await sways.ConfigureAwait(false));
            return new FrameResults
            {
                Structure = s, Loading = loading, Combinations = combinations, CombinationsFromRevit = fromRevit, Members = members, Shapes = shapes, MovesOf = moves, Runs = runs, CaseRuns = acting.Select((c, i) => new CaseRun(c, ByPiece(single[i]), moves[i].Moves, single[i].Reactions)).ToArray(), Storeys = Storeys().Select(l => l.Height).ToArray(), PartsOf = Parts,
                Sway = moves.Where(m => m.Case.Nature == LoadNature.Wind).Select(m => Top(m.Case, m.Moves)).ToArray(),
                SwayFactor = stiffness, Feet = (pushed.Max(), Math.Max(0, -pushed.Min())), Problems = problems, Notes = notes,
            };
        }
        catch (EngineException ex)
        {
            var loose = new[] { "singular", "mechanism", "unstable", "stability", "rigid" }.Any(w => ex.EngineMessage.Contains(w, StringComparison.OrdinalIgnoreCase));
            throw new FrameProblemException(loose
                ? "The frame, or a part of it, can move freely, so it cannot stand. Look for missing bracing, or for member ends that are free where they should be fixed (Releases in Revit's properties)."
                : $"Konstrui's engine could not work this frame out: {ex.EngineMessage}");
        }

        static string GivesWay(string under) => $"Under \"{under}\" the frame gives way: it goes on moving further and further, or a member buckles. It needs more bracing, or stiffer members.";

        ElementForces3D[] ByPiece(LinearResults3D r)
        {
            var all = new ElementForces3D[s.Pieces.Length];
            foreach (var f in r.ElementForces) all[f.ElementId - 1] = f;
            return all;
        }

        IReadOnlyList<(CaseLoads, double)> Parts(FrameCombination c)
        {
            var parts = c.Parts.Where(p => p.Case < loading.Cases.Count).Select(p => (loading.Cases[p.Case], p.Factor)).ToList();
            var dead = c.Parts.Where(p => cases[p.Case].Nature == LoadNature.Dead).Select(p => (double?)p.Factor).FirstOrDefault();
            parts.Add((loading.Own, dead ?? 1)); // goes with the dead loads; once if there are none
            return parts;
        }

        double[] Down(FrameCombination c)
        {
            var all = new double[s.Nodes.Length];
            foreach (var (l, by) in Parts(c)) for (var n = 0; n < all.Length; n++) all[n] += by * l.Down[n];
            return all;
        }

        // With a push sideways it leans with it; without, each way in turn.
        IEnumerable<(Point3 Way, string Name)> Leans(FrameCombination c)
        {
            var push = Parts(c).Aggregate(default(Point3), (t, p) => t + p.Item2 * p.Item1.Total);
            push = new(push.X, push.Y, 0);
            return push.Length > Down(c).Sum() / set.Imperfection && push.Length > 1e-6 ? new[] { (push.Unit(), "") } : new[] { (new Point3(1, 0, 0), "+x"), (new(-1, 0, 0), "-x"), (new(0, 1, 0), "+y"), (new(0, -1, 0), "-y") };
        }

        async Task<FrameShape[]> Modes()
        {
            var mass = new double[s.Nodes.Length];
            foreach (var c in loading.Cases.Append(loading.Own))
                if (c.Case.Nature is LoadNature.Dead or LoadNature.Live)
                    for (var n = 0; n < mass.Length; n++) mass[n] += (c.Case.Nature == LoadNature.Dead ? 1 : set.LiveInMass) * c.Down[n] / Gravity; // EN 1998-1: part of the live load is always there
            try
            {
                var r = await pool.RunAsync(e => e.Modal3dAsync(frame.Swaying(mass), set.Modes, cancel), cancel).ConfigureAwait(false);
                return r.Modes.Where(m => m.Period > 0 && double.IsFinite(m.Period)).Select((m, i) => new FrameShape($"Mode {i + 1}", ShapeKind.Mode, frame.Moves(m.Displacements), m.Period)).ToArray();
            }
            catch (EngineException ex) { lock (notes) notes.Add($"How it sways by itself could not be worked out: {ex.EngineMessage}"); return Array.Empty<FrameShape>(); }
        }

        // The levels to measure sway at: floors, or else where columns are joined.
        List<(double Height, int[] Nodes)> Storeys()
        {
            if (s.Floors.Count > 0) return s.Floors.GroupBy(f => Math.Round(f.Height, 2)).Select(g => (g.First().Height, g.Select(f => f.Master).ToArray())).OrderBy(l => l.Item1).ToList();
            var joints = Enumerable.Range(0, s.PiecesOf.Length).Where(m => s.Roles[m] == MemberRole.Column).SelectMany(m => s.JointsOf[m].Select(j => j == 0 ? s.Pieces[s.PiecesOf[m][0]].I : s.Pieces[s.PiecesOf[m][j - 1]].J)).Distinct();
            return joints.Where(n => !s.Supports.ContainsKey(n)).GroupBy(n => Math.Round(s.Nodes[n].Z, 1)).Select(g => (s.Nodes[g.First()].Z, g.ToArray())).OrderBy(l => l.Item1).ToList();
        }

        double? Stiffness(double[][] lean)
        {
            var ground = s.Supports.Keys.Min(n => s.Nodes[n].Z);
            double? least = null;
            for (var way = 0; way < lean.Length; way++)
            {
                double below = ground, moved = 0;
                foreach (var (height, nodes) in Storeys())
                {
                    // Floors move as one. Without them each line of columns stands by itself, and the softest gives way first.
                    var here = s.Floors.Count > 0 ? nodes.Average(n => lean[way][6 * n + way]) : nodes.Max(n => lean[way][6 * n + way]);
                    // Its own lean is 1/200 of the load above it, so EN 1993-1-1 (5.2), (H/V)(h/δ), has 1/200 for H/V.
                    if (height - below > 0.5 && here - moved > 1e-9 && (height - below) / (here - moved) / Plumb is var f && !(f > least)) least = f;
                    (below, moved) = (height, here);
                }
            }
            return least;
        }

        (string, double, double) Top(FrameCase c, double[] moved)
        {
            var top = Storeys().LastOrDefault();
            if (top.Nodes == null) return (c.Name, 0, 0);
            return (c.Name, top.Nodes.Max(n => Math.Sqrt(moved[6 * n] * moved[6 * n] + moved[6 * n + 1] * moved[6 * n + 1])), top.Height - s.Supports.Keys.Min(n => s.Nodes[n].Z));
        }
    }
}

/// <summary>The frame in the engine's terms: everything but the loads made once.</summary>
internal sealed class EngineFrame
{
    private readonly FrameStructure _s;
    private readonly FrameModel3D _bare = new();

    public EngineFrame(FrameStructure s)
    {
        _s = s;
        for (var i = 0; i < s.Nodes.Length; i++) _bare.AddNode(i + 1, s.Nodes[i].X, s.Nodes[i].Y, s.Nodes[i].Z);
        foreach (var i in s.Pieces.Select(p => s.Input.Members[p.Member].Material).Distinct()) _bare.AddMaterial(i + 1, s.Input.Materials[i].E * (s.Input.Materials[i].Concrete ? s.Input.Settings.ConcreteStiffness : 1), s.Input.Materials[i].Poisson is > 0 and < 0.5 and var nu ? nu : 0.3);
        foreach (var i in s.Pieces.Select(p => p.Section).Distinct())
        {
            var v = s.Sections[i];
            var section = _bare.AddSection(i + 1, v.Area, v.Iy, v.Iz, v.It);
            (section.AsY, section.AsZ) = (v.ShearZ, v.ShearY); // the engine names a shear area after the bending it goes with
        }
        var turns = new bool[s.Nodes.Length]; // something that can bend holds the node against turning
        for (var i = 0; i < s.Pieces.Length; i++)
        {
            var p = s.Pieces[i];
            var m = s.Input.Members[p.Member];
            var e = _bare.AddFrame(i + 1, p.I + 1, p.J + 1, m.Material + 1, p.Section + 1);
            (e.LocalYx, e.LocalYy, e.LocalYz) = (p.Y.X, p.Y.Y, p.Y.Z);
            (e.ReleaseMyStart, e.ReleaseMzStart, e.ReleaseTStart) = (p.StartFree.HasFlag(Directions.TurnY), p.StartFree.HasFlag(Directions.TurnZ), p.StartFree.HasFlag(Directions.TurnX));
            (e.ReleaseMyEnd, e.ReleaseMzEnd, e.ReleaseTEnd) = (p.EndFree.HasFlag(Directions.TurnY), p.EndFree.HasFlag(Directions.TurnZ), p.EndFree.HasFlag(Directions.TurnX) && !p.StartFree.HasFlag(Directions.TurnX)); // free at both ends it would spin
            const Directions bend = Directions.TurnY | Directions.TurnZ;
            if ((p.StartFree & bend) != bend) turns[p.I] = true;
            if ((p.EndFree & bend) != bend) turns[p.J] = true;
        }
        var used = s.Pieces.SelectMany(p => new[] { p.I, p.J }).Distinct();
        foreach (var n in used)
        {
            var held = s.Supports.GetValueOrDefault(n);
            // Where only pinned ends meet, nothing resists the joint itself turning, and nothing makes it: hold it.
            if (!turns[n]) held |= Directions.TurnX | Directions.TurnY | Directions.TurnZ;
            if (held == Directions.None) continue;
            _bare.AddSupport(new Support3D
            {
                NodeId = n + 1, Rx = held.HasFlag(Directions.X), Ry = held.HasFlag(Directions.Y), Rz = held.HasFlag(Directions.Z),
                Rrx = held.HasFlag(Directions.TurnX), Rry = held.HasFlag(Directions.TurnY), Rrz = held.HasFlag(Directions.TurnZ),
            });
        }
        if (s.Floors.Count > 0) _bare.Constraints = s.Floors.Select(f => new FloorConstraint { MasterNode = f.Master + 1, SlaveNodes = f.Others.Select(n => n + 1).ToList() }).ToList();
        // Nodes that belong to members left out would float.
        var keep = used.ToHashSet();
        foreach (var n in Enumerable.Range(0, s.Nodes.Length).Where(n => !keep.Contains(n))) _bare.Nodes.Remove((n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private FrameModel3D Copy() => new() { Nodes = _bare.Nodes, Materials = _bare.Materials, Sections = _bare.Sections, Elements = _bare.Elements, Supports = _bare.Supports, Constraints = _bare.Constraints };

    /// <summary>The frame under some cases with their factors, leaning one way: each node pushed by a share of what it takes down.</summary>
    public FrameModel3D With(IReadOnlyList<(CaseLoads Case, double Factor)> parts, double[]? down = null, Point3 lean = default, double plumb = 200)
    {
        var m = Copy();
        foreach (var (c, by) in parts)
        {
            if (by == 0) continue;
            foreach (var l in c.Along)
            {
                var p = _s.Pieces[l.Piece];
                var (a, b) = (by * l.Qa, by * l.Qb);
                var whole = l.A < 1e-9 && l.B > p.Length - 1e-9;
                m.Loads.Add(new DistributedLoad3D
                {
                    ElementId = l.Piece + 1, QXI = a.Dot(p.X), QXJ = b.Dot(p.X), QYI = a.Dot(p.Y), QYJ = b.Dot(p.Y), QZI = a.Dot(p.Z), QZJ = b.Dot(p.Z),
                    A = whole ? null : l.A, B = whole ? null : Math.Min(l.B, p.Length),
                });
            }
            foreach (var l in c.Points)
            {
                var p = _s.Pieces[l.Piece];
                var f = by * l.Force;
                m.AddPointLoad(l.Piece + 1, Math.Clamp(l.At, 0, p.Length), f.Dot(p.X), f.Dot(p.Y), f.Dot(p.Z));
            }
            foreach (var l in c.Nodes) m.AddNodalLoad(l.Node + 1, by * l.Force.X, by * l.Force.Y, by * l.Force.Z, by * l.Moment.X, by * l.Moment.Y, by * l.Moment.Z);
        }
        if (down != null)
            for (var n = 0; n < down.Length; n++)
                if (down[n] / plumb is var push && Math.Abs(push) > 1e-9 && !_s.Supports.ContainsKey(n)) m.AddNodalLoad(n + 1, push * lean.X, push * lean.Y);
        return m;
    }

    /// <summary>For its natural sway: the mass at each node counts sideways only, so floors do not bounce.</summary>
    public ModalInput3D Swaying(double[] tonnes)
    {
        var m = Copy();
        m.Masses = new() { Nodal = Enumerable.Range(0, tonnes.Length).Where(n => tonnes[n] > 1e-9 && !_s.Supports.ContainsKey(n)).Select(n => new NodalMass3D { NodeId = n + 1, MassX = tonnes[n], MassY = tonnes[n] }).ToList() };
        return new() { Solver = m, Densities = _bare.Materials.Keys.ToDictionary(k => k, _ => 1e-3) }; // the members' own mass is among the nodes'
    }

    /// <summary>Six numbers a node, in the frame's own order.</summary>
    public double[] Moves(LinearResults3D r) => Moves(r.Displacements);

    public double[] Moves(IEnumerable<Displacement3D> all)
    {
        var m = new double[6 * _s.Nodes.Length];
        foreach (var d in all)
        {
            var at = 6 * (d.NodeId - 1);
            (m[at], m[at + 1], m[at + 2], m[at + 3], m[at + 4], m[at + 5]) = (d.Ux, d.Uy, d.Uz, d.Rx, d.Ry, d.Rz);
        }
        return m;
    }
}
