using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.DB.Structure.StructuralSections;
using Konstrui.Scene;
using LoadNature = Konstrui.Scene.LoadNature;
using Material = Autodesk.Revit.DB.Material;

namespace Konstrui.Revit.Window;

/// <summary>
/// Reads the structure as Revit has it, for the analysis: analytical members with their sections, materials and
/// releases, panels, boundary conditions, and Revit's own load cases, loads and load combinations. Reads only.
/// Whatever is there but cannot be taken as it is goes in the problems, so nobody thinks it was used.
/// Runs on Revit's thread.
/// </summary>
internal sealed class FrameExport
{
    private const double Metres = 0.3048;
    private readonly Document _doc;
    private readonly AnalyticalToPhysicalAssociationManager? _links;
    private readonly List<FrameSection> _sections = new();
    private readonly Dictionary<ElementId, int> _sectionAt = new();
    private readonly List<FrameMaterial> _materials = new();
    private readonly Dictionary<ElementId, int> _materialAt = new();
    private readonly List<string> _notes = new(), _problems = new();
    private readonly Dictionary<string, int> _unread = new();

    private FrameExport(Document doc)
    {
        _doc = doc;
        _links = AnalyticalToPhysicalAssociationManager.GetAnalyticalToPhysicalAssociationManager(doc);
    }

    public static FrameInput Run(Document doc) => new FrameExport(doc).Read();

    private FrameInput Read()
    {
        var members = Each<AnalyticalMember>("analytical members", Member).SelectMany(m => m).ToList();
        var floors = Each<AnalyticalPanel>("analytical panels", Panel).OfType<FrameFloor>().ToArray();
        Walls(floors, members);
        var supports = Each<BoundaryConditions>("boundary conditions", Support).OfType<FrameSupport>().ToArray();
        var caseIds = new FilteredElementCollector(_doc).OfClass(typeof(LoadCase)).Cast<LoadCase>().OrderBy(c => c.Number).ToArray();
        var caseAt = new Dictionary<ElementId, int>();
        foreach (var c in caseIds) caseAt[c.Id] = caseAt.Count;
        var cases = caseIds.Select(c => new FrameCase(c.Id.Value, c.Name, NatureOf(c))).ToArray();
        var loads = Each<LoadBase>("loads", l => Load(l, caseAt)).SelectMany(l => l).ToArray();
        var combinations = Each<LoadCombination>("load combinations", c => Combination(c, caseAt)).OfType<FrameCombination>().ToArray();
        foreach (var (what, n) in _unread) _problems.Add($"{n:N0} of the {what} could not be read from Revit. The reason is in Konstrui's log.");
        return new FrameInput(members, _sections, _materials, floors, supports, _notes) { Cases = cases, Loads = loads, Combinations = combinations, Problems = _problems, Settings = SettingsStore.Read(_doc) };
    }

    /// <summary>Everything of a kind that is in the model proper: not in another design option. One that fails is counted, and the rest go on.</summary>
    private List<T> Each<TElement, T>(string what, Func<TElement, T> read) where TElement : Element
    {
        var all = new List<T>();
        foreach (var e in new FilteredElementCollector(_doc).OfClass(typeof(TElement)).Cast<TElement>())
        {
            if (e.DesignOption is { IsPrimary: false }) continue;
            try { all.Add(read(e)); }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                _unread[what] = _unread.GetValueOrDefault(what) + 1;
                ViewerLog.Write($"reading {what}, element {e.Id.Value}: {ex.Message}");
            }
        }
        return all;
    }

    private List<object?> Each<TElement>(string what, Func<TElement, object?> read) where TElement : Element => Each<TElement, object?>(what, read);
    private List<IEnumerable<FrameMember>> Each<TElement>(string what, Func<TElement, IEnumerable<FrameMember>> read) where TElement : Element => Each<TElement, IEnumerable<FrameMember>>(what, read);
    private List<IEnumerable<FrameLoad>> Each<TElement>(string what, Func<TElement, IEnumerable<FrameLoad>> read) where TElement : Element => Each<TElement, IEnumerable<FrameLoad>>(what, read);

    private static Point3 At(XYZ p) => new(p.X * Metres, p.Y * Metres, p.Z * Metres);
    private static Point3 Way(XYZ v) => new(v.X, v.Y, v.Z);
    private Element? PhysicalOf(Element analytical) => _links?.GetAssociatedElementId(analytical.Id) is { } id && id != ElementId.InvalidElementId ? _doc.GetElement(id) : null;
    private static string? MarkOf(Element? e) => e?.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString() is { Length: > 0 } m ? m : null;

    // ---------- Members ----------

    private IEnumerable<FrameMember> Member(AnalyticalMember m)
    {
        if (m.AnalyzeAs == AnalyzeAs.NotForAnalysis) yield break;
        var physical = PhysicalOf(m);
        var section = SectionOf(m.SectionTypeId, physical);
        var material = MaterialOf(m.MaterialId, physical);
        var role = m.StructuralRole switch
        {
            AnalyticalStructuralRole.StructuralRoleColumn => MemberRole.Column,
            AnalyticalStructuralRole.StructuralRoleBeam or AnalyticalStructuralRole.StructuralRoleGirder => MemberRole.Beam,
            AnalyticalStructuralRole.StructuralRoleMember => MemberRole.Brace,
            _ => MemberRole.Other,
        };
        Directions start = 0, end = 0;
        foreach (var r in m.GetReleaseConditions())
        {
            var free = (r.Fx ? Directions.X : 0) | (r.Fy ? Directions.Y : 0) | (r.Fz ? Directions.Z : 0) | (r.Mx ? Directions.TurnX : 0) | (r.My ? Directions.TurnY : 0) | (r.Mz ? Directions.TurnZ : 0);
            if (r.Start) start = free;
            else end = free;
        }
        var web = WebOf(m, physical);
        var name = MarkOf(physical) ?? MarkOf(m) ?? $"{(section < 0 ? "Member" : _sections[section].Name)} {(physical ?? m).Id.Value}";
        var curve = m.GetCurve();
        var points = curve is Line ? new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) } : curve.Tessellate().ToArray();
        if (points.Length > 2) _notes.Add($"{name} is curved; it is worked out as {points.Length - 1} straight pieces.");
        for (var i = 1; i < points.Length; i++)
            yield return new(m.Id.Value, name, role, section, material, At(points[i - 1]), At(points[i]), web, i == 1 ? start : 0, i == points.Length - 1 ? end : 0, physical?.Id.Value ?? 0);
    }

    /// <summary>The way the section's depth runs: the real member's, which is how it will be built, else the analytical one's own.</summary>
    private static Point3 WebOf(AnalyticalMember m, Element? physical)
    {
        if (physical is FamilyInstance f)
        {
            // Families are drawn along their own x (framing) or z (columns), with the web upright: along z, or along y.
            var t = f.GetTotalTransform();
            var column = f.StructuralType == StructuralType.Column;
            var along = m.GetCurve() is Line l ? l.Direction : null;
            var web = column ? t.BasisY : t.BasisZ;
            if (along == null || Math.Abs(web.DotProduct(along)) < 0.99) return Way(web);
        }
        return Way(m.GetTransform().BasisZ);
    }

    // ---------- Sections ----------

    private int SectionOf(ElementId id, Element? physical)
    {
        if (id == ElementId.InvalidElementId && physical != null) id = physical.GetTypeId();
        if (_sectionAt.TryGetValue(id, out var known)) return known;
        var type = _doc.GetElement(id) as FamilySymbol;
        _sections.Add(type == null ? new("(no section)", SectionShape.Other, 0, 0, 0, 0, 0) : Sizes(type));
        return _sectionAt[id] = _sections.Count - 1;
    }

    /// <summary>A type's sizes, when its family gives them for a shape that Konstrui knows. Quick: nothing is measured.</summary>
    public static FrameSection? Known(FamilySymbol type) => Known(type, out _);

    private static FrameSection? Known(FamilySymbol type, out StructuralSection? s)
    {
        s = null;
        try { s = type.GetStructuralSection(); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { /* a family without one: measured below */ }
        FrameSection? Good(SectionShape shape, double depth, double width, double web, double flange, double radius) =>
            depth > 0 && width > 0 && (shape == SectionShape.Bar || web > 0 && flange > 0) ? new(type.Name, shape, depth * Metres, width * Metres, web * Metres, flange * Metres, radius * Metres) : null;
        return s switch
        {
            StructuralSectionGeneralI i => Good(SectionShape.I, i.Height, i.Width, i.WebThickness, i.FlangeThickness, i.WebFillet),
            StructuralSectionGeneralH h => Good(SectionShape.Tube, h.Height, h.Width, Wall(h.WallDesignThickness, h.WallNominalThickness), Wall(h.WallDesignThickness, h.WallNominalThickness), h.OuterFillet),
            StructuralSectionGeneralR r => Good(SectionShape.Pipe, r.Diameter, r.Diameter, Wall(r.WallDesignThickness, r.WallNominalThickness), Wall(r.WallDesignThickness, r.WallNominalThickness), 0),
            StructuralSectionGeneralS { Diameter: > 0 } b => new(type.Name, SectionShape.Rod, b.Diameter * Metres, b.Diameter * Metres, 0, 0, 0),
            StructuralSectionGeneralF f => Good(SectionShape.Bar, f.Height, f.Width, 0, 0, 0),
            StructuralSectionConcreteRectangle c => Good(SectionShape.Bar, c.Height, c.Width, 0, 0, 0),
            StructuralSectionConcreteRound { Diameter: > 0 } c => new(type.Name, SectionShape.Rod, c.Diameter * Metres, c.Diameter * Metres, 0, 0, 0),
            _ => null,
        };

        // The thinner one is what the strength is worked out with, when the family says.
        static double Wall(double design, double nominal) => design > 0 ? design : nominal;
    }

    private static FrameSection Sizes(FamilySymbol type)
    {
        if (Known(type, out var s) is { } known) return known;
        if (Measured(type) is { } m) return m;
        // Revit's own numbers, when the family has them.
        double two = Metres * Metres, four = two * two;
        return s is { SectionArea: > 0, MomentOfInertiaStrongAxis: > 0, MomentOfInertiaWeakAxis: > 0 }
            ? new(type.Name, SectionShape.Other, 0, 0, 0, 0, 0, s.SectionArea * two, s.MomentOfInertiaStrongAxis * four, s.MomentOfInertiaWeakAxis * four, s.TorsionalMomentOfInertia * four)
            : new(type.Name, SectionShape.Other, 0, 0, 0, 0, 0);
    }

    /// <summary>From the family's real shape: the end face of its solid. Recognised as an I section or a tube when its corners say so.</summary>
    private static FrameSection? Measured(FamilySymbol type)
    {
        var column = type.Category?.BuiltInCategory == BuiltInCategory.OST_StructuralColumns;
        XYZ along = column ? XYZ.BasisZ : XYZ.BasisX, up = column ? XYZ.BasisY : XYZ.BasisZ, across = up.CrossProduct(along);
        var solids = new List<Solid>();
        void Look(GeometryElement? all)
        {
            foreach (var g in all ?? Enumerable.Empty<GeometryObject>())
                if (g is Solid { Volume: > 0 } s) solids.Add(s);
                else if (g is GeometryInstance i) Look(i.GetSymbolGeometry());
        }
        Look(type.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine }));
        var end = solids.SelectMany(s => s.Faces.Cast<Face>()).OfType<PlanarFace>().Where(f => Math.Abs(f.FaceNormal.DotProduct(along)) > 0.9999).MaxBy(f => f.Area);
        if (end == null) return null;
        var loops = end.GetEdgesAsCurveLoops().Select(l => l.SelectMany(c => c.Tessellate().SkipLast(1)).Select(p => (p.DotProduct(across) * Metres, p.DotProduct(up) * Metres)).ToArray()).ToArray();
        return SectionOutline.Measure(loops) is { } m ? new(type.Name, SectionShape.Other, m.Depth, m.Width, 0, 0, 0, m.Area, m.Strong, m.Weak) : null;
    }

    // ---------- Materials ----------

    private int MaterialOf(ElementId id, Element? physical)
    {
        if (id == ElementId.InvalidElementId && physical is FamilyInstance f) id = f.StructuralMaterialId;
        if (_materialAt.TryGetValue(id, out var known)) return known;
        var m = _doc.GetElement(id) as Material;
        var a = (m == null ? null : _doc.GetElement(m.StructuralAssetId) as PropertySetElement)?.GetStructuralAsset();
        _materials.Add(a == null ? new(m?.Name ?? "(no material)", false, 0, 0.3, 0, 0) : Strength(m!.Name, a));
        return _materialAt[id] = _materials.Count - 1;
    }

    private static FrameMaterial Strength(string name, StructuralAsset a)
    {
        static double MPa(double v) => UnitUtils.ConvertFromInternalUnits(v, UnitTypeId.Megapascals);
        var e = a.YoungModulus is { } y ? MPa(y.X) : 0;
        var steel = a.StructuralAssetClass == StructuralAssetClass.Metal && e is > 180_000 and < 230_000; // aluminium is a metal too
        return new(name, steel, e, a.PoissonRatio?.X ?? 0.3, UnitUtils.ConvertFromInternalUnits(a.Density, UnitTypeId.KilogramsPerCubicMeter), steel ? MPa(a.MinimumYieldStress) : 0)
            { Concrete = a.StructuralAssetClass == StructuralAssetClass.Concrete, Cylinder = a.StructuralAssetClass == StructuralAssetClass.Concrete ? MPa(a.ConcreteCompression) : 0 };
    }

    // ---------- Panels ----------

    private object? Panel(AnalyticalPanel p)
    {
        if (p.AnalyzeAs is AnalyzeAs.NotForAnalysis or AnalyzeAs.SlabOnGrade or AnalyzeAs.Mat) return null; // on the ground, or meant to be left out
        static Point3[] Corners(CurveLoop l) => l.SelectMany(c => c.Tessellate().SkipLast(1)).Select(At).ToArray();
        var loops = new List<Point3[]> { Corners(p.GetOuterContour()) };
        foreach (var id in p.GetAnalyticalOpeningsIds())
            if (_doc.GetElement(id) is AnalyticalOpening o) loops.Add(Corners(o.GetOuterContour()));
        var physical = PhysicalOf(p);
        var type = physical is Floor f ? _doc.GetElement(f.GetTypeId()) as FloorType : null;
        var deck = type?.GetCompoundStructure()?.GetLayers().Any(l => l.Function == MaterialFunctionAssignment.StructuralDeck) == true;
        var span = default(Point3);
        if (deck && physical is Floor floor) { var angle = floor.SpanDirectionAngle; span = new(Math.Cos(angle), Math.Sin(angle), 0); }
        return new FrameFloor(p.Id.Value, MarkOf(physical) ?? (_doc.GetElement(physical?.LevelId ?? ElementId.InvalidElementId) as Level)?.Name ?? $"Panel {p.Id.Value}", loops, WeightOf(p, physical), span) { TwoWay = p.AnalyzeAs == AnalyzeAs.SlabTwoWay };
    }

    /// <summary>
    /// Structural walls as members: each stands in the middle of its length, as deep as it is long, a storey at a time. Its weight goes with it. The
    /// panel stays for what is drawn on it. One that is not upright and square, or has openings, does not stiffen the frame, which is said.
    /// </summary>
    private void Walls(FrameFloor[] floors, List<FrameMember> members)
    {
        var levels = floors.Where(f => f.Loops[0].Max(p => p.Z) - f.Loops[0].Min(p => p.Z) < 0.02).Select(f => f.Loops[0][0].Z).Distinct().Order().ToArray();
        var (open, odd) = (0, 0);
        for (var i = 0; i < floors.Length; i++)
        {
            if (_doc.GetElement(new ElementId(floors[i].Element)) is not AnalyticalPanel { StructuralRole: AnalyticalStructuralRole.StructuralRoleWall, Thickness: > 0 } p) continue;
            var corners = floors[i].Loops[0];
            double low = corners.Min(c => c.Z), high = corners.Max(c => c.Z);
            Point3[] foot = corners.Where(c => c.Z < low + 0.02).ToArray(), head = corners.Where(c => c.Z > high - 0.02).ToArray();
            if (floors[i].Loops.Count > 1) { open++; continue; }
            if (corners.Length != 4 || foot.Length != 2 || high - low < 0.5 || head.Any(h => foot.All(f => Math.Abs(f.X - h.X) + Math.Abs(f.Y - h.Y) > 0.05))) { odd++; continue; }
            var (middle, along, physical) = (0.5 * (foot[0] + foot[1]), foot[1] - foot[0], PhysicalOf(p));
            var material = MaterialOf(p.MaterialId, physical);
            if (_materials[material].E <= 0) { odd++; continue; }
            var section = new FrameSection($"Wall {along.Length * 1000:0} x {p.Thickness * Metres * 1000:0}", SectionShape.Bar, along.Length, p.Thickness * Metres, 0, 0, 0);
            var at = _sections.IndexOf(section);
            if (at < 0) { _sections.Add(section); at = _sections.Count - 1; }
            var name = MarkOf(physical) ?? MarkOf(p) ?? $"Wall {(physical ?? p).Id.Value}";
            var cuts = levels.Where(z => z > low + 0.05 && z < high - 0.05).Prepend(low).Append(high).ToArray();
            for (var k = 1; k < cuts.Length; k++) members.Add(new(p.Id.Value, name, MemberRole.Wall, at, material, middle with { Z = cuts[k - 1] }, middle with { Z = cuts[k] }, along.Unit(), 0, 0, physical?.Id.Value ?? 0));
            floors[i] = floors[i] with { Weight = 0, Stiffens = true };
        }
        if (open > 0) _problems.Add($"{open:N0} {(open == 1 ? "wall has openings and does" : "walls have openings and do")} not stiffen the frame yet. Split {(open == 1 ? "it" : "them")} beside the openings in Revit to have the solid parts count.");
        if (odd > 0) _problems.Add($"{odd:N0} {(odd == 1 ? "wall is" : "walls are")} not upright and rectangular and {(odd == 1 ? "does" : "do")} not stiffen the frame.");
    }

    /// <summary>Its own weight in kN/m²: what its materials come to over its area, or its thickness when nothing real stands behind it.</summary>
    private double WeightOf(AnalyticalPanel p, Element? physical)
    {
        const double gravity = 9.81 / 1000;
        if (physical?.get_Parameter(BuiltInParameter.HOST_AREA_COMPUTED)?.AsDouble() is > 0 and var area)
        {
            var mass = 0.0;
            foreach (var id in physical.GetMaterialIds(false))
                if (Density(id) is > 0 and var d) mass += d * UnitUtils.ConvertFromInternalUnits(physical.GetMaterialVolume(id), UnitTypeId.CubicMeters);
            if (mass > 0) return mass * gravity / UnitUtils.ConvertFromInternalUnits(area, UnitTypeId.SquareMeters);
        }
        return p.Thickness * Metres * (Density(p.MaterialId) is > 0 and var own ? own : 2500) * gravity;

        double Density(ElementId id) => (_doc.GetElement(id) as Material)?.StructuralAssetId is { } s && (_doc.GetElement(s) as PropertySetElement)?.GetStructuralAsset() is { } a
            ? UnitUtils.ConvertFromInternalUnits(a.Density, UnitTypeId.KilogramsPerCubicMeter) : 0;
    }

    // ---------- Supports ----------

    private object? Support(BoundaryConditions b)
    {
        if (b.GetBoundaryConditionsType() != BoundaryConditionsType.Point)
        {
            _problems.Add("Line and area boundary conditions are not used yet; only those at points are.");
            return null;
        }
        // 0 is held, 1 is free, 2 is a spring; along and about the axes of the condition itself.
        var axes = b.GetDegreesOfFreedomCoordinateSystem();
        var held = Directions.None;
        var springs = false;
        foreach (var (parameter, axis, turn) in new[]
        {
            (BuiltInParameter.BOUNDARY_DIRECTION_X, axes.BasisX, false), (BuiltInParameter.BOUNDARY_DIRECTION_Y, axes.BasisY, false), (BuiltInParameter.BOUNDARY_DIRECTION_Z, axes.BasisZ, false),
            (BuiltInParameter.BOUNDARY_DIRECTION_ROT_X, axes.BasisX, true), (BuiltInParameter.BOUNDARY_DIRECTION_ROT_Y, axes.BasisY, true), (BuiltInParameter.BOUNDARY_DIRECTION_ROT_Z, axes.BasisZ, true),
        })
        {
            var state = b.get_Parameter(parameter)?.AsInteger() ?? 0;
            springs |= state == 2;
            if (state == 1) continue;
            var along = Math.Abs(axis.X) > 0.7 ? 0 : Math.Abs(axis.Y) > 0.7 ? 1 : 2; // the building's direction nearest to it
            held |= (Directions)(1 << (along + (turn ? 3 : 0)));
        }
        if (springs) _problems.Add($"The support at {At(b.Point).X:0.0}, {At(b.Point).Y:0.0} m has springs, which are taken as holding fast.");
        return new FrameSupport(At(b.Point), held);
    }

    // ---------- Loads ----------

    private static LoadNature NatureOf(LoadCase c) => (BuiltInCategory)c.SubcategoryId.Value switch
    {
        BuiltInCategory.OST_LoadCasesDead => LoadNature.Dead,
        BuiltInCategory.OST_LoadCasesLive => LoadNature.Live,
        BuiltInCategory.OST_LoadCasesRoofLive => LoadNature.RoofLive,
        BuiltInCategory.OST_LoadCasesSnow => LoadNature.Snow,
        BuiltInCategory.OST_LoadCasesWind => LoadNature.Wind,
        BuiltInCategory.OST_LoadCasesTemperature => LoadNature.Temperature,
        BuiltInCategory.OST_LoadCasesAccidental => LoadNature.Accidental,
        BuiltInCategory.OST_LoadCasesSeismic => LoadNature.Seismic,
        _ => LoadNature.Other,
    };

    private IEnumerable<FrameLoad> Load(LoadBase l, Dictionary<ElementId, int> caseAt)
    {
        if (l.IsReaction || !caseAt.TryGetValue(l.LoadCaseId, out var at)) yield break;
        var turn = l.OrientTo switch
        {
            LoadOrientTo.HostLocalCoordinateSystem when _doc.GetElement(l.HostElementId) is AnalyticalElement host => host.GetTransform(),
            LoadOrientTo.WorkPlane when _doc.GetElement(l.WorkPlaneId) is SketchPlane plane => Axes(plane.GetPlane()),
            _ => Transform.Identity,
        };
        Point3 In(XYZ v, ForgeTypeId unit) { var w = turn.OfVector(v); double C(double x) => UnitUtils.ConvertFromInternalUnits(x, unit); return new(C(w.X), C(w.Y), C(w.Z)); }
        var (id, host1) = (l.Id.Value, l.HostElementId == ElementId.InvalidElementId ? 0 : l.HostElementId.Value);
        switch (l)
        {
            case PointLoad p:
                yield return new(id, at, LoadKind.Point, new[] { new[] { At(p.Point) } }, new[] { In(p.ForceVector, UnitTypeId.Kilonewtons) }, new[] { In(p.MomentVector, UnitTypeId.KilonewtonMeters) }, false, host1);
                break;
            case LineLoad n:
                Point3 f1 = In(n.ForceVector1, UnitTypeId.KilonewtonsPerMeter), f2 = n.IsUniform ? f1 : In(n.ForceVector2, UnitTypeId.KilonewtonsPerMeter);
                Point3 m1 = In(n.MomentVector1, UnitTypeId.KilonewtonMetersPerMeter), m2 = n.IsUniform ? m1 : In(n.MomentVector2, UnitTypeId.KilonewtonMetersPerMeter);
                var curve = n.GetCurve();
                var points = (curve is Line ? new[] { curve.GetEndPoint(0), curve.GetEndPoint(1) } : curve.Tessellate().ToArray()).Select(At).ToArray();
                double done = 0, whole = Enumerable.Range(1, points.Length - 1).Sum(i => (points[i] - points[i - 1]).Length);
                for (var i = 1; i < points.Length; i++)
                {
                    var (a, b) = (points[i - 1], points[i]);
                    double from = done / whole, to = (done += (b - a).Length) / whole;
                    var on = (b - a).Unit();
                    // Projected: counted along the line as the load's own direction sees it.
                    Point3 Seen(Point3 q) => n.IsProjected && n.OrientTo == LoadOrientTo.Project && q.Length > 0 ? Math.Sqrt(Math.Max(0, 1 - Math.Pow(on.Dot(q.Unit()), 2))) * q : q;
                    yield return new(id, at, LoadKind.Line, new[] { new[] { a, b } }, new[] { Seen(f1 + from * (f2 - f1)), Seen(f1 + to * (f2 - f1)) }, new[] { m1 + from * (m2 - m1), m1 + to * (m2 - m1) }, false, host1);
                }
                break;
            case AreaLoad s:
                var forces = new List<XYZ> { s.ForceVector1 };
                if (s.NumRefPoints > 1) forces.Add(s.ForceVector2);
                if (s.NumRefPoints > 2) forces.Add(s.ForceVector3);
                var all = forces.Select(f => In(f, UnitTypeId.KilonewtonsPerSquareMeter)).ToArray();
                var mean = 1.0 / all.Length * all.Aggregate((x, y) => x + y);
                if (all.Any(f => (f - mean).Length > 0.01 * Math.Max(mean.Length, 0.01))) _problems.Add($"An area load in {s.LoadCaseName} is not the same all over; it is used at its average, {mean.Length:0.0} kN/m².");
                var loops = s.GetLoops().Select(c => c.SelectMany(x => x.Tessellate().SkipLast(1)).Select(At).ToArray()).Where(c => c.Length > 2).ToArray();
                if (loops.Length > 0) yield return new(id, at, LoadKind.Area, loops, new[] { mean }, Array.Empty<Point3>(), s.IsProjected && s.OrientTo == LoadOrientTo.Project, host1);
                break;
        }

        static Transform Axes(Plane p) { var t = Transform.Identity; (t.BasisX, t.BasisY, t.BasisZ) = (p.XVec, p.YVec, p.Normal); return t; }
    }

    private object? Combination(LoadCombination c, Dictionary<ElementId, int> caseAt)
    {
        if (c.Type == LoadCombinationType.Envelope) return null; // the worst of others, which are here themselves
        var parts = new SortedDictionary<int, double>();
        void Add(LoadCombination of, double by, int deep)
        {
            if (deep > 20) return; // one inside itself
            foreach (var p in of.GetComponents())
                if (caseAt.TryGetValue(p.LoadCaseOrCombinationId, out var i)) parts[i] = parts.GetValueOrDefault(i) + by * p.Factor;
                else if (_doc.GetElement(p.LoadCaseOrCombinationId) is LoadCombination inner) Add(inner, by * p.Factor, deep + 1);
        }
        Add(c, 1, 0);
        if (parts.Count == 0) return null;
        // By name: later Revits know more kinds of serviceability than 2025 does.
        var state = c.State.ToString();
        return new FrameCombination(c.Id.Value, c.Name, state.StartsWith("Serviceability", StringComparison.Ordinal) ? LimitState.Serviceability : state == "Ultimate" ? LimitState.Ultimate : LimitState.Other, parts.Select(p => new CasePart(p.Key, p.Value)).ToArray());
    }
}
