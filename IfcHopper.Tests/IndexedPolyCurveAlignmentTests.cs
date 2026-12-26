using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.IO;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.RepresentationResource;
using Xbim.Ifc.Extensions;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Alignment curves given as IfcIndexedPolyCurve (IFC 4.3): lines and arcs, 2D and 3D.</summary>
    public class IndexedPolyCurveAlignmentTests
    {
        [Fact]
        public void PlanCurve_WithLinesAndArcs_PassesThroughItsPoints()
        {
            // Straight east, a counterclockwise quarter circle of radius 10 to the north, then a clockwise half circle back east.
            var points = new[] { new[] { 0.0, 0 }, new[] { 10.0, 0 }, new[] { 10 + 10 * Math.Sqrt(0.5), 10 - 10 * Math.Sqrt(0.5) }, new[] { 20.0, 10 },
                new[] { 25.0, 15 }, new[] { 30.0, 10 } };
            var curve = Read(points, (false, new[] { 1, 2 }), (true, new[] { 2, 3, 4 }), (true, new[] { 4, 5, 6 }));

            Assert.Equal(10 + Math.PI * 5 + Math.PI * 5, curve.Length, 9);
            AssertAt(curve, 10, 10, 0, 0);
            AssertAt(curve, 10 + Math.PI * 5, 20, 10, Math.PI / 2);
            AssertAt(curve, 10 + Math.PI * 7.5, 25, 15, 0);
            AssertAt(curve, curve.Length, 30, 10, -Math.PI / 2);
            Assert.Equal(0, curve.Gradient(5));
        }

        [Fact]
        public void PlanCurve_WithoutSegments_IsAPolyline()
        {
            var curve = Read(new[] { new[] { 0.0, 0 }, new[] { 3.0, 4 }, new[] { 3.0, 10 } });
            Assert.Equal(11, curve.Length, 12);
            AssertAt(curve, 5, 3, 4, Math.PI / 2);
        }

        [Fact]
        public void SpatialCurve_WithALevelArcAndAVerticalArc_GivesGradesAndHeights()
        {
            // A level quarter circle at height 2, then a straight in plan climbing 4 over 20 on a vertical arc through (10, 3 + 2).
            var points = new[] { new[] { 0.0, 0, 2 }, new[] { 10 * Math.Sqrt(0.5), 10 - 10 * Math.Sqrt(0.5), 2 }, new[] { 10.0, 10, 2 },
                new[] { 10.0, 20, 5 }, new[] { 10.0, 30, 6 } };
            var curve = Read(points, (true, new[] { 1, 2, 3 }), (true, new[] { 3, 4, 5 }));

            var quarter = Math.PI * 5;
            Assert.Equal(quarter + 20, curve.Length, 9);
            var (point, _, _) = curve.At(quarter / 2);
            Assert.Equal(2, point[2], 9);
            (point, _, _) = curve.At(quarter + 10);
            Assert.Equal(new[] { 10.0, 20, 5 }, point.Select(v => Math.Round(v, 9)));
            (point, _, _) = curve.At(curve.Length);
            Assert.Equal(new[] { 10.0, 30, 6 }, point.Select(v => Math.Round(v, 9)));
            Assert.True(curve.Gradient(quarter + 1) > curve.Gradient(quarter + 19), "The vertical arc is a crest: the grade falls.");
        }

        [Fact]
        public void SpatialCurve_WithATiltedArc_IsRefused()
        {
            var points = new[] { new[] { 0.0, 0, 0 }, new[] { 5.0, 5, 3 }, new[] { 10.0, 0, 0 } };
            Assert.Throws<NotSupportedException>(() => Read(points, (true, new[] { 1, 2, 3 })));
        }

        [Fact]
        public void IndexOutsideThePoints_IsRefused()
        {
            Assert.Throws<InvalidDataException>(() => Read(new[] { new[] { 0.0, 0 }, new[] { 1.0, 0 } }, (false, new[] { 1, 3 })));
        }

        [Fact]
        public void AlignmentWithAnIndexedAxis_IsReadInMetres()
        {
            var model = IfcHopperModel.CreateDefault();
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path, IfcSchema.Ifc4x3);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                using (var transaction = ifc.BeginTransaction("Alignment"))
                {
                    var i = ifc.Instances;
                    var curve = i.New<IfcIndexedPolyCurve>(c =>
                    {
                        c.Points = i.New<IfcCartesianPointList2D>(l =>
                        {
                            foreach (var p in new[] { new[] { 0.0, 0 }, new[] { 10000.0, 0 }, new[] { 20000.0, 10000 } })
                                l.CoordList.GetAt(l.CoordList.Count).AddRange(p.Select(v => new IfcLengthMeasure(v)));
                        });
                        c.Segments.Add(new IfcLineIndex(new List<IfcPositiveInteger> { 1, 2 }));
                        c.Segments.Add(new IfcLineIndex(new List<IfcPositiveInteger> { 2, 3 }));
                    });
                    var alignment = i.New<IfcAlignment>(a =>
                    {
                        a.GlobalId = GlobalIds.New();
                        a.Name = "Indexed";
                        a.ObjectPlacement = i.New<IfcLocalPlacement>(p => p.RelativePlacement = i.New<IfcAxis2Placement3D>(x =>
                            x.Location = i.New<IfcCartesianPoint>(q => q.SetXYZ(0, 0, 0))));
                        a.Representation = i.New<IfcProductDefinitionShape>(s => s.Representations.Add(i.New<IfcShapeRepresentation>(r =>
                        {
                            r.ContextOfItems = i.OfType<IfcGeometricRepresentationContext>().First();
                            r.RepresentationIdentifier = "Axis";
                            r.RepresentationType = "Curve2D";
                            r.Items.Add(curve);
                        })));
                    });
                    i.New<IfcRelAggregates>(r => { r.GlobalId = GlobalIds.New(); r.RelatingObject = i.OfType<IfcProject>().Single(); r.RelatedObjects.Add(alignment); });
                    transaction.Commit();
                }
                using (var stream = File.Create(path)) ifc.SaveAsStep21(stream);
            }

            var read = Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments);
            Assert.NotNull(read.Path);
            Assert.Equal(10 + 10 * Math.Sqrt(2), read.Path.Length, 9);
            var end = read.Path.PlacementAt(read.Path.Length);
            Assert.Equal(20, end.Origin[0], 9);
            Assert.Equal(10, end.Origin[1], 9);
        }

        private static void AssertAt(AlignmentCurve curve, double distance, double x, double y, double angle)
        {
            var (point, actual, _) = curve.At(distance);
            Assert.Equal(x, point[0], 9);
            Assert.Equal(y, point[1], 9);
            Assert.Equal(0, Math.IEEERemainder(actual - angle, 2 * Math.PI), 9);
        }

        /// <summary>Alignment curve of an indexed poly curve through <paramref name="points"/> (2D or 3D), with arcs or lines by 1-based index.</summary>
        private static AlignmentCurve Read(double[][] points, params (bool Arc, int[] Indices)[] segments)
        {
            using (var ifc = new MemoryModel(XbimIfcWriter.Factory(IfcSchema.Ifc4x3)))
            using (var transaction = ifc.BeginTransaction("Curve"))
            {
                var i = ifc.Instances;
                var curve = i.New<IfcIndexedPolyCurve>(c =>
                {
                    if (points[0].Length == 3)
                        c.Points = i.New<IfcCartesianPointList3D>(l => { foreach (var p in points) l.CoordList.GetAt(l.CoordList.Count).AddRange(p.Select(v => new IfcLengthMeasure(v))); });
                    else
                        c.Points = i.New<IfcCartesianPointList2D>(l => { foreach (var p in points) l.CoordList.GetAt(l.CoordList.Count).AddRange(p.Select(v => new IfcLengthMeasure(v))); });
                    foreach (var (arc, indices) in segments)
                    {
                        var values = indices.Select(n => new IfcPositiveInteger(n)).ToList();
                        c.Segments.Add(arc ? (IfcSegmentIndexSelect)new IfcArcIndex(values) : new IfcLineIndex(values));
                    }
                });
                return new XbimAlignments().Curve(curve);
            }
        }
    }
}
