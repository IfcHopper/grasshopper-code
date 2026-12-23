using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Breps with exact surfaces (1.2 step 5): checks, transforms, writing as IfcAdvancedBrep or IfcShellBasedSurfaceModel, reading back,
    /// voids as differences, IFC2X3 faceting and in-place edits.
    /// </summary>
    /// <remarks>
    /// Core alone cannot facet Breps: these tests set <see cref="BrepGeometry.Mesher"/> to <see cref="PlanarMesh"/>, which facets planar faces
    /// by their corners, and put it back after each test. Only the classes of the <see cref="BrepMesherCollection"/> set it, and xUnit runs
    /// their tests one at a time.
    /// </remarks>
    [Collection(BrepMesherCollection.Name)]
    public class BrepGeometryTests : IDisposable
    {
        private readonly Func<BrepGeometry, MeshGeometry> _mesher = BrepGeometry.Mesher;

        public BrepGeometryTests() => BrepGeometry.Mesher = PlanarMesh;

        public void Dispose() => BrepGeometry.Mesher = _mesher;

        /// <summary>The mesh of a Brep of planar faces with straight edges: each face the polygon of its outer loop's vertices.</summary>
        internal static MeshGeometry PlanarMesh(BrepGeometry brep) =>
            new MeshGeometry(brep.Vertices, brep.Faces.Select(f => f.Loops[0].Select(o => o.Forward ? brep.Edges[o.Edge].Start : brep.Edges[o.Edge].End).ToArray()),
                brep.IsSolid);

        /// <summary>
        /// A Brep of the faces of a polygon mesh (counterclockwise from outside): a plane per face, a straight edge per pair of neighbouring
        /// vertices. Closed when the mesh is.
        /// </summary>
        internal static BrepGeometry FromMesh(MeshGeometry mesh, bool turned = false, Colour colour = null)
        {
            var vertices = mesh.Vertices.ToList();
            var edges = new List<BrepEdge>();
            var index = new Dictionary<(int, int), int>();
            var faces = new List<BrepFace>();
            foreach (var polygon in mesh.Faces.Select(f => turned ? f.Reverse().ToArray() : f))
            {
                var loop = new List<BrepOrientedEdge>();
                for (int i = 0; i < polygon.Length; i++)
                {
                    int a = polygon[i], b = polygon[(i + 1) % polygon.Length];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    if (!index.TryGetValue(key, out var e))
                    {
                        edges.Add(new BrepEdge(key.Item1, key.Item2, Line(vertices[key.Item1], vertices[key.Item2])));
                        index[key] = e = edges.Count - 1;
                    }
                    loop.Add(new BrepOrientedEdge(e, a == key.Item1));
                }
                double[] p = vertices[polygon[0]], q = vertices[polygon[1]], r = vertices[polygon[2]];
                var normal = Vector3.Normalize(Vector3.Cross(Vector3.Subtract(q, p), Vector3.Subtract(r, p)));
                var x = Vector3.Normalize(Vector3.Subtract(q, p));
                faces.Add(new BrepFace(new ElementarySurface(ElementarySurfaceKind.Plane, new Affine(p, x, Vector3.Cross(normal, x), normal)), new[] { loop }));
            }
            return new BrepGeometry(vertices, edges, faces, new[] { new BrepShell(Enumerable.Range(0, faces.Count), mesh.IsClosed) }, colour);
        }

        private static NurbsSegment Line(double[] a, double[] b) => new NurbsSegment(1, new[] { a, b }, new[] { 0.0, 0, 1, 1 });

        /// <summary>A box from <paramref name="min"/> to <paramref name="max"/>, its faces counterclockwise from outside.</summary>
        internal static MeshGeometry Box(double[] min, double[] max)
        {
            var v = new List<double[]>();
            for (int k = 0; k < 8; k++) v.Add(new[] { (k & 1) == 0 ? min[0] : max[0], (k & 2) == 0 ? min[1] : max[1], (k & 4) == 0 ? min[2] : max[2] });
            var faces = new[]
            {
                new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 }, new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },
            };
            return new MeshGeometry(v, faces, true);
        }

        private static BrepGeometry Cube() => FromMesh(Box(new[] { 10.0, 20, 0 }, new[] { 11.0, 21, 1 }), colour: new Colour(0, 0, 1));

        private static Element Element(params BodyItem[] body)
        {
            var element = new Element("E") { Placement = Placement.Translation(10, 20, 0) };
            foreach (var item in body) element.Body.Add(item);
            return element;
        }

        private static IIfcShapeRepresentation BodyOf(MemoryModel ifc) =>
            ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");

        private static string Write(IfcSchema schema, out IReadOnlyList<string> warnings, params BodyItem[] body)
        {
            var model = TestModel.WithElements(Element(body));
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            warnings = IfcBackend.Writer.Write(model, path, schema);
            return path;
        }

        [Fact]
        public void Checks_RefuseLoopsThatDoNotJoin_AndFacesOutsideShells()
        {
            var cube = Cube();
            var broken = new BrepFace(cube.Faces[0].Surface, new[] { new[] { new BrepOrientedEdge(0, true), new BrepOrientedEdge(0, true) } });
            Assert.Throws<ArgumentException>(() => new BrepGeometry(cube.Vertices, cube.Edges, new[] { broken }, new[] { new BrepShell(new[] { 0 }, false) }));
            Assert.Throws<ArgumentException>(() => new BrepGeometry(cube.Vertices, cube.Edges, cube.Faces, new[] { new BrepShell(new[] { 0, 1 }, false) }));
            Assert.Throws<ArgumentException>(() => new BrepGeometry(cube.Vertices, cube.Edges.Take(3), cube.Faces, cube.Shells));
            Assert.Throws<ArgumentException>(() => new ElementarySurface(ElementarySurfaceKind.Torus, Affine.Identity, 1, 2));
        }

        [Fact]
        public void Transforms_KeepTheBrep_AndAMirrorTurnsLoopsAndSplineFaces()
        {
            var cube = Cube();
            Assert.True(cube.IsSolid);
            Assert.Equal(1, cube.ToMesh().SignedVolume(), 9);

            var mirror = new Affine(new[] { 0.0, 0, 0 }, new[] { -1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });
            var mirrored = Assert.IsType<BrepGeometry>(cube.Transform(mirror));
            Assert.Same(cube, mirrored.Original);
            Assert.True(mirrored.FromOriginal.IsMirrored);
            // Planes keep their sense (their normal follows the moved points); loops run backwards, so faces still point outwards.
            Assert.Equal(cube.Faces[0].Loops[0].Reverse().Select(o => (o.Edge, !o.Forward)), mirrored.Faces[0].Loops[0].Select(o => (o.Edge, o.Forward)));
            Assert.Equal(1, PlanarMesh(mirrored).SignedVolume(), 9);
            Assert.Equal(1, mirrored.ToMesh().SignedVolume(), 9);

            var spline = new NurbsSurface(1, 1, new[] { new[] { new[] { 0.0, 0, 0 }, new[] { 0.0, 1, 0 } }, new[] { new[] { 1.0, 0, 0 }, new[] { 1.0, 1, 0 } } },
                new[] { 0.0, 0, 1, 1 }, new[] { 0.0, 0, 1, 1 });
            var sheet = new BrepGeometry(cube.Vertices, cube.Edges, new[] { new BrepFace(spline, cube.Faces[0].Loops) }, new[] { new BrepShell(new[] { 0 }, false) });
            Assert.False(Assert.IsType<BrepGeometry>(sheet.Transform(mirror)).Faces[0].SameSense);

            // A similarity scales cylinders; other transforms facet them.
            var cylinder = new BrepGeometry(cube.Vertices, cube.Edges,
                new[] { new BrepFace(new ElementarySurface(ElementarySurfaceKind.Cylinder, Affine.Identity, 2), cube.Faces[0].Loops) }, new[] { new BrepShell(new[] { 0 }, false) });
            var twice = Assert.IsType<BrepGeometry>(cylinder.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 0, 2.0, 0 }, new[] { -2.0, 0, 0 }, new[] { 0, 0, 2.0 })));
            Assert.Equal(4, ((ElementarySurface)twice.Faces[0].Surface).Radius, 12);
            Assert.IsType<MeshGeometry>(cylinder.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 })));
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        public void Solids_AreAdvancedBreps_AndReadBack(IfcSchema schema)
        {
            var path = Write(schema, out var warnings, Cube());
            Assert.Empty(warnings);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("AdvancedBrep", body.RepresentationType.ToString());
                var brep = Assert.IsAssignableFrom<IIfcAdvancedBrep>(Assert.Single(body.Items));
                Assert.Equal(6, brep.Outer.CfsFaces.Count());
                Assert.All(brep.Outer.CfsFaces, f => Assert.IsAssignableFrom<IIfcPlane>(Assert.IsAssignableFrom<IIfcAdvancedFace>(f).FaceSurface));
                Assert.Equal(12, ifc.Instances.OfType<IIfcEdgeCurve>().Count());
                Assert.Equal(12, ifc.Instances.OfType<IIfcPolyline>().Count());
            }

            var read = Assert.IsType<BrepGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(new Colour(0, 0, 1), read.Colour);
            Assert.True(read.IsSolid);
            Assert.Equal(6, read.Faces.Count);
            Assert.Equal(1, read.ToMesh().SignedVolume(), 9);
            // The same corners, numbered in the order the reader meets them.
            string Corners(BrepGeometry b) => string.Join(" ", b.Vertices.Select(v => string.Join(",", v.Select(c => Math.Round(c, 9)))).OrderBy(s => s, StringComparer.Ordinal));
            Assert.Equal(Corners(Cube()), Corners(read));
        }

        [Fact]
        public void OpenBreps_AreSurfaceModels_ButBesideSolidsSurfaceOrSolidModels()
        {
            var open = FromMesh(new MeshGeometry(new[] { new[] { 10.0, 20, 0 }, new[] { 11.0, 20, 0 }, new[] { 11.0, 21, 0 }, new[] { 10.0, 21, 0 } }, new[] { new[] { 0, 1, 2, 3 } }));
            var path = Write(IfcSchema.Ifc4x3, out var warnings, open);
            Assert.Empty(warnings);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("SurfaceModel", body.RepresentationType.ToString());
                var model = Assert.IsAssignableFrom<IIfcShellBasedSurfaceModel>(Assert.Single(body.Items));
                Assert.IsAssignableFrom<IIfcOpenShell>(Assert.Single(model.SbsmBoundary));
            }
            var read = Assert.IsType<BrepGeometry>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.False(read.IsSolid);

            path = Write(IfcSchema.Ifc4x3, out warnings, open, Cube());
            using (var ifc = MemoryModel.OpenRead(path)) Assert.Equal("SurfaceOrSolidModel", BodyOf(ifc).RepresentationType.ToString());
            path = Write(IfcSchema.Ifc4x3, out warnings, Cube(), new ExtrudedAreaSolid(new RectangleProfile(1, 1), Affine.Identity, new[] { 0, 0, 1.0 }, 1));
            using (var ifc = MemoryModel.OpenRead(path)) Assert.Equal("SolidModel", BodyOf(ifc).RepresentationType.ToString());
        }

        [Fact]
        public void Voids_AreSubtracted_AndReadBackAsCutBodies()
        {
            var outer = FromMesh(Box(new[] { 10.0, 20, 0 }, new[] { 12.0, 22, 2 }));
            var inner = FromMesh(Box(new[] { 10.5, 20.5, 0.5 }, new[] { 11.5, 21.5, 1.5 }), turned: true);
            // One Brep, its second shell a void pointing into the hole.
            var faces = outer.Faces.Concat(inner.Faces.Select(f => new BrepFace(f.Surface, f.Loops.Select(l => l.Select(o => new BrepOrientedEdge(o.Edge + outer.Edges.Count, o.Forward))), f.SameSense)));
            var edges = outer.Edges.Concat(inner.Edges.Select(e => new BrepEdge(e.Start + 8, e.End + 8, e.Curve)));
            var hollow = new BrepGeometry(outer.Vertices.Concat(inner.Vertices), edges, faces,
                new[] { new BrepShell(Enumerable.Range(0, 6), true), new BrepShell(Enumerable.Range(6, 6), true) });
            Assert.Equal(7, hollow.ToMesh().SignedVolume(), 9);

            var path = Write(IfcSchema.Ifc4x3, out var warnings, hollow);
            Assert.Empty(warnings);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var body = BodyOf(ifc);
                Assert.Equal("CSG", body.RepresentationType.ToString());
                var difference = Assert.IsAssignableFrom<IIfcBooleanResult>(Assert.Single(body.Items));
                Assert.IsAssignableFrom<IIfcAdvancedBrep>(difference.FirstOperand);
                Assert.IsAssignableFrom<IIfcAdvancedBrep>(difference.SecondOperand);
                Assert.Empty(ifc.Instances.OfType<IIfcAdvancedBrepWithVoids>());
            }
            var cut = Assert.IsType<CutBody>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            Assert.Equal(8, Assert.IsType<BrepGeometry>(cut.Body).ToMesh().SignedVolume(), 9);
            // The void is written turned outwards: a solid of its own to subtract.
            Assert.Equal(1, Assert.IsType<BrepGeometry>(Assert.Single(cut.Cuts)).ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void Ifc2x3_FacetsBreps_WithAWarning()
        {
            var path = Write(IfcSchema.Ifc2x3, out var warnings, Cube());
            Assert.Contains(warnings, w => w.Contains("faceted in IFC2X3"));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Equal("Brep", BodyOf(ifc).RepresentationType.ToString());
                Assert.IsAssignableFrom<IIfcFacetedBrep>(Assert.Single(BodyOf(ifc).Items));
            }
        }

        [Fact]
        public void WithoutAHost_BrepsAreSkippedOnRead_AndLeftOutWhenFaceted()
        {
            var path = Write(IfcSchema.Ifc4x3, out _, Cube());
            BrepGeometry.Mesher = null;
            var element = GeometryReadTests.ReadElement(path);
            Assert.Empty(element.Body);
            Assert.Contains(element.SkippedGeometry, s => s.StartsWith("IfcAdvancedBrep"));

            var old = Write(IfcSchema.Ifc2x3, out var warnings, Cube());
            Assert.Contains(warnings, w => w.Contains("cannot be faceted"));
            Assert.Throws<InvalidOperationException>(() => Cube().ToMesh());
        }

        [Fact]
        public void InPlace_AnUnchangedBrepKeepsItsEntity()
        {
            var source = Write(IfcSchema.Ifc4x3, out _, Cube(), GeometryTests.Cube(30));
            int label;
            using (var ifc = MemoryModel.OpenRead(source))
                label = ifc.Instances.OfType<IIfcAdvancedBrep>().Single().EntityLabel;

            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.IsType<BrepGeometry>(read.Body[0]);
            read.Body[1] = read.Body[1].WithColour(new Colour(0, 1, 0));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
                Assert.Equal(label, ifc.Instances.OfType<IIfcAdvancedBrep>().Single().EntityLabel);

            // Moving the Brep relative to the element writes it again.
            model = IfcBackend.Reader.Read(edited);
            read = TestModel.FirstStorey(model).Elements[0];
            read.Body[0] = read.Body[0].Transform(new Affine(new[] { 0.0, 0, 1 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }));
            var moved = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, moved));
            var back = Assert.IsType<BrepGeometry>(GeometryReadTests.ReadElement(moved).Body[0]);
            Assert.Equal(1, back.Vertices.Min(v => v[2]), 9);
        }

        [Fact]
        public void InPlace_ReplacedAndDeletedItemsLeaveNothingBehind()
        {
            var extrusion = new ExtrudedAreaSolid(new RectangleProfile(1, 2), new Affine(new[] { 10.0, 25, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }), new[] { 0.0, 0, 1 }, 3);
            var cut = new CutBody(new ExtrudedAreaSolid(new RectangleProfile(2, 2), new Affine(new[] { 20.0, 25, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }), new[] { 0.0, 0, 1 }, 2),
                new[] { new CsgSphere(new Affine(new[] { 20.0, 25, 2 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }), 0.5) });
            var source = Write(IfcSchema.Ifc4x3, out _, Cube(), extrusion, cut);

            // A changed colour writes the items again: the old topology, profiles, operands and positions go with them.
            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            read.Body[0] = read.Body[0].WithColour(new Colour(0, 1, 0));
            read.Body[1] = read.Body[1].WithColour(new Colour(1, 0, 0));
            read.Body[2] = read.Body[2].WithColour(new Colour(0, 0, 1));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));
            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Single(ifc.Instances.OfType<IIfcAdvancedBrep>());
                Assert.Equal(6, ifc.Instances.OfType<IIfcAdvancedFace>().Count());
                Assert.Equal(12, ifc.Instances.OfType<IIfcEdgeCurve>().Count());
                Assert.Equal(2, ifc.Instances.OfType<IIfcRectangleProfileDef>().Count());
                Assert.Single(ifc.Instances.OfType<IIfcBooleanResult>());
                Assert.Single(ifc.Instances.OfType<IIfcSphere>());
                Assert.Empty(Unreferenced(ifc));
            }

            // Deleting the element takes all of its geometry.
            model = IfcBackend.Reader.Read(edited);
            TestModel.FirstStorey(model).Elements.RemoveAt(0);
            var deleted = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, deleted);
            using (var ifc = MemoryModel.OpenRead(deleted))
            {
                Assert.Empty(ifc.Instances.OfType<IIfcTopologicalRepresentationItem>());
                Assert.Empty(ifc.Instances.OfType<IIfcProfileDef>());
                Assert.Empty(ifc.Instances.OfType<IIfcBooleanResult>());
                Assert.Empty(ifc.Instances.OfType<IIfcCsgPrimitive3D>());
                Assert.Empty(Unreferenced(ifc));
            }
        }

        /// <summary>Geometry, topology and profiles that no other entity of the file refers to.</summary>
        internal static List<string> Unreferenced(MemoryModel ifc)
        {
            var referenced = new HashSet<int>();
            void Visit(object value)
            {
                if (value is Xbim.Common.IPersistEntity entity) referenced.Add(entity.EntityLabel);
                else if (value is System.Collections.IEnumerable list && !(value is string)) foreach (var item in list) Visit(item);
            }
            foreach (var entity in ifc.Instances)
                foreach (var attribute in entity.ExpressType.Properties.Values.Where(p => p.EntityAttribute.State != EntityAttributeState.DerivedOverride)) Visit(attribute.PropertyInfo.GetValue(entity));
            return ifc.Instances
                .Where(e => e is IIfcGeometricRepresentationItem || e is IIfcTopologicalRepresentationItem || e is IIfcProfileDef)
                .Where(e => !referenced.Contains(e.EntityLabel)).Select(e => $"#{e.EntityLabel} {e.ExpressType.Name}").ToList();
        }
    }
}
