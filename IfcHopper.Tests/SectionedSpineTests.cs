using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.GeometricModelResource;
using Xbim.Ifc4.GeometryResource;
using Xbim.Ifc4.ProfileResource;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// IfcSectionedSpine (step 11b): read as a closed Brep, each spine segment swept from the section at its start to the one at its end, as
    /// xBIM's geometry engine builds it (IFC leaves the shape between sections undefined; IfcOpenShell 0.9 does not draw the entity).
    /// IfcHopper does not write it, so the files are an extrusion replaced by a spine.
    /// </summary>
    [Collection(BrepMesherCollection.Name)]
    public class SectionedSpineTests : IDisposable
    {
        private readonly Func<BrepGeometry, MeshGeometry> _mesher = BrepGeometry.Mesher;

        public SectionedSpineTests() => BrepGeometry.Mesher = BrepGeometryTests.PlanarMesh;

        public void Dispose() => BrepGeometry.Mesher = _mesher;

        /// <summary>A section: its rectangle's X and Y dimensions and its placement (origin, Z the normal, X the profile's X axis), in metres.</summary>
        private sealed class Section
        {
            public double Width, Height;
            public double[] Origin, Z, X;
        }

        /// <summary>A file whose element's body is an IfcSectionedSpine along a spine of straight segments through <paramref name="points"/>.</summary>
        private static string Spine(double[][] points, params Section[] sections)
        {
            var element = new Element("E");
            element.Body.Add(new ExtrudedAreaSolid(new RectangleProfile(1, 1), Affine.Identity, new[] { 0.0, 0, 1 }, 1));
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(TestModel.WithElements(element), path, IfcSchema.Ifc4));

            var edited = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var transaction = ifc.BeginTransaction("Spine"))
                {
                    IfcCartesianPoint Point(double[] p) => ifc.Instances.New<IfcCartesianPoint>(c => c.SetXYZ(p[0], p[1], p[2]));
                    IfcDirection Direction(double[] d) => ifc.Instances.New<IfcDirection>(c => c.SetXYZ(d[0], d[1], d[2]));
                    var spine = ifc.Instances.New<IfcCompositeCurve>(c =>
                    {
                        for (int i = 1; i < points.Length; i++)
                        {
                            var line = ifc.Instances.New<IfcPolyline>(l => l.Points.AddRange(new[] { Point(points[i - 1]), Point(points[i]) }));
                            c.Segments.Add(ifc.Instances.New<IfcCompositeCurveSegment>(s =>
                            {
                                s.Transition = Xbim.Ifc4.Interfaces.IfcTransitionCode.CONTINUOUS;
                                s.SameSense = true;
                                s.ParentCurve = line;
                            }));
                        }
                        c.SelfIntersect = false;
                    });
                    var item = ifc.Instances.New<IfcSectionedSpine>(s =>
                    {
                        s.SpineCurve = spine;
                        foreach (var section in sections)
                        {
                            s.CrossSections.Add(ifc.Instances.New<IfcRectangleProfileDef>(r =>
                            {
                                r.ProfileType = Xbim.Ifc4.Interfaces.IfcProfileTypeEnum.AREA;
                                r.XDim = section.Width;
                                r.YDim = section.Height;
                            }));
                            s.CrossSectionPositions.Add(ifc.Instances.New<IfcAxis2Placement3D>(a =>
                            {
                                a.Location = Point(section.Origin);
                                a.Axis = Direction(section.Z);
                                a.RefDirection = Direction(section.X);
                            }));
                        }
                    });
                    var extrusion = ifc.Instances.OfType<IfcExtrudedAreaSolid>().Single();
                    var representation = ifc.Instances.OfType<Xbim.Ifc4.RepresentationResource.IfcShapeRepresentation>().Single(r => r.Items.Contains(extrusion));
                    representation.Items.Remove(extrusion);
                    representation.Items.Add(item);
                    representation.RepresentationType = "SectionedSpine";
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(edited)) ifc.SaveAsStep21(stream);
            }
            return edited;
        }

        private static readonly double[] AlongX = { 1.0, 0, 0 }, AlongY = { 0, 1.0, 0 }, Up = { 0, 0, 1.0 };

        private static BrepGeometry Read(string path)
        {
            var element = GeometryReadTests.ReadElement(path);
            Assert.Empty(element.SkippedGeometry);
            var brep = Assert.IsType<BrepGeometry>(Assert.Single(element.Body));
            Assert.True(brep.IsSolid);
            return brep;
        }

        [Fact]
        public void ASpineOfOneSegment_SweepsFromItsFirstSectionToItsLast()
        {
            // 2 x 1 at x = 0 to 4 x 1 at x = 10, both facing along the spine: the widths blend linearly, 30 m³.
            var brep = Read(Spine(new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 0.0, 0, 0 }, Z = AlongX, X = AlongY },
                new Section { Width = 4, Height = 1, Origin = new[] { 10.0, 0, 0 }, Z = AlongX, X = AlongY }));
            Assert.Equal(6, brep.Faces.Count);
            var mesh = brep.ToMesh();
            Assert.True(mesh.IsClosed);
            Assert.Equal(30, mesh.SignedVolume(), 9);
            foreach (var corner in new[] { new[] { 0, 1, 0.5 }, new[] { 0, -1, -0.5 }, new[] { 10, 2, 0.5 }, new[] { 10, -2, -0.5 } })
                Assert.Contains(brep.Vertices, v => Vector3.Distance(v, corner) < 1e-9);
        }

        [Fact]
        public void SectionsFacingBackAlongTheSpine_GiveTheSameSolid()
        {
            var brep = Read(Spine(new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 0.0, 0, 0 }, Z = new[] { -1.0, 0, 0 }, X = AlongY },
                new Section { Width = 4, Height = 1, Origin = new[] { 10.0, 0, 0 }, Z = new[] { -1.0, 0, 0 }, X = AlongY }));
            Assert.Equal(30, brep.ToMesh().SignedVolume(), 9);
        }

        [Fact]
        public void ATurnBetweenSections_IsBlendedAlongTheSegment()
        {
            // The last section turned a quarter turn about the spine: every station keeps the corners 1.118 m from the spine, turned in
            // proportion to the length along.
            var brep = Read(Spine(new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 0.0, 0, 0 }, Z = AlongX, X = AlongY },
                new Section { Width = 2, Height = 1, Origin = new[] { 10.0, 0, 0 }, Z = AlongX, X = Up }));
            var along = brep.Edges.Where(e => Math.Abs(brep.Vertices[e.Start][0] - brep.Vertices[e.End][0]) > 9).ToList();
            Assert.Equal(4, along.Count);
            var points = along.SelectMany(e => e.Curve.ControlPoints).ToList();
            Assert.True(points.Count > 8, "The turn must add stations.");
            Assert.All(points, p => Assert.Equal(Math.Sqrt(1.25), Math.Sqrt(p[1] * p[1] + p[2] * p[2]), 9));
            foreach (var edge in along)
            {
                var start = edge.Curve.ControlPoints[0];
                var angle = Math.Atan2(start[2], start[1]);
                foreach (var p in edge.Curve.ControlPoints)
                {
                    var turned = Math.Atan2(p[2], p[1]) - angle;
                    if (turned < -Math.PI) turned += 2 * Math.PI;
                    Assert.Equal(Math.PI / 2 * p[0] / 10, turned, 9);
                }
            }
            // The volume (20 m³, a rigid twist) needs a host that meshes the faces through their stations: SampleBuilder --check-breps.
        }

        [Fact]
        public void ABentSpine_JoinsItsSegmentsAtTheSectionBetweenThem()
        {
            var s = Math.Sqrt(0.5);
            var brep = Read(Spine(new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 }, new[] { 10.0, 10, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 0.0, 0, 0 }, Z = AlongX, X = AlongY },
                new Section { Width = 2, Height = 1, Origin = new[] { 10.0, 0, 0 }, Z = new[] { s, s, 0 }, X = new[] { -s, s, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 10.0, 10, 0 }, Z = AlongY, X = new[] { -1.0, 0, 0 } }));
            // One loop of four strips along both segments, and two caps.
            Assert.Equal(6, brep.Faces.Count);
            var corner = new[] { 10 - s, s, 0.5 };
            Assert.Contains(brep.Edges.SelectMany(e => e.Curve.ControlPoints), p => Vector3.Distance(p, corner) < 1e-9);
            var mesh = brep.ToMesh();
            Assert.True(mesh.IsClosed);
            Assert.True(mesh.SignedVolume() > 0);
        }

        [Fact]
        public void SectionsThatDoNotMatchTheSpine_AreSkipped()
        {
            var element = GeometryReadTests.ReadElement(Spine(new[] { new[] { 0.0, 0, 0 }, new[] { 10.0, 0, 0 }, new[] { 20.0, 0, 0 } },
                new Section { Width = 2, Height = 1, Origin = new[] { 0.0, 0, 0 }, Z = AlongX, X = AlongY },
                new Section { Width = 2, Height = 1, Origin = new[] { 20.0, 0, 0 }, Z = AlongX, X = AlongY }));
            Assert.Empty(element.Body);
            Assert.Equal(new[] { "IfcSectionedSpine (a spine whose segments do not run from one cross section to the next)" }, element.SkippedGeometry);
        }
    }
}
