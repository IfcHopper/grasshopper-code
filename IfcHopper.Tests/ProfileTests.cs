using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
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
    /// Profile shapes, against outlines drawn by IfcOpenShell (tools/ProfileReference) where the IFC text leaves the shape to a figure,
    /// and against hand-computed geometry elsewhere; and reading profiles from IFC.
    /// </summary>
    public class ProfileTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        private sealed class ReferenceCase
        {
            public string Schema, Type;
            public double[] Position;
            public readonly Dictionary<string, double> Attributes = new Dictionary<string, double>();
            public readonly List<double[]> Segments = new List<double[]>();
        }

        private static readonly Lazy<Dictionary<string, ReferenceCase>> Reference = new Lazy<Dictionary<string, ReferenceCase>>(LoadReference);

        public static IEnumerable<object[]> ReferenceCases() => Reference.Value.Keys.Select(name => new object[] { name });

        private static Dictionary<string, ReferenceCase> LoadReference()
        {
            var cases = new Dictionary<string, ReferenceCase>();
            ReferenceCase current = null;
            var path = Path.Combine(TestFiles.RepositoryRoot, "IfcHopper.Tests", "ProfileReference", "ifcopenshell-outlines.txt");
            foreach (var line in File.ReadLines(path).Where(l => l.Length > 0 && l[0] != '#'))
            {
                var parts = line.Split(' ');
                double N(int i) => double.Parse(parts[i], CultureInfo.InvariantCulture);
                switch (parts[0])
                {
                    case "case":
                        current = new ReferenceCase { Schema = parts[2], Type = parts[3] };
                        cases.Add(parts[1], current);
                        break;
                    case "position": current.Position = new[] { N(1), N(2), N(3) }; break;
                    case "attribute": current.Attributes.Add(parts[1], N(2)); break;
                    case "segment": current.Segments.Add(new[] { N(1), N(2), N(3), N(4) }); break;
                    default: throw new InvalidDataException(line);
                }
            }
            return cases;
        }

        /// <summary>The Core profile with the reference case's IFC attributes.</summary>
        private static Profile Build(ReferenceCase c)
        {
            double A(string name) => c.Attributes[name];
            double? O(string name) => c.Attributes.TryGetValue(name, out var v) ? v : (double?)null;
            var p = c.Position == null ? null : Rotation(c.Position[2], new[] { c.Position[0], c.Position[1], 0 });
            switch (c.Type)
            {
                case "IfcRectangleProfileDef": return new RectangleProfile(A("XDim"), A("YDim"), p);
                case "IfcRoundedRectangleProfileDef": return new RoundedRectangleProfile(A("XDim"), A("YDim"), A("RoundingRadius"), p);
                case "IfcRectangleHollowProfileDef":
                    return new RectangleHollowProfile(A("XDim"), A("YDim"), A("WallThickness"), O("InnerFilletRadius"), O("OuterFilletRadius"), p);
                case "IfcCircleHollowProfileDef": return new CircleHollowProfile(A("Radius"), A("WallThickness"), p);
                case "IfcEllipseProfileDef": return new EllipseProfile(A("SemiAxis1"), A("SemiAxis2"), p);
                case "IfcTrapeziumProfileDef": return new TrapeziumProfile(A("BottomXDim"), A("TopXDim"), A("YDim"), A("TopXOffset"), p);
                case "IfcIShapeProfileDef":
                    return new IShapeProfile(A("OverallWidth"), A("OverallDepth"), A("WebThickness"), A("FlangeThickness"), O("FilletRadius"),
                        O("FlangeEdgeRadius"), O("FlangeSlope"), p);
                case "IfcAsymmetricIShapeProfileDef":
                    return new AsymmetricIShapeProfile(A("BottomFlangeWidth"), A("OverallDepth"), A("WebThickness"), A("BottomFlangeThickness"),
                        A("TopFlangeWidth"), O("TopFlangeThickness"), O("BottomFlangeFilletRadius"), O("TopFlangeFilletRadius"), O("BottomFlangeEdgeRadius"),
                        O("BottomFlangeSlope"), O("TopFlangeEdgeRadius"), O("TopFlangeSlope"), p);
                case "IfcLShapeProfileDef":
                    return new LShapeProfile(A("Depth"), O("Width"), A("Thickness"), O("FilletRadius"), O("EdgeRadius"), O("LegSlope"), p);
                case "IfcTShapeProfileDef":
                    return new TShapeProfile(A("Depth"), A("FlangeWidth"), A("WebThickness"), A("FlangeThickness"), O("FilletRadius"), O("FlangeEdgeRadius"),
                        O("WebEdgeRadius"), O("WebSlope"), O("FlangeSlope"), p);
                case "IfcUShapeProfileDef":
                    return new UShapeProfile(A("Depth"), A("FlangeWidth"), A("WebThickness"), A("FlangeThickness"), O("FilletRadius"), O("EdgeRadius"),
                        O("FlangeSlope"), p);
                case "IfcCShapeProfileDef": return new CShapeProfile(A("Depth"), A("Width"), A("WallThickness"), A("Girth"), O("InternalFilletRadius"), p);
                case "IfcZShapeProfileDef":
                    return new ZShapeProfile(A("Depth"), A("FlangeWidth"), A("WebThickness"), A("FlangeThickness"), O("FilletRadius"), O("EdgeRadius"), p);
                case "IfcCraneRailAShapeProfileDef":
                    return new CraneRailAShapeProfile(A("OverallHeight"), A("BaseWidth2"), O("Radius"), A("HeadWidth"), A("HeadDepth2"), A("HeadDepth3"),
                        A("WebThickness"), A("BaseWidth4"), A("BaseDepth1"), A("BaseDepth2"), A("BaseDepth3"), p);
                default: throw new NotSupportedException(c.Type);
            }
        }

        [Theory]
        [MemberData(nameof(ReferenceCases))]
        public void ParameterizedProfiles_MatchIfcOpenShell(string name)
        {
            var reference = Reference.Value[name];
            var ours = Segments(Build(reference));

            // Both sides divide arcs into chords: IfcHopper into 24 per circle, which lie up to r · (1 − cos 7.5°) ≈ 0.0086 r inside the arc.
            // Wrong conventions (a radius on the wrong corner, a slope the wrong way) move the outline by millimetres.
            var radius = reference.Attributes.Where(a => a.Key.Contains("Radius") || a.Key.StartsWith("SemiAxis", StringComparison.Ordinal)).Select(a => a.Value)
                .DefaultIfEmpty(0).Max() + (reference.Type == "IfcCShapeProfileDef" ? reference.Attributes["WallThickness"] : 0);
            var tolerance = 0.012 * radius + 1e-6;

            Assert.InRange(Farthest(ours, reference.Segments), 0, tolerance);
            Assert.InRange(Farthest(reference.Segments, ours), 0, tolerance);
            Assert.True(IsClosedSolid(Build(reference)));
        }

        [Fact]
        public void SlopedTeeFlange_IsMeasuredAQuarterOfTheWidthFromTheTips()
        {
            // The IFC figure of IfcTShapeProfileDef measures FlangeThickness at b/4; IfcOpenShell 0.9 is offset from that (see TShapeProfile).
            var tee = new TShapeProfile(0.3, 0.2, 0.01, 0.02, flangeSlope: 0.15, webSlope: 0.02);
            var outline = tee.Regions().Single().Outer;

            Assert.True(Inside(outline, 0.05, 0.15 - 0.02 + 1e-6));
            Assert.False(Inside(outline, 0.05, 0.15 - 0.02 - 1e-6));
            // Thicker towards the web, thinner at the tips.
            Assert.True(Inside(outline, 0.02, 0.15 - 0.02 - 0.003));
            Assert.False(Inside(outline, 0.099, 0.15 - 0.02 + 0.003));
            // The web is WebThickness thick halfway down, wider towards the flange.
            Assert.True(Inside(outline, 0.005 - 1e-6, 0) && !Inside(outline, 0.005 + 1e-6, 0));
            Assert.True(Inside(outline, 0.005 + 1e-3, 0.1));
        }

        [Fact]
        public void CentreLineProfiles_HaveTheirThicknessAlongTheLine()
        {
            var bend = Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 1.0, 1, 0 });
            Assert.Equal(0.2, Area(new CenterLineProfile(bend, 0.1)), 12);

            var square = Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 1.0, 1, 0 }, new[] { 0.0, 1, 0 }, new[] { 0.0, 0, 0 });
            var ring = new CenterLineProfile(square, 0.1);
            Assert.Single(ring.Regions().Single().Holes);
            Assert.Equal(1.1 * 1.1 - 0.9 * 0.9, Area(ring), 12);

            var zigzag = Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 0.05, 0 });
            Assert.Throws<ArgumentException>(() => new CenterLineProfile(zigzag, 0.1));
        }

        [Fact]
        public void OpenCrossProfiles_AreCurvesStepping_AsIfcOpenShellDraws()
        {
            var along = new OpenCrossProfile(false, new[] { 2.0, 3 }, new[] { 0.1, -0.05 }, new[] { "A", "B", "C" }, new[] { 1.0, 0.5 });
            var points = Assert.Single(along.Lines());
            Assert.True(along.IsCurve);
            Assert.Empty(along.Regions());
            AssertPoint(new[] { 1.0, 0.5 }, points[0]);
            AssertPoint(new[] { 1 + 2 * Math.Cos(0.1), 0.5 + 2 * Math.Sin(0.1) }, points[1]);
            AssertPoint(new[] { 1 + 2 * Math.Cos(0.1) + 3 * Math.Cos(-0.05), 0.5 + 2 * Math.Sin(0.1) + 3 * Math.Sin(-0.05) }, points[2]);

            var horizontal = Assert.Single(new OpenCrossProfile(true, new[] { 2.0 }, new[] { Math.PI - 0.1 }).Lines());
            AssertPoint(new[] { -2.0, 2 * Math.Tan(0.1) }, horizontal[1]);

            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolid(along, Affine.Identity, Up, 1));
            Assert.Throws<ArgumentException>(() => new OpenCrossProfile(false, new[] { 1.0 }, new[] { 0.1, 0.2 }));
            Assert.Throws<ArgumentException>(() => new OpenCrossProfile(false, new[] { 1.0 }, new[] { 0.1 }, new[] { "A" }));
            Assert.Throws<ArgumentException>(() => new CompositeProfile(new Profile[] { along, new RectangleProfile(1, 1) }));
        }

        [Fact]
        public void MirroredAndDerivedProfiles_TransformTheirParent()
        {
            var channel = new UShapeProfile(0.3, 0.1, 0.01, 0.02);
            var mirrored = new MirroredProfile(channel, "UPN", "mirrored");
            var outline = mirrored.Regions().Single().Outer;
            Assert.Equal(Area(channel), Area(mirrored), 12);
            Assert.True(Inside(outline, 0.045, 0) && !Inside(outline, -0.045, 0)); // the web is now at +X

            var scaled = new DerivedProfile(channel, new Affine(new[] { 1.0, 0, 0 }, new[] { 2.0, 0, 0 }, new[] { 0, 2.0, 0 }, Up), label: "twice");
            Assert.Equal(4 * Area(channel), Area(scaled), 12);
            Assert.Equal("twice", scaled.Label);
            Assert.Throws<ArgumentException>(() => new DerivedProfile(channel, new Affine(new[] { 0, 0, 1.0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up)));
        }

        [Fact]
        public void CraneRailF_HasTheAreaOfItsFigure()
        {
            // Head and foot 0.1 wide with vertical sides 0.02 and 0.015 high, tapering over 0.01 to a web 0.03 thick, 0.2 high overall.
            var rail = new CraneRailFShapeProfile(0.2, 0.1, null, 0.03, 0.02, 0.03, 0.015, 0.025);
            var taper = (0.1 + 0.03) / 2 * 0.01;
            Assert.Equal(0.1 * 0.02 + taper + 0.03 * (0.2 - 0.03 - 0.025) + taper + 0.1 * 0.015, Area(rail), 12);
        }

        [Fact]
        public void RoundedCorners_KeepTheirExactArcs()
        {
            var outline = new RoundedRectangleProfile(0.2, 0.3, 0.05).Outline().Single();
            var arcs = outline.Segments.OfType<ArcSegment>().ToList();
            Assert.Equal(4, arcs.Count);
            Assert.All(arcs, a => Assert.Equal(Math.PI / 2, a.Sweep, 12));
            Assert.All(arcs, a => Assert.Equal(0.05, a.SemiAxis1, 12));
            Assert.Equal(4, outline.Segments.OfType<PolylineSegment>().Count());

            // A radius of half the shorter side leaves no straight edge there.
            var stadium = new RoundedRectangleProfile(0.2, 0.3, 0.1).Outline().Single();
            var exact = 0.2 * 0.3 - (0.04 - Math.PI * 0.01);
            Assert.InRange(Area(new RoundedRectangleProfile(0.2, 0.3, 0.1)), exact - 5e-4, exact);
            Assert.Equal(2, stadium.Segments.OfType<PolylineSegment>().Count());
        }

        [Fact]
        public void DimensionsThatMakeNoValidShape_AreRefused()
        {
            Assert.Throws<ArgumentException>(() => new IShapeProfile(0.2, 0.3, 0.01, 0.15));
            Assert.Throws<ArgumentException>(() => new IShapeProfile(0.2, 0.3, 0.25, 0.02));
            Assert.Throws<ArgumentException>(() => new IShapeProfile(0.2, 0.3, 0.01, 0.02, filletRadius: 0.2));
            Assert.Throws<ArgumentException>(() => new IShapeProfile(0.2, 0.3, 0.01, 0.02, flangeSlope: Math.PI / 2));
            Assert.Throws<ArgumentException>(() => new RoundedRectangleProfile(0.2, 0.3, 0.11));
            Assert.Throws<ArgumentException>(() => new LShapeProfile(0.1, null, 0.01, edgeRadius: -0.001));
            Assert.Throws<ArgumentException>(() => new CShapeProfile(0.3, 0.1, 0.01, 0.2));
            Assert.Throws<ArgumentException>(() => new RectangleProfile(1, 1, Rotation(0, new[] { 0, 0, 1.0 })));

            // Radii of 0 draw sharp corners; null leaves them unset.
            Assert.Equal(Area(new IShapeProfile(0.2, 0.3, 0.01, 0.02)), Area(new IShapeProfile(0.2, 0.3, 0.01, 0.02, 0, 0, 0)), 12);
        }

        [Fact]
        public void ReadProfiles_KeepTheirRadiiAndSlopesInFileUnitsAndRadians()
        {
            using (var ifc = MemoryModel.OpenRead(GeometryTests.Write(new Element("E"),
                new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") })))
            using (var txn = ifc.BeginTransaction("profiles"))
            {
                var reader = Reader(ifc);
                var i = (IShapeProfile)reader.ProfileOf(ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcIShapeProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    p.ProfileName = "IPE 300";
                    (p.OverallWidth, p.OverallDepth, p.WebThickness, p.FlangeThickness, p.FilletRadius, p.FlangeSlope) = (150, 300, 7.1, 10.7, 15, 8);
                }));
                Assert.Equal("IPE 300", i.Name);
                Assert.Equal(150, i.OverallWidth);
                Assert.Equal(15, i.FilletRadius);
                Assert.Null(i.FlangeEdgeRadius);
                Assert.Equal(8 * Math.PI / 180, i.FlangeSlope.Value, 12);
                Assert.Null(i.Position);

                var u = Assert.IsType<UShapeProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcUShapeProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    (p.Depth, p.FlangeWidth, p.WebThickness, p.FlangeThickness) = (300, 100, 10, 16);
                })));
                var mirrored = Assert.IsType<MirroredProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcMirroredProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    p.ParentProfile = (Xbim.Ifc4x3.ProfileResource.IfcProfileDef)ifc.Instances.OfType<Xbim.Ifc4x3.ProfileResource.IfcUShapeProfileDef>().Single();
                    p.Label = "left";
                })));
                Assert.Equal("left", mirrored.Label);
                Assert.Equal(Area(u), Area(mirrored), 9);

                var cross = Assert.IsType<OpenCrossProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcOpenCrossProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.CURVE;
                    p.HorizontalWidths = false;
                    p.Widths.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcNonNegativeLengthMeasure[] { 3500, 500 });
                    p.Slopes.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcPlaneAngleMeasure[] { 1, -2 });
                    p.Tags.AddRange(new Xbim.Ifc4x3.MeasureResource.IfcLabel[] { "axis", "edge", "verge" });
                })));
                Assert.Equal(new[] { 3500.0, 500 }, cross.Widths);
                Assert.Equal(-2 * Math.PI / 180, cross.Slopes[1], 12);
                Assert.Equal(new[] { "axis", "edge", "verge" }, cross.Tags);

                var centre = Assert.IsType<CenterLineProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc4x3.ProfileResource.IfcCenterLineProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc4x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    p.Thickness = 2;
                    p.Curve = ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcPolyline>(l => l.Points.AddRange(new[] { P(ifc, 0, 0), P(ifc, 100, 0), P(ifc, 100, 50) }));
                })));
                Assert.Equal(300, Area(centre), 9);
                txn.Commit();
            }
        }

        [Fact]
        public void ReadIfc2x3Profiles_IncludeCraneRailsAndAsymmetricISections()
        {
            using (var ifc = MemoryModel.OpenRead(GeometryTests.Write(new Element("E"), schema: IfcSchema.Ifc2x3)))
            using (var txn = ifc.BeginTransaction("profiles"))
            {
                var reader = Reader(ifc);
                Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement2D Origin() => ifc.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcAxis2Placement2D>(a =>
                    a.Location = ifc.Instances.New<Xbim.Ifc2x3.GeometryResource.IfcCartesianPoint>(c => c.SetXY(0, 0)));

                var rail = Assert.IsType<CraneRailAShapeProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc2x3.ProfileResource.IfcCraneRailAShapeProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc2x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    p.Position = Origin();
                    (p.OverallHeight, p.BaseWidth2, p.HeadWidth, p.HeadDepth2, p.HeadDepth3, p.WebThickness) = (150, 150, 70, 45, 30, 30);
                    (p.BaseWidth4, p.BaseDepth1, p.BaseDepth2, p.BaseDepth3) = (100, 10, 40, 20);
                })));
                Assert.Null(rail.Radius);
                Assert.Equal(150, rail.Regions().Single().Outer.Max(v => v[0]) - rail.Regions().Single().Outer.Min(v => v[0]), 9);

                var asymmetric = Assert.IsType<AsymmetricIShapeProfile>(reader.ProfileOf(ifc.Instances.New<Xbim.Ifc2x3.ProfileResource.IfcAsymmetricIShapeProfileDef>(p =>
                {
                    p.ProfileType = Xbim.Ifc2x3.ProfileResource.IfcProfileTypeEnum.AREA;
                    p.Position = Origin();
                    (p.OverallWidth, p.OverallDepth, p.WebThickness, p.FlangeThickness, p.TopFlangeWidth) = (200, 300, 10, 20, 100);
                })));
                Assert.Equal(200, asymmetric.BottomFlangeWidth);
                Assert.Equal(100, asymmetric.TopFlangeWidth);
                Assert.Equal(20, asymmetric.BottomFlangeThickness);
                Assert.Equal(200 * 20 + 100 * 20 + 10 * 260, Area(asymmetric), 9);
                txn.Commit();
            }
        }

        internal static XbimGeometryReader Reader(IModel ifc) =>
            new XbimGeometryReader(1, null, new List<string>(), new XbimGeometryReader.FacetCache(), new XbimGeometryReader.StyleIndex(ifc));

        private static Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint P(IModel ifc, double x, double y) =>
            ifc.Instances.New<Xbim.Ifc4x3.GeometryResource.IfcCartesianPoint>(c => c.SetXY(x, y));

        internal static CompositeCurve Curve(params double[][] points) => new CompositeCurve(new[] { new PolylineSegment(points) });

        internal static Affine Rotation(double angle, double[] origin) =>
            new Affine(origin, new[] { Math.Cos(angle), Math.Sin(angle), 0 }, new[] { -Math.Sin(angle), Math.Cos(angle), 0 }, Up);

        /// <summary>Area of a profile, from the volume of a unit-depth extrusion of it.</summary>
        internal static double Area(Profile profile) => new ExtrudedAreaSolid(profile, Affine.Identity, Up, 1).ToMesh().SignedVolume();

        private static bool IsClosedSolid(Profile profile) => new ExtrudedAreaSolid(profile, Affine.Identity, Up, 1).ToMesh().IsClosed;

        internal static List<double[]> Segments(Profile profile) =>
            profile.Regions().SelectMany(r => new[] { r.Outer }.Concat(r.Holes))
                .SelectMany(loop => loop.Select((p, i) => new[] { p[0], p[1], loop[(i + 1) % loop.Count][0], loop[(i + 1) % loop.Count][1] })).ToList();

        /// <summary>The largest distance from an end point of <paramref name="from"/> to the nearest segment of <paramref name="to"/>.</summary>
        internal static double Farthest(List<double[]> from, List<double[]> to) =>
            from.SelectMany(s => new[] { (s[0], s[1]), (s[2], s[3]) }).Max(p => to.Min(s => SegmentDistance(p.Item1, p.Item2, s)));

        private static double SegmentDistance(double x, double y, double[] s)
        {
            double dx = s[2] - s[0], dy = s[3] - s[1];
            var length2 = dx * dx + dy * dy;
            var t = length2 == 0 ? 0 : Math.Max(0, Math.Min(1, ((x - s[0]) * dx + (y - s[1]) * dy) / length2));
            double ex = s[0] + t * dx - x, ey = s[1] + t * dy - y;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        private static bool Inside(List<double[]> loop, double x, double y)
        {
            var inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                double[] a = loop[i], b = loop[j];
                if ((a[1] > y) != (b[1] > y) && x < (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]) + a[0]) inside = !inside;
            }
            return inside;
        }

        private static void AssertPoint(double[] expected, double[] actual)
        {
            Assert.Equal(expected[0], actual[0], 12);
            Assert.Equal(expected[1], actual[1], 12);
        }
    }
}
