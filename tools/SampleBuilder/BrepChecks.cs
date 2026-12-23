using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

namespace SampleBuilder
{
    /// <summary>
    /// Rhino Breps through the 1.2 Object in a millimetre document (step 5): kept as Breps, written as IfcAdvancedBrep (voids subtracted by an IfcBooleanResult) or as
    /// IfcShellBasedSurfaceModels when open, read back and rebuilt as Breps of the same volume or area and position, mirrored copies included;
    /// faceted with a warning in IFC2X3.
    /// </summary>
    internal static class BrepChecks
    {
        private sealed class Case
        {
            public string Name;
            public Brep Brep;
            public bool Solid;
        }

        public static void Run(Assembly plugin)
        {
            var rhinoDoc = Builder.RhinoDocument();
            rhinoDoc.ModelUnitSystem = UnitSystem.Millimeters;
            var units = plugin.GetType("IfcHopper.DocumentUnits", throwOnError: true).GetMethod("ForRhino", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { rhinoDoc });
            var toGoo = plugin.GetType("IfcHopper.Components.ComponentGeometry", throwOnError: true).GetMethod("ToGoo", BindingFlags.Public | BindingFlags.Static);
            IGH_Goo Goo(BodyItem item) => (IGH_Goo)toGoo.Invoke(null, new[] { item, units });

            var cases = Cases();
            var canvas = new Canvas();
            var elements = new List<Element>();
            using (canvas.Document)
            {
                var objects = cases.Select((c, i) =>
                {
                    var o = (IGH_Component)canvas.Ifc("Object", 0, i * 200);
                    Canvas.Set(o, "Name", c.Name);
                    Canvas.Set(o, "Geometry", new GH_Brep(c.Brep));
                    return o;
                }).ToList();
                var deconstructs = objects.Select((o, i) =>
                {
                    var d = (IGH_Component)canvas.Ifc("Deconstruct Object", 400, i * 200);
                    canvas.Wire(o, d, "Object");
                    return d;
                }).ToList();
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);

                for (int i = 0; i < cases.Count; i++)
                {
                    foreach (var c in new[] { objects[i], deconstructs[i] })
                    {
                        var messages = c.RuntimeMessages(GH_RuntimeMessageLevel.Error).Concat(c.RuntimeMessages(GH_RuntimeMessageLevel.Warning)).ToList();
                        if (messages.Count > 0) throw new InvalidOperationException($"Breps: {cases[i].Name}: {c.Name}: {string.Join(" ", messages)}");
                    }
                    var element = (Element)objects[i].Params.Output[0].VolatileData.AllData(true).Single().ScriptVariable();
                    var item = element.Body.SingleOrDefault() as BrepGeometry
                        ?? throw new InvalidOperationException($"Breps: {cases[i].Name}: Object kept {string.Join(", ", element.Body.Select(b => b.GetType().Name))}, not one Brep.");
                    if (item.IsSolid != cases[i].Solid) throw new InvalidOperationException($"Breps: {cases[i].Name}: solid {item.IsSolid}, expected {cases[i].Solid}.");
                    var output = Canvas.Output(deconstructs[i], "Geometry").VolatileData.AllData(true).SingleOrDefault() as GH_Brep;
                    Same(cases[i], output?.Value, "Deconstruct Object");
                    // The same faces, edges and vertices as a new item have no Rhino Brep to start from: Rhino rebuilds it, as for files.
                    var fresh = new BrepGeometry(item.Vertices, item.Edges, item.Faces, item.Shells);
                    var rebuilt = (Goo(fresh) as GH_Brep)?.Value;
                    if (rebuilt == null)
                    {
                        var reason = plugin.GetType("IfcHopper.DocumentBreps", throwOnError: true).GetField("LastFailure", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        throw new InvalidOperationException($"Breps: {cases[i].Name}: Rhino could not rebuild the Brep: {reason}");
                    }
                    Same(cases[i], rebuilt, "the rebuilt Brep");
                    elements.Add(element);
                }
            }

            // Mirrored copies of the solid with a void and of the sphere: Core reverses their loops and the sense of their B-spline faces.
            var mirror = new Affine(new[] { 0.0, 0, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });
            foreach (var name in new[] { "Hollow box", "Sphere" })
            {
                var source = elements.Single(e => e.Name == name);
                var copy = new Element(name + " mirrored", "IfcBuildingElementProxy");
                copy.ReplaceBody(source.Body.Select(b => b.Transform(mirror)));
                elements.Add(copy);
                var original = cases.Single(c => c.Name == name);
                var mirrored = original.Brep.DuplicateBrep();
                mirrored.Transform(Transform.Mirror(Plane.WorldYZ));
                // Rhino keeps face orientations through a mirror, so a mirrored solid points inwards until flipped.
                mirrored.Flip();
                cases.Add(new Case { Name = copy.Name, Brep = mirrored, Solid = original.Solid });
                Same(cases[cases.Count - 1], (Goo(copy.Body.Single()) as GH_Brep)?.Value, "a mirrored copy");
            }

            var model = IfcHopperModel.CreateDefault();
            var storey = ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0];
            foreach (var e in elements) storey.Elements.Add(e);
            var folder = Path.Combine(Path.GetTempPath(), "IfcHopper.BrepChecks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var path = Path.Combine(folder, "breps.ifc");
                var warnings = IfcBackend.Writer.Write(model, path);
                if (warnings.Count > 0) throw new InvalidOperationException($"Breps: writing warned: {string.Join(" ", warnings)}");
                var ifc4 = Path.Combine(folder, "breps-ifc4.ifc");
                var ifc4Warnings = IfcBackend.Writer.Write(model, ifc4, IfcSchema.Ifc4);
                if (ifc4Warnings.Count > 0 || !File.ReadAllText(ifc4).Contains("IFCADVANCEDBREP("))
                    throw new InvalidOperationException($"Breps: IFC4 must keep advanced Breps without warnings; warnings: {string.Join(" ", ifc4Warnings)}");
                // For checks in other software (IfcOpenShell, viewers): set IFCHOPPER_BREP_OUTPUT to a folder to keep the files.
                var keep = Environment.GetEnvironmentVariable("IFCHOPPER_BREP_OUTPUT");
                if (!string.IsNullOrEmpty(keep))
                {
                    Directory.CreateDirectory(keep);
                    File.Copy(path, Path.Combine(keep, "breps-ifc4x3.ifc"), true);
                    File.Copy(ifc4, Path.Combine(keep, "breps-ifc4.ifc"), true);
                }
                var text = File.ReadAllText(path);
                foreach (var expected in new[] { "IFCADVANCEDBREP(", "IFCBOOLEANRESULT(.DIFFERENCE.", "IFCSHELLBASEDSURFACEMODEL(", "IFCOPENSHELL(", "IFCADVANCEDFACE(",
                    "BSPLINESURFACEWITHKNOTS(", "IFCPLANE(", "'AdvancedBrep'", "'SurfaceModel'" })
                    if (!text.Contains(expected)) throw new InvalidOperationException($"Breps: the IFC4X3 file has no {expected}.");

                var read = IfcBackend.Reader.Read(path);
                var readElements = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.ToList();
                foreach (var c in cases)
                {
                    var element = readElements.Single(e => e.Name == c.Name);
                    if (element.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Breps: {c.Name}: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
                    // A solid with a void is written as the outer Brep minus the void, so it reads back as a cut body of two Breps.
                    var item = element.Body.SingleOrDefault();
                    var hollow = c.Name.StartsWith("Hollow box");
                    if (!(hollow ? item is CutBody cut && cut.Body is BrepGeometry && cut.Cuts.Single() is BrepGeometry : item is BrepGeometry))
                        throw new InvalidOperationException($"Breps: {c.Name}: read back as {string.Join(", ", element.Body.Select(b => b.GetType().Name))}, not one {(hollow ? "cut body of Breps" : "Brep")}.");
                    Brep readBrep = null;
                    var goo = Goo(item);
                    if (!(goo is GH_Brep ghBrep ? (readBrep = ghBrep.Value) != null : goo.CastTo(out readBrep))) readBrep = null;
                    if (readBrep == null && item is CutBody parts)
                    {
                        string Describe(BodyItem part) => (Goo(part) as GH_Brep)?.Value is Brep b ? $"{b.GetVolume() * 1e-9} m³ {b.SolidOrientation} valid {b.IsValid}" : "no Brep";
                        throw new InvalidOperationException($"Breps: {c.Name}: the cut body read back has no Brep; body {Describe(parts.Body)}, cut {Describe(parts.Cuts[0])}.");
                    }
                    Same(c, readBrep, "the Brep read back");
                    // The faceted mesh of a solid is closed and encloses about the same volume (chords cut the curved faces a little).
                    var mesh = item.ToMesh();
                    if (c.Solid && (!mesh.IsClosed || Math.Abs(mesh.SignedVolume() / Volume(c.Brep) - 1) > 0.02))
                        throw new InvalidOperationException($"Breps: {c.Name}: the mesh read back is {(mesh.IsClosed ? "closed" : "open")} with {mesh.SignedVolume()} m³, expected {Volume(c.Brep)} m³.");
                }

                CheckSweptSurfaces(path, Path.Combine(folder, "breps-swept.ifc"), cases.Single(c => c.Name == "Cylinder"), Goo);
                CheckSectionedSurface(folder, Goo);
                CheckSectionAxes(folder, Goo);
                CheckSectionedSpines(folder, Goo);

                // IFC2X3 has no advanced Breps: they are faceted, with a warning.
                var old = Path.Combine(folder, "breps-2x3.ifc");
                var oldWarnings = IfcBackend.Writer.Write(model, old, IfcSchema.Ifc2x3);
                if (!oldWarnings.Any(w => w.Contains("faceted in IFC2X3")) || File.ReadAllText(old).Contains("IFCADVANCEDBREP"))
                    throw new InvalidOperationException($"Breps: IFC2X3 must facet Breps with a warning; warnings: {string.Join(" ", oldWarnings)}");
            }
            finally
            {
                Directory.Delete(folder, true);
            }
            Console.WriteLine($"Brep checks passed: {cases.Count} Breps (a box far from the origin, a sphere, a capped cylinder, a box with a void (written as a difference), a curved open " +
                "surface, a plane with a hole, two mirrored copies) are kept by Object, given back by Deconstruct Object, written as advanced Breps or " +
                "surface models, read back with the same volume or area, and faceted with a warning in IFC2X3.");
        }

        /// <summary>
        /// The cylinder written again with swept surfaces: its side as an IfcSurfaceOfRevolution of a line about its axis, its caps as
        /// IfcSurfaceOfLinearExtrusion of a line in their planes. Read back, the faces are B-spline surfaces that Rhino rebuilds into the
        /// same solid.
        /// </summary>
        private static void CheckSweptSurfaces(string source, string target, Case cylinder, Func<BodyItem, IGH_Goo> goo)
        {
            // The file is in metres, as the writer's default project units.
            const double L = 10;
            using (var ifc = Xbim.IO.Memory.MemoryModel.OpenRead(source))
            {
                using (var transaction = ifc.BeginTransaction("Swept surfaces"))
                {
                    var product = ifc.Instances.OfType<Xbim.Ifc4.Interfaces.IIfcProduct>().Single(p => p.Name == "Cylinder");
                    var faces = product.Representation.Representations.SelectMany(r => r.Items).OfType<Xbim.Ifc4.Interfaces.IIfcAdvancedBrep>().Single()
                        .Outer.CfsFaces.OfType<Xbim.Ifc4x3.TopologyResource.IfcAdvancedFace>().ToList();
                    Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint Point(params double[] c) =>
                        ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint>(p => p.Coordinates.AddRange(c.Select(v => new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(v))));
                    Xbim.Ifc4x3.GeometryResource.IfcDirection Direction(params double[] c) =>
                        ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcDirection>(d => d.DirectionRatios.AddRange(c.Select(v => new Xbim.Ifc4x3.MeasureResource.IfcReal(v))));
                    Xbim.Ifc4x3.ProfileResource.IfcArbitraryOpenProfileDef Line(double[] a, double[] b) =>
                        ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcArbitraryOpenProfileDef>(p =>
                        {
                            p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.CURVE;
                            p.Curve = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcPolyline>(l => l.Points.AddRange(new[] { Point(a), Point(b) }));
                        });
                    int planes = 0, sides = 0;
                    foreach (var face in faces)
                    {
                        if (face.FaceSurface is Xbim.Ifc4x3.GeometryResource.IfcPlane plane)
                        {
                            // The plane's own XY: a line along X at Y = -L, extruded along Y over 2L, so U × V is the plane's normal.
                            face.FaceSurface = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcSurfaceOfLinearExtrusion>(s =>
                            {
                                s.SweptCurve = Line(new[] { -L, -L }, new[] { L, -L });
                                s.Position = plane.Position;
                                s.ExtrudedDirection = Direction(0, 1, 0);
                                s.Depth = 2 * L;
                            });
                            planes++;
                        }
                        else
                        {
                            // The side, about the axis through (8, 0) m: Position's Y along world Z, so the profile line x = 0.3 is vertical. The
                            // surface's U starts at its curve (ISO 10303-42), which lies on the face's seam edge at (8.3, 0), as an exporter puts it.
                            face.FaceSurface = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcSurfaceOfRevolution>(s =>
                            {
                                s.SweptCurve = Line(new[] { 0.3, -0.1 }, new[] { 0.3, 1.1 });
                                s.Position = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcAxis2Placement3D>(a =>
                                {
                                    a.Location = Point(8, 0, 0);
                                    a.Axis = Direction(0, -1, 0);
                                    a.RefDirection = Direction(1, 0, 0);
                                });
                                s.AxisPosition = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcAxis1Placement>(a =>
                                {
                                    a.Location = Point(0, 0, 0);
                                    a.Axis = Direction(0, 1, 0);
                                });
                            });
                            // Right-handed about the axis, then up the line: the normal points out.
                            face.SameSense = true;
                            sides++;
                        }
                    }
                    if (planes != 2 || sides != 1) throw new InvalidOperationException($"Breps: the cylinder has {planes} planes and {sides} other faces, expected 2 and 1.");
                    transaction.Commit();
                }
                using (var stream = File.Create(target)) ifc.SaveAsStep21(stream);
            }
            Keep(target);

            var read = IfcBackend.Reader.Read(target);
            var element = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Single(e => e.Name == "Cylinder");
            if (element.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Breps: swept surfaces: reading skipped {string.Join(", ", element.SkippedGeometry)}.");
            var brep = element.Body.SingleOrDefault() as BrepGeometry ?? throw new InvalidOperationException("Breps: swept surfaces: the cylinder did not read back as one Brep.");
            if (!brep.Faces.All(f => f.Surface is IfcHopper.Core.Model.NurbsSurface)) throw new InvalidOperationException("Breps: swept surfaces must read as B-spline surfaces.");
            var rebuilt = (goo(brep) as GH_Brep)?.Value;
            Same(cylinder, rebuilt, "the Brep with swept surfaces");
        }

        /// <summary>
        /// An IfcSectionedSurface (IFC 4.3): a sectioned solid written along a left-turning arc of radius 200 m rising at 2 %, then replaced by a
        /// surface of two open cross sections, 4 m wide to the right of the line from 120 to 190 m. Its sections lie across the line, horizontal,
        /// so it is a band of a helicoid: per radian, the integral of √(r² + (0.02 · 200)²) over r from 200 to 204 m. Read back, Rhino builds an
        /// open Brep of that area.
        /// </summary>
        private static void CheckSectionedSurface(string folder, Func<BodyItem, IGH_Goo> goo)
        {
            var alignment = new Alignment("Curved", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0), ("CIRCULARARC", 100, 200, 200) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 200.0, 0.02, 0.02) })) { GlobalId = GlobalIds.FromSeed("sectioned surface") };
            var element = new Element("Surface");
            element.Body.Add(new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(new RectangleProfile(2, 0.5), 120), new AlignmentCrossSection(new RectangleProfile(2, 0.5), 190) }));
            var model = IfcHopperModel.CreateDefault();
            ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Add(element);
            model.Project.Alignments.Add(alignment);
            var solidPath = Path.Combine(folder, "sectioned-solid.ifc");
            var warnings = IfcBackend.Writer.Write(model, solidPath, IfcSchema.Ifc4x3);
            if (warnings.Count > 0) throw new InvalidOperationException($"Breps: sectioned surface: writing the solid warned: {string.Join(" ", warnings)}");

            var path = Path.Combine(folder, "sectioned-surface.ifc");
            using (var ifc = Xbim.IO.Memory.MemoryModel.OpenRead(solidPath))
            {
                using (var transaction = ifc.BeginTransaction("Sectioned surface"))
                {
                    Xbim.Ifc4x3.ProfileResource.IfcOpenCrossProfileDef Cross() => ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcOpenCrossProfileDef>(p =>
                    {
                        p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.CURVE;
                        p.HorizontalWidths = true;
                        p.Widths.AddRange(new[] { 2.0, 2 }.Select(w => new Xbim.Ifc4x3.MeasureResource.IfcNonNegativeLengthMeasure(w)));
                        p.Slopes.AddRange(new[] { 0.0, 0 }.Select(s => new Xbim.Ifc4x3.MeasureResource.IfcPlaneAngleMeasure(s)));
                    });
                    var solid = ifc.Instances.OfType<Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal>().Single();
                    var surface = ifc.Instances.New<Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSurface>(s =>
                    {
                        s.Directrix = solid.Directrix;
                        s.CrossSectionPositions.AddRange(solid.CrossSectionPositions);
                        s.CrossSections.Add(Cross());
                        s.CrossSections.Add(Cross());
                    });
                    var representation = ifc.Instances.OfType<Xbim.Ifc4x3.RepresentationResource.IfcShapeRepresentation>().Single(r => r.Items.Contains(solid));
                    representation.Items.Remove(solid);
                    representation.Items.Add(surface);
                    representation.RepresentationType = "Surface3D";
                    foreach (var profile in solid.CrossSections.ToList()) ifc.Delete(profile);
                    ifc.Delete(solid);
                    transaction.Commit();
                }
                using (var stream = File.Create(path)) ifc.SaveAsStep21(stream);
            }
            Keep(path);

            var read = IfcBackend.Reader.Read(path);
            var readElement = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Single(e => e.Name == "Surface");
            if (readElement.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Breps: sectioned surface: reading skipped {string.Join(", ", readElement.SkippedGeometry)}.");
            var item = readElement.Body.SingleOrDefault() as BrepGeometry ?? throw new InvalidOperationException("Breps: the sectioned surface did not read back as one Brep.");
            var brep = (goo(item) as GH_Brep)?.Value ?? throw new InvalidOperationException("Breps: Rhino built no Brep of the sectioned surface.");
            if (brep.IsSolid || !brep.IsValid) throw new InvalidOperationException($"Breps: the sectioned surface must be a valid open Brep (solid {brep.IsSolid}, valid {brep.IsValid}).");

            // ∫ √(r² + c²) dr = (r √(r² + c²) + c² ln(r + √(r² + c²))) / 2, here in metres, the document's in millimetres.
            const double c = 4;
            double Primitive(double r) => (r * Math.Sqrt(r * r + c * c) + c * c * Math.Log(r + Math.Sqrt(r * r + c * c))) / 2;
            var expected = 70.0 / 200 * (Primitive(204) - Primitive(200));
            var area = AreaMassProperties.Compute(brep).Area * 1e-6;
            Console.WriteLine($"Breps: sectioned surface: {area:G8} m², exact {expected:G8} m².");
            if (Math.Abs(area / expected - 1) > 1e-4) throw new InvalidOperationException($"Breps: the sectioned surface has {area} m², expected {expected} m².");
            // Where IfcOpenShell 0.9 puts it, in metres (its area: 282.855 m²).
            var box = brep.GetBoundingBox(true);
            var min = new Point3d(119.96668, -2.98085, 12.4) * 1000;
            var max = new Point3d(188.73297, 19.91058, 13.8) * 1000;
            if (box.Min.DistanceTo(min) > 10 || box.Max.DistanceTo(max) > 10)
                throw new InvalidOperationException($"Breps: the sectioned surface spans {box.Min} – {box.Max} mm; IfcOpenShell puts it at {min} – {max}.");
        }

        /// <summary>The curved, rising alignment of the sectioned surface check.</summary>
        private static Alignment Curved() =>
            new Alignment("Curved", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0), ("CIRCULARARC", 100, 200, 200) }),
                VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 200.0, 0.02, 0.02) })) { GlobalId = GlobalIds.FromSeed("sectioned surface") };

        /// <summary>The Rhino Brep of an item's goo: a Brep, or a solid cast to one.</summary>
        private static Brep BrepOf(BodyItem item, Func<BodyItem, IGH_Goo> goo, string name)
        {
            var value = goo(item);
            if (value is GH_Brep plain && plain.Value != null) return plain.Value;
            Brep brep = null;
            if (value == null || !value.CastTo(out brep) || brep == null) throw new InvalidOperationException($"Breps: Rhino built no Brep of {name}.");
            return brep;
        }

        /// <summary>A valid closed Rhino Brep of the item, and its volume in m³ (the document is in millimetres).</summary>
        private static double SolidVolume(BodyItem item, Func<BodyItem, IGH_Goo> goo, string name)
        {
            var brep = BrepOf(item, goo, name);
            if (!brep.IsSolid || !brep.IsValid) throw new InvalidOperationException($"Breps: {name} must be a valid closed Brep (solid {brep.IsSolid}, valid {brep.IsValid}).");
            return VolumeMassProperties.Compute(brep).Volume * 1e-9;
        }

        /// <summary>
        /// Sections turned by the axes of their positions (step 11b), read as IfcOpenShell 0.9 draws them. Tilted half a radian about the
        /// tangent along the curve, the rectangle of 1 m² gives a solid of 70 m³ (its sections lie in vertical planes along 70 m of the plan);
        /// with Axis up and RefDirection along world X at both positions of the file, every section faces X, as IfcOpenShell draws it, and the
        /// solid holds 1 m² times its length in X.
        /// </summary>
        private static void CheckSectionAxes(string folder, Func<BodyItem, IGH_Goo> goo)
        {
            var alignment = Curved();
            var tilt = new[] { 0, Math.Sin(0.5), Math.Cos(0.5) };
            var tilted = new SectionedSolidHorizontal(alignment, new[] { 120.0, 190 }.Select(d => new AlignmentCrossSection(new RectangleProfile(2, 0.5), d, axis: tilt)));
            var volume = SolidVolume(tilted, goo, "the tilted sectioned solid");
            Console.WriteLine($"Breps: tilted sections: {volume:G8} m³, exact 70.");
            if (Math.Abs(volume / 70 - 1) > 1e-4) throw new InvalidOperationException($"Breps: the tilted sectioned solid has {volume} m³, expected 70.");

            var element = new Element("Fixed");
            element.Body.Add(new SectionedSolidHorizontal(alignment, new[] { new AlignmentCrossSection(new RectangleProfile(2, 0.5), 120), new AlignmentCrossSection(new RectangleProfile(2, 0.5), 190) }));
            var model = IfcHopperModel.CreateDefault();
            ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Add(element);
            model.Project.Alignments.Add(alignment);
            var solidPath = Path.Combine(folder, "sectioned-plain.ifc");
            var warnings = IfcBackend.Writer.Write(model, solidPath, IfcSchema.Ifc4x3);
            if (warnings.Count > 0) throw new InvalidOperationException($"Breps: section axes: writing the solid warned: {string.Join(" ", warnings)}");
            var path = Path.Combine(folder, "sectioned-axes.ifc");
            using (var ifc = Xbim.IO.Memory.MemoryModel.OpenRead(solidPath))
            {
                using (var transaction = ifc.BeginTransaction("Axes"))
                {
                    Xbim.Ifc4x3.GeometryResource.IfcDirection Direction(double x, double y, double z) =>
                        ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcDirection>(d => d.DirectionRatios.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcReal[] { x, y, z }));
                    foreach (var position in ifc.Instances.OfType<Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal>().Single().CrossSectionPositions)
                    {
                        position.Axis = Direction(0, 0, 1);
                        position.RefDirection = Direction(1, 0, 0);
                    }
                    transaction.Commit();
                }
                using (var stream = File.Create(path)) ifc.SaveAsStep21(stream);
            }
            Keep(path);
            var read = IfcBackend.Reader.Read(path);
            var item = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Single(e => e.Name == "Fixed").Body.SingleOrDefault() as SectionedSolidHorizontal
                ?? throw new InvalidOperationException("Breps: the sectioned solid with axes did not read back as one.");
            if (!item.HasAxes) throw new InvalidOperationException("Breps: the sectioned solid read back without its axes.");
            var brep = BrepOf(item, goo, "the sectioned solid with fixed axes");
            var fixedVolume = SolidVolume(item, goo, "the sectioned solid with fixed axes");
            var box = brep.GetBoundingBox(true);
            var length = (box.Max.X - box.Min.X) * 1e-3;
            Console.WriteLine($"Breps: fixed axes: {fixedVolume:G8} m³, exact {length:G8} m³, X from {box.Min.X * 1e-3:F4} to {box.Max.X * 1e-3:F4} m.");
            if (Math.Abs(fixedVolume / length - 1) > 1e-4) throw new InvalidOperationException($"Breps: the sectioned solid with fixed axes has {fixedVolume} m³, expected {length}.");
            // IfcOpenShell 0.9 puts the end sections at X 119.9667 and 186.9931 m.
            if (Math.Abs(box.Min.X - 119966.7) > 1 || Math.Abs(box.Max.X - 186993.1) > 1)
                throw new InvalidOperationException($"Breps: the sectioned solid with fixed axes spans X {box.Min.X} – {box.Max.X} mm; IfcOpenShell puts its ends at 119966.7 and 186993.1.");
        }

        /// <summary>
        /// IfcSectionedSpine (step 11b), swept as xBIM builds it: a rectangle 2 x 1 m widening to 4 x 1 m along 10 m (30 m³), the same
        /// rectangle turned a quarter turn about a straight spine of 10 m (a twisted bar of 20 m³), and a spine bent at a right angle, the corner
        /// section in the plane that halves it, not widened, and turned to it by the blend: 160/π·√½ m³.
        /// </summary>
        private static void CheckSectionedSpines(string folder, Func<BodyItem, IGH_Goo> goo)
        {
            var s = Math.Sqrt(0.5);
            double[] alongX = { 1, 0, 0 }, alongY = { 0, 1, 0 }, up = { 0, 0, 1 };
            // Turning sections are ruled between stations about 10° apart (the 5 mm chord tolerance at the corners), which cuts their corners:
            // the twist and the bend come out 0.5 % and 0.2 % small.
            var cases = new (string Name, double[][] Points, (double Width, double[] Origin, double[] Z, double[] X)[] Sections, double Volume, double Tolerance)[]
            {
                ("taper", new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } }, new[] { (2.0, new[] { 0.0, 0, 0 }, alongX, alongY), (4.0, new[] { 10.0, 0, 0 }, alongX, alongY) }, 30, 1e-6),
                ("twist", new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } }, new[] { (2.0, new[] { 0.0, 0, 0 }, alongX, alongY), (2.0, new[] { 10.0, 0, 0 }, alongX, up) }, 20, 1e-2),
                ("bend", new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 }, new[] { 10.0, 10, 0 } },
                    new[] { (2.0, new[] { 0.0, 0, 0 }, alongX, alongY), (2.0, new[] { 10.0, 0, 0 }, new[] { s, s, 0 }, new[] { -s, s, 0 }), (2.0, new[] { 10.0, 10, 0 }, alongY, new[] { -1.0, 0, 0 }) },
                    // Each leg turns its section by 45° about the vertical as it goes, so the leg is a prism 1 m high over the area the 2 m
                    // section sweeps: its centre moves 10 m along X while it turns, 80/π·√½ m² (its long edges bow outwards).
                    160 / Math.PI * s, 1e-2),
            };
            foreach (var (name, points, sections, expected, tolerance) in cases)
            {
                var element = new Element("Spine");
                element.Body.Add(new ExtrudedAreaSolid(new RectangleProfile(1, 1), Affine.Identity, new[] { 0.0, 0, 1 }, 1));
                var model = IfcHopperModel.CreateDefault();
                ((Building)model.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Add(element);
                var source = Path.Combine(folder, $"spine-{name}-source.ifc");
                var warnings = IfcBackend.Writer.Write(model, source, IfcSchema.Ifc4);
                if (warnings.Count > 0) throw new InvalidOperationException($"Breps: spine {name}: writing warned: {string.Join(" ", warnings)}");
                var path = Path.Combine(folder, $"spine-{name}.ifc");
                using (var ifc = Xbim.IO.Memory.MemoryModel.OpenRead(source))
                {
                    using (var transaction = ifc.BeginTransaction("Spine"))
                    {
                        Xbim.Ifc4.GeometryResource.IfcCartesianPoint Point(double[] p) => ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcCartesianPoint>(c => c.SetXYZ(p[0], p[1], p[2]));
                        Xbim.Ifc4.GeometryResource.IfcDirection Direction(double[] d) => ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcDirection>(c => c.SetXYZ(d[0], d[1], d[2]));
                        var spine = ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcCompositeCurve>(c =>
                        {
                            for (int i = 1; i < points.Length; i++)
                            {
                                var line = ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcPolyline>(l => l.Points.AddRange(new[] { Point(points[i - 1]), Point(points[i]) }));
                                c.Segments.Add(ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcCompositeCurveSegment>(g =>
                                {
                                    g.Transition = Xbim.Ifc4.Interfaces.IfcTransitionCode.CONTINUOUS;
                                    g.SameSense = true;
                                    g.ParentCurve = line;
                                }));
                            }
                            c.SelfIntersect = false;
                        });
                        var item = ifc.Instances.New<Xbim.Ifc4.GeometricModelResource.IfcSectionedSpine>(g =>
                        {
                            g.SpineCurve = spine;
                            foreach (var section in sections)
                            {
                                g.CrossSections.Add(ifc.Instances.New<Xbim.Ifc4.ProfileResource.IfcRectangleProfileDef>(r =>
                                {
                                    r.ProfileType = Xbim.Ifc4.Interfaces.IfcProfileTypeEnum.AREA;
                                    r.XDim = section.Width;
                                    r.YDim = 1;
                                }));
                                g.CrossSectionPositions.Add(ifc.Instances.New<Xbim.Ifc4.GeometryResource.IfcAxis2Placement3D>(a =>
                                {
                                    a.Location = Point(section.Origin);
                                    a.Axis = Direction(section.Z);
                                    a.RefDirection = Direction(section.X);
                                }));
                            }
                        });
                        var extrusion = ifc.Instances.OfType<Xbim.Ifc4.GeometricModelResource.IfcExtrudedAreaSolid>().Single();
                        var representation = ifc.Instances.OfType<Xbim.Ifc4.RepresentationResource.IfcShapeRepresentation>().Single(r => r.Items.Contains(extrusion));
                        representation.Items.Remove(extrusion);
                        representation.Items.Add(item);
                        representation.RepresentationType = "SectionedSpine";
                        transaction.Commit();
                    }
                    using (var stream = File.Create(path)) ifc.SaveAsStep21(stream);
                }
                Keep(path);
                var read = IfcBackend.Reader.Read(path);
                var readElement = ((Building)read.Project.Sites[0].Facilities[0]).Storeys[0].Elements.Single(e => e.Name == "Spine");
                if (readElement.SkippedGeometry.Count > 0) throw new InvalidOperationException($"Breps: spine {name}: reading skipped {string.Join(", ", readElement.SkippedGeometry)}.");
                var brep = readElement.Body.SingleOrDefault() as BrepGeometry ?? throw new InvalidOperationException($"Breps: spine {name} did not read back as one Brep.");
                var volume = SolidVolume(brep, goo, $"spine {name}");
                Console.WriteLine($"Breps: spine {name}: {volume:G8} m³, exact {expected:G8}.");
                if (Math.Abs(volume / expected - 1) > tolerance) throw new InvalidOperationException($"Breps: spine {name} has {volume} m³, expected {expected}.");
            }
        }

        /// <summary>Copies the file to the folder IFCHOPPER_BREP_OUTPUT names, when set, for checking with other tools (IfcOpenShell).</summary>
        private static void Keep(string path)
        {
            var keep = Environment.GetEnvironmentVariable("IFCHOPPER_BREP_OUTPUT");
            if (string.IsNullOrEmpty(keep)) return;
            Directory.CreateDirectory(keep);
            File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
        }

        private static List<Case> Cases()
        {
            var far = new Vector3d(600_000_000, 5_000_000_000, 0);
            var box = new BoundingBox(0, 0, 0, 2000, 1000, 500).ToBrep();
            box.Translate(far);

            var sphere = Brep.CreateFromSphere(new Sphere(new Point3d(5000, 0, 0), 500));
            var cylinder = Brep.CreateFromCylinder(new Cylinder(new Circle(new Plane(new Point3d(8000, 0, 0), Vector3d.ZAxis), 300), 1000), true, true);

            var hollow = new BoundingBox(10000, 0, 0, 12000, 2000, 2000).ToBrep();
            var hole = new BoundingBox(10500, 500, 500, 11500, 1500, 1500).ToBrep();
            hole.Flip();
            hollow.Append(hole);

            var curved = Brep.CreateFromLoft(new Curve[]
            {
                new LineCurve(new Point3d(14000, 0, 0), new Point3d(16000, 0, 0)),
                new Arc(new Point3d(14000, 1000, 0), new Point3d(15000, 1000, 600), new Point3d(16000, 1000, 0)).ToNurbsCurve(),
                new LineCurve(new Point3d(14000, 2000, 0), new Point3d(16000, 2000, 0)),
            }, Point3d.Unset, Point3d.Unset, LoftType.Normal, false)[0];

            var plate = Brep.CreatePlanarBreps(new Curve[]
            {
                new Rectangle3d(Plane.WorldXY, new Interval(18000, 20000), new Interval(0, 1000)).ToNurbsCurve(),
                new Circle(new Point3d(19000, 500, 0), 200).ToNurbsCurve(),
            }, 0.001)[0];

            return new List<Case>
            {
                new Case { Name = "Far box", Brep = box, Solid = true },
                new Case { Name = "Sphere", Brep = sphere, Solid = true },
                new Case { Name = "Cylinder", Brep = cylinder, Solid = true },
                new Case { Name = "Hollow box", Brep = hollow, Solid = true },
                new Case { Name = "Curved surface", Brep = curved, Solid = false },
                new Case { Name = "Plate with hole", Brep = plate, Solid = false },
            };
        }

        /// <summary>Volume of a closed Brep or area of an open one, in m³ or m².</summary>
        private static double Volume(Brep brep) => brep.IsSolid ? brep.GetVolume() * 1e-9 : brep.GetArea() * 1e-6;

        private static void Same(Case expected, Brep actual, string what)
        {
            if (actual == null || !actual.IsValid) throw new InvalidOperationException($"Breps: {expected.Name}: {what} is {(actual == null ? "missing" : "invalid")}.");
            if (actual.IsSolid != expected.Solid) throw new InvalidOperationException($"Breps: {expected.Name}: {what} is {(actual.IsSolid ? "closed" : "open")}.");
            double a = Volume(expected.Brep), b = Volume(actual);
            if (Math.Abs(b / a - 1) > 1e-6) throw new InvalidOperationException($"Breps: {expected.Name}: {what} measures {b}, expected {a}.");
            if (expected.Solid && actual.SolidOrientation != BrepSolidOrientation.Outward)
                throw new InvalidOperationException($"Breps: {expected.Name}: {what} points {actual.SolidOrientation}.");
            BoundingBox p = expected.Brep.GetBoundingBox(true), q = actual.GetBoundingBox(true);
            if (p.Min.DistanceTo(q.Min) > 0.01 || p.Max.DistanceTo(q.Max) > 0.01)
                throw new InvalidOperationException($"Breps: {expected.Name}: {what} spans {q.Min} to {q.Max}, expected {p.Min} to {p.Max}.");
        }
    }
}
