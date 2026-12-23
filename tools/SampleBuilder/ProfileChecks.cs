using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// The profile components of panel 6 - Geometry in a millimetre document: every Profile type solves to the profile of its values,
    /// switching the type from the menu keeps the wires of inputs with the same name and can be undone, the type and internalised
    /// profiles survive save and reopen, and Curve Profile, the operators and Deconstruct Profile give the expected profiles.
    /// </summary>
    internal static class ProfileChecks
    {
        /// <summary>One valid profile of each parameterised type, in metres.</summary>
        private static readonly ParameterizedProfile[] Examples =
        {
            new RectangleProfile(0.3, 0.2),
            new RoundedRectangleProfile(0.3, 0.2, 0.03),
            new RectangleHollowProfile(0.3, 0.2, 0.01, 0.005, 0.015),
            new CircleProfile(0.1),
            new CircleHollowProfile(0.1, 0.01),
            new EllipseProfile(0.2, 0.1),
            new TrapeziumProfile(0.3, 0.2, 0.1, 0.02),
            new IShapeProfile(0.2, 0.4, 0.01, 0.02, 0.015, 0.005, 0.1),
            new AsymmetricIShapeProfile(0.3, 0.5, 0.012, 0.025, 0.2, 0.02, 0.01, 0.008),
            new LShapeProfile(0.15, 0.1, 0.012, 0.012, 0.006, 0.02),
            new TShapeProfile(0.3, 0.2, 0.012, 0.02, 0.01, 0.004, 0.002, 0.02, 0.15),
            new UShapeProfile(0.3, 0.1, 0.01, 0.016, 0.016, 0.008, 0.14),
            new CShapeProfile(0.2, 0.08, 0.003, 0.025, 0.004),
            new ZShapeProfile(0.2, 0.08, 0.006, 0.01, 0.008, 0.004),
            new CraneRailAShapeProfile(0.15, 0.22, 0.02, 0.1, 0.05, 0.03, 0.04, 0.16, 0.012, 0.035, 0.022),
            new CraneRailFShapeProfile(0.2, 0.1, null, 0.03, 0.02, 0.03, 0.015, 0.025),
        };

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            if (Examples.Select(e => ProfileType.Of(e)).Distinct().Count() != ProfileType.All.Count)
                throw new InvalidOperationException("Profiles: the check needs one example of each type.");

            var canvas = new Canvas();
            using (canvas.Document)
            {
                // Every type, from the menu, with its example's values in millimetres.
                var components = new List<(IGH_Component Component, ParameterizedProfile Expected)>();
                foreach (var (example, row) in Examples.Select((e, i) => (e, i)))
                {
                    var type = ProfileType.Of(example);
                    var component = (IGH_Component)canvas.Ifc("Profile", 0, row * 200);
                    ChooseType(component, type.Name);
                    if (component.Params.Input.Count != type.Dimensions.Count + 2 || component.Message != type.Name)
                        throw new InvalidOperationException($"Profiles: {type.Name} has {component.Params.Input.Count} inputs and message '{component.Message}'.");
                    var values = type.Values(example);
                    for (int i = 0; i < values.Count; i++)
                        if (values[i] is double value)
                            Canvas.Set(component, type.Dimensions[i].DisplayName, type.Dimensions[i].Kind == ProfileDimensionKind.Length ? value * 1000 : value);
                    components.Add((component, example));
                }
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                foreach (var (component, expected) in components)
                {
                    var type = ProfileType.Of(expected);
                    var errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(component.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                    if (errors.Count > 0) throw new InvalidOperationException($"Profiles: {type.Name}: {string.Join(" ", errors)}");
                    if (type.OnlyIfc2x3 != component.RuntimeMessages(GH_RuntimeMessageLevel.Remark).Any(m => m.Contains("IFC2X3")))
                        throw new InvalidOperationException($"Profiles: {type.Name} must remark on IFC2X3 exactly when it exists only there.");
                    AssertValues(expected, Single(component), type.Name);
                }

                // Switching the type keeps the wire of an input with the same name, drops the others, and undoes.
                var switched = components[0].Component;
                var width = canvas.Slider("Width", 0, 1000, 400, -300, 0);
                canvas.Wire(width, switched, "XDim");
                var name = canvas.Panel(-300, 60, text: "Switched");
                canvas.Wire(name, switched, "Name");
                ChooseType(switched, "Rounded Rectangle");
                if (Canvas.Input(switched, "XDim").Sources.SingleOrDefault() != width ||
                    Canvas.Input(switched, "Name").Sources.SingleOrDefault() != name)
                    throw new InvalidOperationException("Profiles: switching to Rounded Rectangle lost the wires of XDim or Name.");
                if (canvas.Document.UndoServer.UndoNames.First() != "Profile type Rounded Rectangle")
                    throw new InvalidOperationException($"Profiles: the type switch recorded undo '{canvas.Document.UndoServer.UndoNames.First()}'.");
                canvas.Document.UndoServer.PerformUndo();
                if (switched.Message != "Rectangle" || switched.Params.Input.Count != 4 || Canvas.Input(switched, "XDim").SourceCount != 1)
                    throw new InvalidOperationException($"Profiles: undo left type '{switched.Message}' with {switched.Params.Input.Count} inputs.");
                ChooseType(switched, "Rounded Rectangle");
                Canvas.Set(switched, "Rounding Radius", 10.0);
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                var rounded = (RoundedRectangleProfile)Single(switched);
                if (Math.Abs(rounded.XDim - 0.4) > 1e-12 || rounded.Name != "Switched")
                    throw new InvalidOperationException($"Profiles: the switched profile is {rounded.XDim} m wide and named '{rounded.Name}'.");

                // Curve Profile: a NURBS outline with a circular hole; an open curve; a thickness.
                var curveProfile = (IGH_Component)canvas.Ifc("Curve Profile", 600, 0);
                var outline = Curve.CreateInterpolatedCurve(new[] { new Point3d(0, 0, 0), new Point3d(500, -100, 0), new Point3d(900, 200, 0), new Point3d(400, 600, 0), new Point3d(0, 0, 0) }, 3, CurveKnotStyle.ChordPeriodic);
                Canvas.Set(curveProfile, "Curve", outline);
                Canvas.Set(curveProfile, "Holes", new ArcCurve(new Circle(new Point3d(400, 200, 0), 50)));
                var openProfile = (IGH_Component)canvas.Ifc("Curve Profile", 600, 200);
                Canvas.Set(openProfile, "Curve", new PolylineCurve(new[] { new Point3d(0, 0, 0), new Point3d(1000, 0, 0), new Point3d(1000, 500, 0) }));
                var thickProfile = (IGH_Component)canvas.Ifc("Curve Profile", 600, 400);
                Canvas.Set(thickProfile, "Curve", new PolylineCurve(new[] { new Point3d(0, 0, 0), new Point3d(1000, 0, 0), new Point3d(1000, 500, 0) }));
                Canvas.Set(thickProfile, "Thickness", 20.0);

                // Operators and Deconstruct Profile.
                var mirrored = canvas.Ifc("Mirrored Profile", 900, 0);
                canvas.Wire(components[9].Component, mirrored, "Profile");
                var derived = canvas.Ifc("Derived Profile", 900, 200);
                canvas.Wire(components[9].Component, derived, "Profile");
                Canvas.Set(derived, "Transform", new GH_Transform(Transform.Translation(100, 50, 0) * Transform.Rotation(Math.PI / 2, Point3d.Origin)));
                var composite = canvas.Ifc("Composite Profile", 1200, 0);
                canvas.Wire(components[9].Component, composite, "Profiles");
                canvas.Wire(mirrored, composite, "Profiles");
                var deconstruct = (IGH_Component)canvas.Ifc("Deconstruct Profile", 1200, 200);
                canvas.Wire(components[7].Component, deconstruct, "Profile");
                var parts = (IGH_Component)canvas.Ifc("Deconstruct Profile", 1200, 400);
                canvas.Wire(composite, parts, "Profile");
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);

                var area = (ArbitraryProfile)Single(curveProfile);
                if (area.Holes.Count != 1 || !(area.Outer.Segments.Single() is NurbsSegment))
                    throw new InvalidOperationException($"Profiles: Curve Profile gave {area.Holes.Count} holes and outline segments {string.Join(", ", area.Outer.Segments.Select(s => s.GetType().Name))}.");
                if (!(Single(openProfile) is OpenProfile) || !(Single(thickProfile) is CenterLineProfile centre) || Math.Abs(centre.Thickness - 0.02) > 1e-12)
                    throw new InvalidOperationException("Profiles: an open curve must give an open profile, and a thickness a centre line profile of 0.02 m.");
                if (!(Single((IGH_Component)mirrored) is MirroredProfile) || !(Single((IGH_Component)derived) is DerivedProfile turned) ||
                    Math.Abs(turned.Operator.Apply(new[] { 1.0, 0, 0 })[1] - 1.05) > 1e-12)
                    throw new InvalidOperationException("Profiles: Mirrored Profile or Derived Profile (turned a quarter and moved 0.1, 0.05 m) gave another profile.");
                var combined = Single((IGH_Component)composite) as CompositeProfile;
                if (combined?.Profiles.Count != 2) throw new InvalidOperationException("Profiles: Composite Profile must combine its two profiles.");
                var dimensionNames = Strings(deconstruct, "Dimension Names");
                var dimensionValues = Canvas.Output(deconstruct, "Dimension Values").VolatileData.AllData(false).ToList();
                if (Strings(deconstruct, "Type").Single() != "IfcIShapeProfileDef" || dimensionNames.Count != ProfileType.Find("I").Dimensions.Count ||
                    dimensionValues.Count != dimensionNames.Count || dimensionNames[0] != "OverallWidth" || Math.Abs(((GH_Number)dimensionValues[0]).Value - 200) > 1e-9)
                    throw new InvalidOperationException($"Profiles: Deconstruct Profile gave type {Strings(deconstruct, "Type").Single()} and dimensions {string.Join(", ", dimensionNames)}.");
                if (Canvas.Output(parts, "Parts").VolatileData.DataCount != 2 || Strings(parts, "Type").Single() != "IfcCompositeProfileDef")
                    throw new InvalidOperationException("Profiles: Deconstruct Profile must give the two parts of a composite.");
                foreach (var obj in new[] { curveProfile, openProfile, thickProfile, (IGH_Component)mirrored, (IGH_Component)derived, (IGH_Component)composite, deconstruct, parts })
                    if (obj.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count > 0 || obj.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Count > 0)
                        throw new InvalidOperationException($"Profiles: {obj.Name}: {string.Join(" ", obj.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(obj.RuntimeMessages(GH_RuntimeMessageLevel.Warning)))}");

                // Internalised profiles (the composite, the NURBS area and a crane rail, which is saved in IFC2X3) in a Profile parameter.
                var holder = (IGH_Param)canvas.Ifc("Profile", 1500, 0, parameter: true);
                var goo = plugin.GetType("IfcHopper.Types.ProfileGoo", throwOnError: true);
                var internalised = new Profile[] { combined, area, Examples[14] };
                holder.GetType().GetMethod("SetPersistentData", new[] { typeof(object[]) })
                    .Invoke(holder, new object[] { internalised.Select(p => Activator.CreateInstance(goo, p)).ToArray() });

                // Save and reopen.
                var archive = new GH_Archive();
                if (!archive.AppendObject(canvas.Document, "Definition")) throw new InvalidOperationException("Profiles: the definition could not be saved.");
                var reopened = new GH_Document();
                if (!archive.ExtractObject(reopened, "Definition")) throw new InvalidOperationException("Profiles: the definition could not be reopened.");
                using (reopened)
                {
                    reopened.Enabled = true;
                    reopened.NewSolution(true, GH_SolutionMode.Silent);
                    foreach (var (component, expected) in components.Skip(1))
                    {
                        var copy = (IGH_Component)reopened.FindObject(component.InstanceGuid, false);
                        if (copy.Message != ProfileType.Of(expected).Name) throw new InvalidOperationException($"Profiles: {ProfileType.Of(expected).Name} reopened as '{copy.Message}'.");
                        AssertValues(expected, Single(copy), copy.Message + " (reopened)");
                    }
                    var reopenedSwitched = (IGH_Component)reopened.FindObject(switched.InstanceGuid, false);
                    if (reopenedSwitched.Message != "Rounded Rectangle" || Canvas.Input(reopenedSwitched, "XDim").SourceCount != 1)
                        throw new InvalidOperationException("Profiles: the switched component must reopen as Rounded Rectangle with its wire.");
                    var reopenedHolder = (IGH_Param)reopened.FindObject(holder.InstanceGuid, false);
                    var restored = reopenedHolder.VolatileData.AllData(true).Select(g => ((IGH_Goo)g).ScriptVariable()).Cast<Profile>().ToList();
                    if (restored.Count != 3 || !(restored[0] is CompositeProfile c) || c.Profiles.Count != 2 || !(restored[2] is CraneRailAShapeProfile) ||
                        !SameNurbs(area, (ArbitraryProfile)restored[1]))
                        throw new InvalidOperationException($"Profiles: internalised profiles reopened as {string.Join(", ", restored.Select(p => p?.GetType().Name))}.");
                }
            }
            Console.WriteLine($"Profile checks passed: {ProfileType.All.Count} types solved in mm, type switch with wires and undo, Curve Profile (NURBS, open, thickness), " +
                "Mirrored, Derived, Composite and Deconstruct Profile, save and reopen with internalised profiles.");
        }

        /// <summary>Chooses a profile type from the component's menu, as a user does.</summary>
        internal static void ChooseType(IGH_Component component, string type)
        {
            using (var menu = new ContextMenuStrip())
            {
                ((GH_Component)component).AppendMenuItems(menu);
                var types = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Profile type");
                types.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text == type).PerformClick();
            }
        }

        private static Profile Single(IGH_Component component)
        {
            var data = component.Params.Output[0].VolatileData.AllData(true).ToList();
            if (data.Count != 1) throw new InvalidOperationException($"Profiles: {component.Name} ({component.Message}) gave {data.Count} values: " +
                string.Join(" ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            return (Profile)data[0].ScriptVariable();
        }

        private static List<string> Strings(IGH_Component component, string output) =>
            Canvas.Output(component, output).VolatileData.AllData(true).Select(g => g.ToString()).ToList();

        private static void AssertValues(ParameterizedProfile expected, Profile actual, string what)
        {
            var type = ProfileType.Of(expected);
            if (!(actual is ParameterizedProfile parameterized) || ProfileType.Of(parameterized) != type)
                throw new InvalidOperationException($"Profiles: {what} gave a {actual?.GetType().Name}.");
            var (want, got) = (type.Values(expected), type.Values(parameterized));
            for (int i = 0; i < want.Count; i++)
                if (want[i].HasValue != got[i].HasValue || want[i].HasValue && Math.Abs(want[i].Value - got[i].Value) > 1e-12)
                    throw new InvalidOperationException($"Profiles: {what}: {type.Dimensions[i].Name} is {got[i]}, expected {want[i]}.");
        }

        /// <summary>Whether two area profiles have one NURBS outline each with the same control points (to 1e-9 m) and holes.</summary>
        private static bool SameNurbs(ArbitraryProfile expected, ArbitraryProfile actual)
        {
            if (!(expected.Outer.Segments.Single() is NurbsSegment a) || actual.Outer.Segments.Count != 1 || !(actual.Outer.Segments[0] is NurbsSegment b))
                return false;
            return a.Degree == b.Degree && a.ControlPoints.Count == b.ControlPoints.Count && expected.Holes.Count == actual.Holes.Count &&
                a.ControlPoints.Zip(b.ControlPoints, (p, q) => p.Zip(q, (x, y) => Math.Abs(x - y)).Max()).All(d => d <= 1e-9);
        }
    }
}
