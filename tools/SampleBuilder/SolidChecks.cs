using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// The solid components of panel 6 - Geometry in a millimetre document: Extrusion, Tapered Extrusion, Revolution and Tapered Revolution
    /// give the solids of their inputs in metres, Breps of the same volume (only when the Brep output is connected), errors for values IFC
    /// refuses, and solids internalised in a Solid parameter survive save and reopen.
    /// </summary>
    internal static class SolidChecks
    {
        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var profileGoo = plugin.GetType("IfcHopper.Types.ProfileGoo", throwOnError: true);
            object Goo(Profile p) => Activator.CreateInstance(profileGoo, p);

            var rectangle = new RectangleProfile(0.3, 0.2);
            var circle = new CircleProfile(0.1);
            // Off the axis for revolutions: centred at x = 1 m in the profile plane.
            var offAxis = new RectangleProfile(0.2, 0.1, new Affine(new[] { 1.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));
            var offAxisEnd = new RectangleProfile(0.1, 0.3, offAxis.Position);

            var canvas = new Canvas();
            using (canvas.Document)
            {
                var turned = new Plane(new Point3d(10000, 20000, 500), new Vector3d(0, 1, 0), new Vector3d(-1, 0, 0));
                var extrusion = (IGH_Component)canvas.Ifc("Extrusion", 0, 0);
                Canvas.Set(extrusion, "Profile", Goo(rectangle));
                Canvas.Set(extrusion, "Position", turned);
                Canvas.Set(extrusion, "Depth", 3000.0);
                var slanted = (IGH_Component)canvas.Ifc("Extrusion", 0, 200);
                Canvas.Set(slanted, "Profile", Goo(circle));
                Canvas.Set(slanted, "Direction", new Vector3d(0, 3, 4));
                Canvas.Set(slanted, "Depth", 1000.0);
                var tapered = (IGH_Component)canvas.Ifc("Tapered Extrusion", 0, 400);
                Canvas.Set(tapered, "Start Profile", Goo(rectangle));
                Canvas.Set(tapered, "End Profile", Goo(new DerivedProfile(rectangle, new Affine(new[] { 0.0, 0, 0 }, new[] { 0.5, 0, 0 }, new[] { 0, 0.5, 0 }, new[] { 0, 0, 1.0 }))));
                Canvas.Set(tapered, "Depth", 2000.0);
                var revolution = (IGH_Component)canvas.Ifc("Revolution", 0, 600);
                Canvas.Set(revolution, "Profile", Goo(offAxis));
                Canvas.Set(revolution, "Axis", new GH_Line(new Line(0, 0, 0, 0, 1000, 0)));
                Canvas.Set(revolution, "Angle", Math.PI / 2);
                var turn = (IGH_Component)canvas.Ifc("Revolution", 0, 800);
                Canvas.Set(turn, "Profile", Goo(offAxis));
                Canvas.Set(turn, "Axis", new GH_Line(new Line(0, 0, 0, 0, 1000, 0)));
                var taperedTurn = (IGH_Component)canvas.Ifc("Tapered Revolution", 0, 1000);
                Canvas.Set(taperedTurn, "Start Profile", Goo(offAxis));
                Canvas.Set(taperedTurn, "End Profile", Goo(offAxisEnd));
                Canvas.Set(taperedTurn, "Axis", new GH_Line(new Line(0, 0, 0, 0, 1000, 0)));
                Canvas.Set(taperedTurn, "Angle", Math.PI);
                var all = new[] { extrusion, slanted, tapered, revolution, turn, taperedTurn };
                var breps = all.Select((c, i) =>
                {
                    var holder = canvas.Add(new Param_Brep(), 400, i * 200);
                    canvas.Wire(c, holder, "Brep", "Brep");
                    return holder;
                }).ToList();

                // Values IFC refuses.
                var acrossAxis = (IGH_Component)canvas.Ifc("Revolution", 800, 0);
                Canvas.Set(acrossAxis, "Profile", Goo(rectangle));
                Canvas.Set(acrossAxis, "Axis", new GH_Line(new Line(0, 0, 0, 0, 1000, 0)));
                var outOfPlane = (IGH_Component)canvas.Ifc("Revolution", 800, 200);
                Canvas.Set(outOfPlane, "Profile", Goo(offAxis));
                Canvas.Set(outOfPlane, "Axis", new GH_Line(new Line(0, 0, 0, 0, 0, 1000)));
                var negative = (IGH_Component)canvas.Ifc("Extrusion", 800, 400);
                Canvas.Set(negative, "Profile", Goo(rectangle));
                Canvas.Set(negative, "Depth", -10.0);
                var otherType = (IGH_Component)canvas.Ifc("Tapered Extrusion", 800, 600);
                Canvas.Set(otherType, "Start Profile", Goo(rectangle));
                Canvas.Set(otherType, "End Profile", Goo(circle));
                Canvas.Set(otherType, "Depth", 1000.0);

                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                foreach (var c in all)
                {
                    var messages = c.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(c.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                    if (messages.Count > 0) throw new InvalidOperationException($"Solids: {c.Name}: {string.Join(" ", messages)}");
                }
                var e = (ExtrudedAreaSolid)Single(extrusion);
                if (Math.Abs(e.Depth - 3) > 1e-12 || Distance(e.Position.Origin, new[] { 10, 20, 0.5 }) > 1e-12 || Distance(e.Position.X, new[] { 0, 1.0, 0 }) > 1e-12)
                    throw new InvalidOperationException($"Solids: Extrusion gave depth {e.Depth} m at ({string.Join(", ", e.Position.Origin)}).");
                var s = (ExtrudedAreaSolid)Single(slanted);
                if (Distance(s.Direction, new[] { 0, 0.6, 0.8 }) > 1e-12)
                    throw new InvalidOperationException($"Solids: the slanted Extrusion has direction ({string.Join(", ", s.Direction)}).");
                var r = (RevolvedAreaSolid)Single(revolution);
                if (Math.Abs(r.Angle - Math.PI / 2) > 1e-12 || Distance(r.AxisDirection, new[] { 0, 1.0, 0 }) > 1e-12)
                    throw new InvalidOperationException($"Solids: Revolution gave angle {r.Angle} about ({string.Join(", ", r.AxisDirection)}).");
                if (Math.Abs(((RevolvedAreaSolid)Single(turn)).Angle - 2 * Math.PI) > 1e-12) throw new InvalidOperationException("Solids: Angle must default to a whole turn.");

                // Breps against the exact volumes (mm³), and against the faceted solids for tapered revolutions.
                var exact = new[]
                {
                    0.06 * 3, Math.PI * 0.01 * 0.8, 2.0 / 3 * (0.06 + 0.015 + 0.03), Math.PI / 2 * 1 * 0.02, 2 * Math.PI * 1 * 0.02,
                    Single(taperedTurn).ToMesh().SignedVolume(),
                };
                for (int i = 0; i < all.Length; i++)
                {
                    var brep = breps[i].VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                    if (brep == null || !brep.IsSolid) throw new InvalidOperationException($"Solids: {all[i].Name} (row {i}) gave no closed Brep.");
                    var volume = brep.GetVolume() * 1e-9;
                    var tolerance = i == 5 ? 0.02 : 1e-6;
                    if (Math.Abs(volume / exact[i] - 1) > tolerance)
                        throw new InvalidOperationException($"Solids: the Brep of {all[i].Name} (row {i}) has volume {volume} m³, expected {exact[i]}.");
                    var mesh = Single(all[i]).ToMesh();
                    var meshBox = new BoundingBox(mesh.Vertices.Select(v => new Point3d(v[0] * 1000, v[1] * 1000, v[2] * 1000)));
                    var brepBox = brep.GetBoundingBox(true);
                    if (meshBox.Min.DistanceTo(brepBox.Min) > 60 || meshBox.Max.DistanceTo(brepBox.Max) > 60)
                        throw new InvalidOperationException($"Solids: the Brep of {all[i].Name} (row {i}) spans {brepBox.Min} – {brepBox.Max}, its mesh {meshBox.Min} – {meshBox.Max}.");
                }
                // The revolution turns counterclockwise about +Y: x = 1 m goes to z = −1 m.
                if (breps[3].VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).Single().GetBoundingBox(true).Min.Z > -1000)
                    throw new InvalidOperationException("Solids: the Revolution's Brep turns the wrong way.");

                // Tapered solids between rounded rectangles: arcs pair with arcs. The Breps against the faceted solids: within 1 % for the extrusion
                // (arc chords), 2 % for the revolution (also the chords of the turn, 1 % for steps of 0.25 rad).
                var roundedStart = new RoundedRectangleProfile(0.2, 0.1, 0.02, offAxis.Position);
                var roundedEnd = new RoundedRectangleProfile(0.1, 0.3, 0.04, offAxis.Position);
                var roundedExtrusion = (IGH_Component)canvas.Ifc("Tapered Extrusion", 1200, 400);
                Canvas.Set(roundedExtrusion, "Start Profile", Goo(roundedStart));
                Canvas.Set(roundedExtrusion, "End Profile", Goo(roundedEnd));
                Canvas.Set(roundedExtrusion, "Depth", 1000.0);
                var roundedRevolution = (IGH_Component)canvas.Ifc("Tapered Revolution", 1200, 600);
                Canvas.Set(roundedRevolution, "Start Profile", Goo(roundedStart));
                Canvas.Set(roundedRevolution, "End Profile", Goo(roundedEnd));
                Canvas.Set(roundedRevolution, "Axis", new GH_Line(new Line(0, 0, 0, 0, 1000, 0)));
                Canvas.Set(roundedRevolution, "Angle", 2.0);
                foreach (var c in new[] { roundedExtrusion, roundedRevolution })
                {
                    var holder = canvas.Add(new Param_Brep(), 1600, c.Attributes.Pivot.Y);
                    canvas.Wire(c, holder, "Brep", "Brep");
                    canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                    var brep = holder.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                    var faceted = Single(c).ToMesh().SignedVolume();
                    if (brep == null || !brep.IsSolid || Math.Abs(brep.GetVolume() * 1e-9 / faceted - 1) > (c == roundedRevolution ? 0.02 : 0.01))
                        throw new InvalidOperationException($"Solids: the rounded {c.Name} gave {(brep == null ? "no Brep" : $"a Brep of {brep.GetVolume() * 1e-9} m³")}, faceted {faceted} m³.");
                }

                // Brep only on demand.
                var unconnected = (IGH_Component)canvas.Ifc("Extrusion", 1200, 0);
                Canvas.Set(unconnected, "Profile", Goo(rectangle));
                Canvas.Set(unconnected, "Depth", 1000.0);
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                if (Canvas.Output(unconnected, "Brep").VolatileData.AllData(true).Any() || Canvas.Output(unconnected, "Solid").VolatileData.DataCount != 1)
                    throw new InvalidOperationException($"Solids: an unconnected Brep output must stay empty while the Solid is given; they hold " +
                        $"{Canvas.Output(unconnected, "Brep").VolatileData.AllData(true).Count()} and {Canvas.Output(unconnected, "Solid").VolatileData.DataCount} values.");

                Expect(acrossAxis, "axis");
                Expect(outOfPlane, "XY plane");
                Expect(negative, "positive");
                Expect(otherType, "");

                // Previews draw the Brep, not the IFC faceting: the preview bounds are the Brep's, and a transform that does not keep a solid
                // (a non-uniform scale) gives a Brep, not a mesh.
                var solidGoo = plugin.GetType("IfcHopper.Types.SolidGoo", throwOnError: true);
                foreach (var c in new[] { revolution, taperedTurn })
                {
                    var goo = (IGH_PreviewData)Activator.CreateInstance(solidGoo, Single(c));
                    var brepBox = Canvas.Output(c, "Brep").VolatileData.AllData(true).OfType<GH_Brep>().Single().Value.GetBoundingBox(false);
                    var previewBox = goo.ClippingBox;
                    if (previewBox.Min.DistanceTo(brepBox.Min) > 1e-3 || previewBox.Max.DistanceTo(brepBox.Max) > 1e-3)
                        throw new InvalidOperationException($"Solids: the {c.Name} preview spans {previewBox.Min}–{previewBox.Max}, its Brep {brepBox.Min}–{brepBox.Max}.");
                    var stretched = ((IGH_GeometricGoo)goo).Transform(Transform.Scale(Plane.WorldXY, 1, 2, 1));
                    if (!(stretched is GH_Brep stretchedBrep) || !stretchedBrep.Value.IsSolid)
                        throw new InvalidOperationException($"Solids: a stretched {c.Name} gave {stretched?.TypeName ?? "nothing"}, not a solid Brep.");
                }

                // Cap off: an open Brep of the sides only, and an uncapped solid; an open curve profile is accepted then.
                var open = (IGH_Component)canvas.Ifc("Extrusion", 1800, 400);
                Canvas.Set(open, "Profile", Goo(rectangle));
                Canvas.Set(open, "Depth", 1000.0);
                Canvas.Set(open, "Cap", false);
                var openBrep = canvas.Add(new Param_Brep(), 2000, 400);
                canvas.Wire(open, openBrep, "Brep", "Brep");
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var sides = openBrep.VolatileData.AllData(true).Select(g => ((GH_Brep)g).Value).SingleOrDefault();
                if (Single(open).Capped || sides == null || sides.IsSolid || sides.Faces.Count != 4 || Math.Abs(sides.GetArea() * 1e-6 - 2 * (0.3 + 0.2) * 1) > 1e-6)
                    throw new InvalidOperationException($"Solids: an uncapped Extrusion gave {(sides == null ? "no Brep" : $"a Brep of {sides.Faces.Count} faces, solid {sides.IsSolid}")}.");

                // Elements preview solid bodies as Breps too, cut by solid openings: a 4 × 0.2 × 3 m wall with a round hole of 0.5 m radius.
                var wallSolid = (IGH_Component)canvas.Ifc("Extrusion", 1800, 0);
                Canvas.Set(wallSolid, "Profile", Goo(new RectangleProfile(4, 0.2)));
                Canvas.Set(wallSolid, "Depth", 3000.0);
                var holeSolid = (IGH_Component)canvas.Ifc("Extrusion", 1800, 200);
                Canvas.Set(holeSolid, "Profile", Goo(new CircleProfile(0.5)));
                Canvas.Set(holeSolid, "Position", new Plane(new Point3d(0, 1000, 1500), Vector3d.XAxis, Vector3d.ZAxis));
                Canvas.Set(holeSolid, "Depth", 2000.0);
                var hole = canvas.Ifc("Opening", 2000, 200);
                canvas.Wire(holeSolid, hole, "Geometry", "Solid");
                var wall = canvas.Ifc("Object", 2200, 0);
                canvas.Wire(wallSolid, wall, "Geometry", "Solid");
                canvas.Wire(hole, wall, "Openings");
                var wallParam = (IGH_Param)canvas.Ifc("Element", 2400, 0, parameter: true);
                canvas.Wire(wall, wallParam, null);
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                var wallGoo = wallParam.VolatileData.AllData(true).Single();
                var previewBreps = (IReadOnlyList<Brep>)wallGoo.GetType().GetMethod("PreviewBreps", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(wallGoo, null);
                const double wallVolume = 4 * 0.2 * 3 - Math.PI * 0.5 * 0.5 * 0.2;
                if (previewBreps.Count != 1 || !previewBreps[0].IsSolid || Math.Abs(previewBreps[0].GetVolume() * 1e-9 / wallVolume - 1) > 1e-6)
                    throw new InvalidOperationException($"Solids: the wall previews {previewBreps.Count} Breps" +
                        (previewBreps.Count == 1 ? $" of {previewBreps[0].GetVolume() * 1e-9} m³, expected {wallVolume} m³." : ", expected one cut Brep."));

                // Internalised solids: all four kinds and a colour.
                var holder2 = (IGH_Param)canvas.Ifc("Solid", 1500, 0, parameter: true);
                var internalised = new BodyItem[] { Single(extrusion).WithColour(new Colour(1, 0, 0)), Single(tapered), Single(revolution), Single(taperedTurn) };
                holder2.GetType().GetMethod("SetPersistentData", new[] { typeof(object[]) })
                    .Invoke(holder2, new object[] { internalised.Select(i => Activator.CreateInstance(solidGoo, i)).ToArray() });

                var archive = new GH_Archive();
                if (!archive.AppendObject(canvas.Document, "Definition")) throw new InvalidOperationException("Solids: the definition could not be saved.");
                var reopened = new GH_Document();
                if (!archive.ExtractObject(reopened, "Definition")) throw new InvalidOperationException("Solids: the definition could not be reopened.");
                using (reopened)
                {
                    reopened.Enabled = true;
                    reopened.NewSolution(true, GH_SolutionMode.Silent);
                    var restored = ((IGH_Param)reopened.FindObject(holder2.InstanceGuid, false)).VolatileData.AllData(true).Select(g => ((IGH_Goo)g).ScriptVariable()).Cast<BodyItem>().ToList();
                    if (restored.Count != 4 || Enumerable.Range(0, 4).Any(i => restored[i].GetType() != internalised[i].GetType() ||
                        Math.Abs(restored[i].ToMesh().SignedVolume() - internalised[i].ToMesh().SignedVolume()) > 1e-9) || !Equals(restored[0].Colour, new Colour(1, 0, 0)))
                        throw new InvalidOperationException($"Solids: internalised solids reopened as {string.Join(", ", restored.Select(i => i?.GetType().Name))}.");
                    var copy = (IGH_Component)reopened.FindObject(revolution.InstanceGuid, false);
                    if (!(Single(copy) is RevolvedAreaSolid)) throw new InvalidOperationException("Solids: the reopened Revolution gave no solid.");
                }
            }
            Console.WriteLine("Solid checks passed: Extrusion (turned position, slanted direction), Tapered Extrusion, Revolution (quarter and whole turn), " +
                "Tapered Revolution solved in mm with closed Breps of the expected volumes (also tapering between rounded rectangles), Brep only when connected, refused values, previews of the Brep (also stretched, and of a wall with a round opening), an uncapped Extrusion, internalised solids reopened.");
        }

        private static void Expect(IGH_Component component, string text)
        {
            var errors = component.RuntimeMessages(GH_RuntimeMessageLevel.Error);
            if (!errors.Any(m => m.Contains(text)) || errors.Any(m => m.Contains("(Parameter")) || Canvas.Output(component, "Solid").VolatileData.AllData(true).Any())
                throw new InvalidOperationException($"Solids: {component.Name} must refuse with an error about '{text}'; it gave: {string.Join(" ", errors)}");
        }

        private static double Distance(double[] a, double[] b) => Math.Sqrt(a.Zip(b, (x, y) => (x - y) * (x - y)).Sum());

        private static SweptAreaSolid Single(IGH_Component component)
        {
            var data = component.Params.Output[0].VolatileData.AllData(true).ToList();
            if (data.Count != 1) throw new InvalidOperationException($"Solids: {component.Name} gave {data.Count} values: " +
                string.Join(" ", component.RuntimeMessages(GH_RuntimeMessageLevel.Error)));
            return (SweptAreaSolid)data[0].ScriptVariable();
        }
    }
}
