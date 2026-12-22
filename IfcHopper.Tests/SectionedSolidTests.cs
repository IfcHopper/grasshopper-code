using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProfileResource;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>
    /// File-level reads of IFC4X3 IfcSectionedSolidHorizontal bodies (#53). The files are authored here: a wall written by
    /// IfcHopper whose body item is replaced, through xBIM, by a sectioned solid along a directrix of curve segments.
    /// </summary>
    public class SectionedSolidTests
    {
        private const double LineLength = 10, ClothoidLength = 20, ClothoidConstant = 30;

        /// <summary>
        /// A 2 m wide, 1 m high rectangle swept along a 10 m line and then 20 m of a left-turning clothoid (A = 30 m). The end
        /// section must lie across the clothoid's end tangent, at the point given by the clothoid series (independent of the
        /// reader's numerical integration).
        /// </summary>
        [Fact]
        public void SectionedSolid_OnLineAndClothoid_FollowsTheDirectrix()
        {
            var wall = ReadWall(WriteSectionedSolid());

            Assert.Empty(wall.SkippedGeometry);
            var vertices = Assert.Single(wall.Geometry).Vertices;

            // Start section at station 0: across +X at the origin, profile X to the left (+Y), profile Y up.
            AssertHasVertex(vertices, 0, -1, 0);
            AssertHasVertex(vertices, 0, 1, 1);

            // End section at station 30: 20 m into the clothoid, which starts at (10, 0) heading +X.
            double l = ClothoidLength, a = ClothoidConstant;
            double x = LineLength + l - Math.Pow(l, 5) / (40 * Math.Pow(a, 4)) + Math.Pow(l, 9) / (3456 * Math.Pow(a, 8));
            double y = Math.Pow(l, 3) / (6 * a * a) - Math.Pow(l, 7) / (336 * Math.Pow(a, 6)) + Math.Pow(l, 11) / (42240 * Math.Pow(a, 10));
            double angle = l * l / (2 * a * a);
            double leftX = -Math.Sin(angle), leftY = Math.Cos(angle);
            AssertHasVertex(vertices, x + leftX, y + leftY, 1);
            AssertHasVertex(vertices, x - leftX, y - leftY, 0);

            // The directrix is level, so every vertex lies between the bottom and the top of the profile.
            Assert.All(vertices, v => Assert.InRange(v[2], -1e-9, 1 + 1e-9));
        }

        /// <summary>
        /// The same solid along a curve with cant: the section tilts around the line, up to 0.1 rad with the right side higher, and the line
        /// rises by 0.05 m over the clothoid, so the end section, which lies across the tangent in 3D, is also pitched back by that gradient.
        /// </summary>
        [Fact]
        public void SectionedSolid_OnCant_IsTilted()
        {
            var path = WriteSectionedSolid(cant: true);
            var wall = ReadWall(path);

            Assert.Empty(wall.SkippedGeometry);
            var vertices = Assert.Single(wall.Geometry).Vertices;
            AssertHasVertex(vertices, 0, -1, 0);

            // The gradient of the line with cant at the end, from the curve in the file.
            double gradient;
            using (var model = MemoryModel.OpenRead(path))
                gradient = new IfcHopper.Core.Backends.Xbim.XbimAlignments().Curve(model.Instances.OfType<IfcSectionedSolidHorizontal>().Single().Directrix)
                    .Gradient(LineLength + ClothoidLength);
            Assert.True(gradient > 0.001, $"The line with cant should rise at its end; its gradient is {gradient}.");
            var pitch = Math.Atan(gradient);

            double l = ClothoidLength, a = ClothoidConstant;
            double x = LineLength + l - Math.Pow(l, 5) / (40 * Math.Pow(a, 4)) + Math.Pow(l, 9) / (3456 * Math.Pow(a, 8));
            double y = Math.Pow(l, 3) / (6 * a * a) - Math.Pow(l, 7) / (336 * Math.Pow(a, 6)) + Math.Pow(l, 11) / (42240 * Math.Pow(a, 10));
            double angle = l * l / (2 * a * a), cos = Math.Cos(0.1), sin = Math.Sin(0.1);
            // Bottom right and top right corners: (-1, 0) and (-1, 1) in (left, up), turned towards the left; the pitch moves the up part
            // back along the horizontal tangent.
            foreach (var (left, up) in new[] { (-cos, sin), (-cos + sin, sin + cos) })
                AssertHasVertex(vertices, x - left * Math.Sin(angle) - up * Math.Sin(pitch) * Math.Cos(angle),
                    y + left * Math.Cos(angle) - up * Math.Sin(pitch) * Math.Sin(angle), 0.05 + up * Math.Cos(pitch));
        }

        /// <summary>A segment on an unsupported curve: the item is listed as skipped, not read wrongly or silently dropped.</summary>
        [Fact]
        public void SectionedSolid_OnUnsupportedCurve_IsListedAsSkipped()
        {
            var wall = ReadWall(WriteSectionedSolid(unsupported: true));

            Assert.Empty(wall.Geometry);
            Assert.Contains(wall.SkippedGeometry, s => s.Contains("IfcSectionedSolidHorizontal") && s.Contains("IfcEllipse"));
        }

        private static Element ReadWall(string path) =>
            TestModel.FirstStorey(IfcBackend.Reader.Read(path)).Elements.Single();

        private static void AssertHasVertex(IReadOnlyList<double[]> vertices, double x, double y, double z)
        {
            var nearest = vertices.Min(v => Math.Sqrt(Math.Pow(v[0] - x, 2) + Math.Pow(v[1] - y, 2) + Math.Pow(v[2] - z, 2)));
            Assert.True(nearest < 1e-3, $"No vertex within 1 mm of ({x:F4}, {y:F4}, {z:F4}); nearest is {nearest:F4} m away.");
        }

        /// <summary>
        /// Writes a metre IFC4X3 file with one wall at the world origin, then replaces its body item with a sectioned solid whose
        /// directrix is a line followed by a clothoid, or by an ellipse when <paramref name="unsupported"/> is set, optionally with cant.
        /// </summary>
        private static string WriteSectionedSolid(bool unsupported = false, bool cant = false)
        {
            var wall = new Element("Swept wall", "IfcWall") { Placement = Placement.World };
            wall.Geometry.Add(new MeshGeometry(new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 } }, new[] { new[] { 0, 1, 2 } }, false));
            var model = IfcHopperModel.CreateDefault();
            TestModel.FirstStorey(model).Elements.Add(wall);
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var txn = ifc.BeginTransaction("Sectioned solid"))
                {
                    var i = ifc.Instances;
                    IfcCartesianPoint Point(double x, double y) => i.New<IfcCartesianPoint>(p => p.Coordinates.AddRange(new IfcLengthMeasure[] { x, y }));
                    IfcDirection Direction(double x, double y) => i.New<IfcDirection>(d => d.DirectionRatios.AddRange(new IfcReal[] { x, y }));
                    IfcAxis2Placement2D Plane(double x, double y) => i.New<IfcAxis2Placement2D>(p => { p.Location = Point(x, y); p.RefDirection = Direction(1, 0); });

                    var line = i.New<IfcCurveSegment>(s =>
                    {
                        s.Transition = Xbim.Ifc4x3.GeometryResource.IfcTransitionCode.CONTINUOUS;
                        s.Placement = Plane(0, 0);
                        s.SegmentStart = new IfcLengthMeasure(0);
                        s.SegmentLength = new IfcLengthMeasure(LineLength);
                        s.ParentCurve = i.New<IfcLine>(c =>
                        {
                            c.Pnt = Point(0, 0);
                            c.Dir = i.New<IfcVector>(v => { v.Orientation = Direction(1, 0); v.Magnitude = 1; });
                        });
                    });
                    var second = i.New<IfcCurveSegment>(s =>
                    {
                        s.Transition = Xbim.Ifc4x3.GeometryResource.IfcTransitionCode.DISCONTINUOUS;
                        s.Placement = Plane(LineLength, 0);
                        s.SegmentStart = new IfcLengthMeasure(0);
                        s.SegmentLength = new IfcLengthMeasure(ClothoidLength);
                        s.ParentCurve = unsupported
                            ? (IfcCurve)i.New<IfcEllipse>(c => { c.Position = Plane(0, 0); c.SemiAxis1 = 50; c.SemiAxis2 = 40; })
                            : i.New<IfcClothoid>(c => { c.Position = Plane(0, 0); c.ClothoidConstant = ClothoidConstant; });
                    });
                    IfcBoundedCurve directrix = i.New<IfcCompositeCurve>(c => { c.Segments.Add(line); c.Segments.Add(second); c.SelfIntersect = false; });
                    if (cant)
                    {
                        IfcDirection Direction3(params double[] values) => i.New<IfcDirection>(d => d.DirectionRatios.AddRange(values.Select(v => new IfcReal(v))));
                        IfcAxis2Placement3D Cant(double distance, double height, double tilt) => i.New<IfcAxis2Placement3D>(p =>
                        {
                            p.Location = i.New<IfcCartesianPoint>(q => q.Coordinates.AddRange(new IfcLengthMeasure[] { distance, height, 0 }));
                            p.Axis = Direction3(0, Math.Sin(tilt), Math.Cos(tilt));
                            p.RefDirection = Direction3(1, 0, 0);
                        });
                        var baseCurve = directrix;
                        directrix = i.New<IfcSegmentedReferenceCurve>(c =>
                        {
                            c.BaseCurve = baseCurve;
                            c.SelfIntersect = false;
                            c.Segments.Add(i.New<IfcCurveSegment>(s =>
                            {
                                s.Placement = Cant(0, 0, 0);
                                s.SegmentStart = new IfcLengthMeasure(0);
                                s.SegmentLength = new IfcLengthMeasure(LineLength);
                                s.ParentCurve = line.ParentCurve;
                            }));
                            c.Segments.Add(i.New<IfcCurveSegment>(s =>
                            {
                                s.Placement = Cant(LineLength, 0, 0);
                                s.SegmentStart = new IfcLengthMeasure(0);
                                s.SegmentLength = new IfcLengthMeasure(ClothoidLength);
                                s.ParentCurve = second.ParentCurve;
                            }));
                            c.EndPoint = Cant(LineLength + ClothoidLength, 0.05, 0.1);
                        });
                    }

                    IfcAxis2PlacementLinear Station(double distance) => i.New<IfcAxis2PlacementLinear>(p =>
                        p.Location = i.New<IfcPointByDistanceExpression>(e => { e.DistanceAlong = new IfcLengthMeasure(distance); e.BasisCurve = directrix; }));
                    IfcArbitraryClosedProfileDef Rectangle() => i.New<IfcArbitraryClosedProfileDef>(p =>
                    {
                        p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                        p.OuterCurve = i.New<IfcPolyline>(pl => pl.Points.AddRange(new[] { Point(-1, 0), Point(1, 0), Point(1, 1), Point(-1, 1), Point(-1, 0) }));
                    });

                    var solid = i.New<IfcSectionedSolidHorizontal>(s =>
                    {
                        s.Directrix = directrix;
                        s.CrossSections.AddRange(new[] { Rectangle(), Rectangle() });
                        s.CrossSectionPositions.AddRange(new[] { Station(0), Station(LineLength + ClothoidLength) });
                    });

                    var body = i.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                    body.Items.Clear();
                    body.Items.Add(solid);
                    body.RepresentationType = "AdvancedSweptSolid";
                    txn.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }
    }
}
