using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.ProfileTests;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Writing profiles in each schema and reading them back through the reader (<see cref="XbimGeometryReader.ProfileOf"/>): the same type
    /// and values where the schema has them, else the documented fallback with a warning and the same outline.
    /// </summary>
    public class ProfileWriteTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };

        private static List<int> Indices(IIfcSegmentIndexSelect segment) =>
            ((IEnumerable)((Xbim.Common.IExpressValueType)segment).Value).Cast<Xbim.Common.IExpressValueType>().Select(v => Convert.ToInt32(v.Value)).ToList();
        private static readonly Affine Turned = Rotation(0.3, new[] { 0.05, -0.02, 0 });

        private static CompositeCurve Square(double size) =>
            Curve(new[] { 0.0, 0, 0 }, new[] { size, 0, 0 }, new[] { size, size, 0 }, new[] { 0, size, 0.0 }, new[] { 0.0, 0, 0 });

        private static CompositeCurve CircleCurve(double x, double y, double r, bool clockwise = false) =>
            new CompositeCurve(new[] { new ArcSegment(new Affine(new[] { x, y, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, clockwise ? -1.0 : 1, 0 }, new[] { 0, 0, clockwise ? -1.0 : 1 }),
                r, r, 0, 2 * Math.PI) });

        /// <summary>A slot: two lines and two half circles, the second clockwise about −Z, so both frames are written.</summary>
        private static CompositeCurve Slot()
        {
            var down = new Affine(new[] { 0.3, 0.1, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, -1.0, 0 }, new[] { 0, 0, -1.0 });
            return new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { 0.0, 0, 0 }, new[] { 0.3, 0, 0 } }),
                new ArcSegment(down, 0.1, 0.1, Math.PI / 2, -Math.PI),
                new PolylineSegment(new[] { new[] { 0.3, 0.2, 0 }, new[] { 0.0, 0.2, 0 } }),
                new ArcSegment(new Affine(new[] { 0.0, 0.1, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up), 0.1, 0.1, Math.PI / 2, Math.PI),
            });
        }

        private static readonly Dictionary<string, Func<Profile>> Cases = new Dictionary<string, Func<Profile>>
        {
            ["rectangle"] = () => new RectangleProfile(0.3, 0.2, Turned, "R"),
            ["rounded rectangle"] = () => new RoundedRectangleProfile(0.3, 0.2, 0.03),
            ["hollow rectangle"] = () => new RectangleHollowProfile(0.3, 0.2, 0.01, 0.005, 0.015),
            ["circle"] = () => new CircleProfile(0.1, Turned),
            ["hollow circle"] = () => new CircleHollowProfile(0.1, 0.01),
            ["ellipse"] = () => new EllipseProfile(0.2, 0.1, Turned),
            ["trapezium"] = () => new TrapeziumProfile(0.3, 0.2, 0.1, 0.02),
            ["I"] = () => new IShapeProfile(0.2, 0.4, 0.01, 0.02, 0.015, null, null, null, "HEA 400"),
            ["I sloped"] = () => new IShapeProfile(0.2, 0.4, 0.01, 0.02, 0.015, 0.005, 0.1),
            ["asymmetric I"] = () => new AsymmetricIShapeProfile(0.3, 0.5, 0.012, 0.025, 0.2, 0.02, 0.01, 0.008),
            ["asymmetric I sloped"] = () => new AsymmetricIShapeProfile(0.3, 0.5, 0.012, 0.025, 0.2, 0.02, 0.01, 0.008, 0.004, 0.05, 0.003, 0.08),
            ["L"] = () => new LShapeProfile(0.15, 0.1, 0.012, 0.012, 0.006, 0.02, Turned),
            ["L equal"] = () => new LShapeProfile(0.1, null, 0.01),
            ["T"] = () => new TShapeProfile(0.3, 0.2, 0.012, 0.02, 0.01, 0.004, 0.002, 0.02, 0.15),
            ["U"] = () => new UShapeProfile(0.3, 0.1, 0.01, 0.016, 0.016, 0.008, 0.14),
            ["C"] = () => new CShapeProfile(0.2, 0.08, 0.003, 0.025, 0.004),
            ["Z"] = () => new ZShapeProfile(0.2, 0.08, 0.006, 0.01, 0.008, 0.004),
            ["crane rail A"] = () => new CraneRailAShapeProfile(0.15, 0.22, 0.02, 0.1, 0.05, 0.03, 0.04, 0.16, 0.012, 0.035, 0.022, Turned, "A100"),
            ["crane rail F"] = () => new CraneRailFShapeProfile(0.2, 0.1, null, 0.03, 0.02, 0.03, 0.015, 0.025),
            ["arbitrary with holes"] = () => new ArbitraryProfile(Square(1), new[] { CircleCurve(0.3, 0.3, 0.1), CircleCurve(0.7, 0.7, 0.1, clockwise: true) }, "plate"),
            ["arbitrary of lines and arcs"] = () => new ArbitraryProfile(Slot()),
            ["arbitrary not closed"] = () => new ArbitraryProfile(Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 })),
            ["arbitrary with an ellipse arc"] = () => new ArbitraryProfile(new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { -0.2, 0, 0 }, new[] { 0.2, 0, 0 } }),
                new ArcSegment(Affine.Identity, 0.2, 0.1, 0, Math.PI),
            })),
            ["open"] = () => new OpenProfile(new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 } }),
                ArcSegment.Through(new[] { 1.0, 0, 0 }, new[] { 1.5, 0.5, 0 }, new[] { 1.0, 1, 0 }),
            }), "kerb"),
            ["centre line"] = () => new CenterLineProfile(Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 1.0, 1, 0 }), 0.1),
            ["open cross"] = () => new OpenCrossProfile(false, new[] { 2.0, 0, 3 }, new[] { 0.02, 0.5, -0.025 }, new[] { "L", "C", "C2", "R" }, new[] { -2.0, 0.1 }, "road"),
            ["derived"] = () => new DerivedProfile(new UShapeProfile(0.3, 0.1, 0.01, 0.016), Scaled(Rotation(0.5, new[] { 0.1, 0.2, 0 }), 2, 2), label: "turned"),
            ["derived non-uniform"] = () => new DerivedProfile(new CircleProfile(0.1), Scaled(Affine.Identity, 1, 3)),
            ["derived mirror"] = () => new DerivedProfile(new LShapeProfile(0.1, 0.05, 0.01), MirroredProfile.Mirror),
            ["mirrored"] = () => new MirroredProfile(new UShapeProfile(0.3, 0.1, 0.01, 0.016, 0.016), "UPN mirrored", "m"),
            ["composite"] = () => DoubleAngle(),
            ["nested composite"] = () => new CompositeProfile(new Profile[] { DoubleAngle(), new RectangleProfile(0.01, 0.2) }, "nested"),
            ["arbitrary with a NURBS"] = () => new ArbitraryProfile(new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { -0.2, 0, 0 }, new[] { 0.2, 0, 0 } }),
                new ArcSegment(Affine.Identity, 0.2, 0.2, 0, Math.PI).ToNurbs(),
            })),
            ["open NURBS"] = () => new OpenProfile(new CompositeCurve(new[]
            {
                new NurbsSegment(3, new[] { new[] { 0.0, 0, 0 }, new[] { 0.3, 0.4, 0 }, new[] { 0.7, -0.2, 0 }, new[] { 1.0, 0.1, 0 }, new[] { 1.4, 0, 0 } },
                    new[] { 0.0, 0, 0, 0, 0.4, 1, 1, 1, 1 }),
            })),
            ["shear"] = () => new DerivedProfile(new RectangleProfile(0.2, 0.1),
                new Affine(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.5, 1, 0 }, Up)),
        };

        private static Affine Scaled(Affine a, double sx, double sy) => new Affine(a.Origin, Scale(a.X, sx), Scale(a.Y, sy), a.Z);

        private static double[] Scale(double[] v, double s) => v.Select(c => c * s).ToArray();

        private static CompositeProfile DoubleAngle()
        {
            var angle = new LShapeProfile(0.1, null, 0.01, position: new Affine(new[] { 0.055, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, Up));
            return new CompositeProfile(new Profile[] { angle, new MirroredProfile(angle) }, "2L", "back to back");
        }

        /// <summary>What a case is read back as in a schema, when the schema lacks its type; null when it reads back as written.</summary>
        private static Type Fallback(string name, IfcSchema schema)
        {
            switch (name)
            {
                case "crane rail A":
                case "crane rail F":
                    return schema == IfcSchema.Ifc2x3 ? null : typeof(ArbitraryProfile);
                case "I sloped":
                case "asymmetric I sloped":
                    return schema == IfcSchema.Ifc2x3 ? typeof(ArbitraryProfile) : null;
                case "open cross": return schema == IfcSchema.Ifc4x3 ? null : typeof(OpenProfile);
                case "mirrored": return schema == IfcSchema.Ifc2x3 ? typeof(DerivedProfile) : null;
                case "shear": return typeof(ArbitraryProfile);
                // Faceted into polylines: IFC2X3 has no B-splines with knots.
                case "arbitrary with a NURBS": return schema == IfcSchema.Ifc2x3 ? typeof(ArbitraryProfile) : null;
                case "open NURBS": return schema == IfcSchema.Ifc2x3 ? typeof(OpenProfile) : null;
                // Its mirrored part becomes a derived profile in IFC2X3.
                case "composite": return schema == IfcSchema.Ifc2x3 ? typeof(CompositeProfile) : null;
                // Flattened into one composite profile.
                case "nested composite": return typeof(CompositeProfile);
                default: return null;
            }
        }

        public static IEnumerable<object[]> CasesBySchema() =>
            from name in Cases.Keys from schema in new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 } select new object[] { name, schema };

        [Theory]
        [MemberData(nameof(CasesBySchema))]
        public void Profiles_ReadBackAsWritten_OrAsTheirFallback(string name, IfcSchema schema)
        {
            var written = Cases[name]();
            var (read, warnings) = RoundTrip(written, schema);

            var fallback = Fallback(name, schema);
            if (fallback == null) AssertSameValues(written, read, 1);
            else Assert.IsType(fallback, read);
            Assert.Equal(written.Name, read.Name);

            if (fallback != null) Assert.NotEmpty(warnings);
            else Assert.Empty(warnings);

            Assert.InRange(OutlineDistance(written, read, 1), 0, 1e-9);
            if (!written.IsCurve) Assert.Equal(Area(written), Area(read), 9);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Profiles_AreWrittenInMillimetresAndDegrees(IfcSchema schema)
        {
            foreach (var name in new[] { "rectangle", "T", "I sloped", "arbitrary of lines and arcs", "open cross", "derived", "crane rail A", "open" })
            {
                var written = Cases[name]();
                var (read, _) = RoundTrip(written, schema, millimetres: true);
                if (Fallback(name, schema) == null) AssertSameValues(written, read, 1000);
                Assert.InRange(OutlineDistance(written, read, 1000), 0, 1e-6);
            }
        }

        [Fact]
        public void Fallbacks_WarnWithTheirReason()
        {
            Assert.Contains(RoundTrip(Cases["mirrored"](), IfcSchema.Ifc2x3).Warnings, w => w.Contains("no IfcMirroredProfileDef"));
            Assert.Contains(RoundTrip(Cases["crane rail F"](), IfcSchema.Ifc4).Warnings, w => w.Contains("no crane rail profiles"));
            Assert.Contains(RoundTrip(Cases["open cross"](), IfcSchema.Ifc4).Warnings, w => w.Contains("no IfcOpenCrossProfileDef"));
            Assert.Contains(RoundTrip(Cases["I sloped"](), IfcSchema.Ifc2x3).Warnings, w => w.Contains("edge radii or slopes"));
            Assert.Contains(RoundTrip(Cases["shear"](), IfcSchema.Ifc4x3).Warnings, w => w.Contains("cannot shear"));
            Assert.Contains(RoundTrip(Cases["nested composite"](), IfcSchema.Ifc4x3).Warnings, w => w.Contains("one composite profile"));

            // The mirror is written as the operator IFC4 derives for IfcMirroredProfileDef.
            var derived = Assert.IsType<DerivedProfile>(RoundTrip(Cases["mirrored"](), IfcSchema.Ifc2x3).Read);
            Assert.Equal("m", derived.Label);
            AssertAffine(MirroredProfile.Mirror, derived.Operator, 1);
        }

        [Theory]
        [MemberData(nameof(CaseNames))]
        public void Profiles_SavedAsText_ReadBackAsTheyAre(string name)
        {
            var written = Cases[name]();
            var text = IfcBackend.ProfileText.Write(written, out var changes);
            Assert.StartsWith("IfcHopperProfile 1\n", text);
            var read = IfcBackend.ProfileText.Read(text);
            // Only what IFC cannot express changes: shears, nested composites.
            if (name == "shear" || name == "nested composite") Assert.NotEmpty(changes);
            else
            {
                Assert.Empty(changes);
                AssertSameValues(written, read, 1);
            }
            Assert.InRange(OutlineDistance(written, read, 1), 0, 1e-9);
            // Saved again, it reads back the same (the text may number entities differently).
            AssertSameValues(read, IfcBackend.ProfileText.Read(IfcBackend.ProfileText.Write(read, out _)), 1);
        }

        public static IEnumerable<object[]> CaseNames() => Cases.Keys.Select(k => new object[] { k });

        [Fact]
        public void SavedText_OfALaterVersionOrDamaged_IsRefused()
        {
            var text = IfcBackend.ProfileText.Write(new RectangleProfile(1, 2), out _);
            Assert.Throws<FormatException>(() => IfcBackend.ProfileText.Read(text.Replace("IfcHopperProfile 1", "IfcHopperProfile 2")));
            Assert.Throws<FormatException>(() => IfcBackend.ProfileText.Read("rectangle"));
            Assert.Throws<FormatException>(() => IfcBackend.ProfileText.Read(text.Replace(" #", " #999")));
        }

        [Fact]
        public void ProfileTypes_CreateEveryTypeFromItsValues()
        {
            var samples = Cases.Values.Select(c => c()).OfType<ParameterizedProfile>().ToList();
            Assert.All(ProfileType.All, type => Assert.Contains(samples, s => s.GetType() == type.ProfileClass));
            foreach (var sample in samples)
            {
                var type = ProfileType.Of(sample);
                Assert.Same(type, ProfileType.Find(type.IfcClass));
                Assert.Same(type, ProfileType.Find(type.Name.ToLowerInvariant()));
                AssertSameValues(sample, type.Create(type.Values(sample), sample.Position, sample.Name), 1);
                // Nicknames are unique and leave Position and Name free.
                var nicknames = type.Dimensions.Select(d => d.Nickname).Concat(new[] { "P", "N" }).ToList();
                Assert.Equal(nicknames.Count, nicknames.Distinct().Count());
            }
            var i = ProfileType.Find("I");
            Assert.Equal("Overall Width", i.Dimensions[0].DisplayName);
            Assert.Throws<ArgumentException>(() => i.Create(new double?[] { 0.2, 0.4, 0.01, null, null, null, null }));
            Assert.Throws<ArgumentException>(() => i.Create(new double?[] { 0.2, 0.4 }));
            Assert.Throws<ArgumentException>(() => i.Values(new RectangleProfile(1, 1)));
        }

        [Theory]
        [MemberData(nameof(CaseNames))]
        public void Curves_AreTheExactOutline(string name)
        {
            var profile = Cases[name]();
            var curves = profile.Curves();
            Assert.NotEmpty(curves);
            // Faceted again, the curves bound the same area (arcs under scaling and mirrors are B-splines, faceted a little differently).
            if (profile.IsCurve || profile is CompositeProfile) return;
            var area = Math.Abs(new ArbitraryProfile(curves[0], curves.Skip(1)).Regions().Sum(r => Math.Abs(ProfileOutlines.Area(r.Outer)) - r.Holes.Sum(h => Math.Abs(ProfileOutlines.Area(h)))));
            Assert.Equal(Area(profile), area, 3);
        }

        [Fact]
        public void ArcsAsNurbs_StayOnTheirCircle()
        {
            foreach (var sweep in new[] { 0.3, Math.PI / 2, 2.5, -4.0, 2 * Math.PI })
            {
                var arc = new ArcSegment(Rotation(0.4, new[] { 1.0, 2, 0 }), 0.5, 0.5, 0.7, sweep);
                var nurbs = arc.ToNurbs();
                Assert.Equal(arc.StartPoint, nurbs.StartPoint, new Close());
                Assert.Equal(arc.EndPoint, nurbs.EndPoint, new Close());
                for (int i = 0; i <= 50; i++)
                {
                    var p = nurbs.At(nurbs.StartParameter + (nurbs.EndParameter - nurbs.StartParameter) * i / 50);
                    Assert.Equal(0.5, Math.Sqrt((p[0] - 1) * (p[0] - 1) + (p[1] - 2) * (p[1] - 2)), 12);
                }
                var reversed = (NurbsSegment)nurbs.Reversed();
                Assert.Equal(nurbs.EndPoint, reversed.StartPoint, new Close());
                Assert.Equal(nurbs.At(nurbs.StartParameter + 0.3 * (nurbs.EndParameter - nurbs.StartParameter)),
                    reversed.At(reversed.StartParameter + 0.7 * (reversed.EndParameter - reversed.StartParameter)), new Close());
            }
            // A mirror keeps the curve exact: the mirrored arc as a B-spline.
            var mirrored = new CompositeCurve(new[] { new ArcSegment(Affine.Identity, 1, 1, 0, Math.PI / 2) }).Transform(MirroredProfile.Mirror);
            var spline = Assert.IsType<NurbsSegment>(mirrored.Segments.Single());
            Assert.Equal(new[] { 0.0, 1, 0 }, spline.EndPoint, new Close());
            Assert.Throws<ArgumentException>(() => new NurbsSegment(2, new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 } }, new[] { 0.0, 0, 0, 1, 1 }));
            Assert.Throws<ArgumentException>(() => new NurbsSegment(1, new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 } }, new[] { 0.0, 1, 0.5, 1 }));
        }

        [Fact]
        public void NurbsCurves_AreBSplinesFromIfc4_AndPolylinesInIfc2x3()
        {
            WithBuilder(IfcSchema.Ifc4, false, (builder, reader) =>
            {
                var open = (IIfcArbitraryOpenProfileDef)builder.NewProfile(Cases["open NURBS"]());
                var spline = Assert.IsAssignableFrom<IIfcBSplineCurveWithKnots>(((IIfcCompositeCurve)open.Curve).Segments.Cast<IIfcCompositeCurveSegment>().Single().ParentCurve);
                Assert.Equal(new[] { 4, 1, 4 }, spline.KnotMultiplicities.Select(m => (int)(long)m.Value));
                var closed = (IIfcArbitraryClosedProfileDef)builder.NewProfile(Cases["arbitrary with a NURBS"]());
                var parents = ((IIfcCompositeCurve)closed.OuterCurve).Segments.Cast<IIfcCompositeCurveSegment>().Select(s => s.ParentCurve).ToList();
                Assert.IsAssignableFrom<IIfcRationalBSplineCurveWithKnots>(parents[1]);
            });
            Assert.Contains(RoundTrip(Cases["open NURBS"](), IfcSchema.Ifc2x3).Warnings, w => w.Contains("no B-spline curves with knots"));
        }

        [Fact]
        public void NonUniformScales_UseTheNonUniformOperator()
        {
            WithBuilder(IfcSchema.Ifc4x3, false, (builder, reader) =>
            {
                var derived = (IIfcDerivedProfileDef)builder.NewProfile(Cases["derived non-uniform"]());
                var op = Assert.IsAssignableFrom<IIfcCartesianTransformationOperator2DnonUniform>(derived.Operator);
                Assert.Null(op.Scale);
                Assert.Equal(3.0, (double)op.Scale2.Value, 12);
            });
        }

        [Fact]
        public void ZeroRadii_AreLeftUnsetInIfc2x3_AndKeptLater()
        {
            var sharp = new UShapeProfile(0.3, 0.1, 0.01, 0.016, 0, 0);
            var ifc2x3 = Assert.IsType<UShapeProfile>(RoundTrip(sharp, IfcSchema.Ifc2x3).Read);
            Assert.Null(ifc2x3.FilletRadius);
            Assert.Null(ifc2x3.EdgeRadius);
            Assert.Equal(0, Assert.IsType<UShapeProfile>(RoundTrip(sharp, IfcSchema.Ifc4).Read).FilletRadius);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void Curves_UseTheSchemasCurveEntities(IfcSchema schema)
        {
            WithBuilder(schema, false, (builder, reader) =>
            {
                var closed = (IIfcArbitraryClosedProfileDef)builder.NewProfile(new ArbitraryProfile(Slot()));
                var open = (IIfcArbitraryOpenProfileDef)builder.NewProfile(Cases["open"]());
                var hole = ((IIfcArbitraryProfileDefWithVoids)builder.NewProfile(Cases["arbitrary with holes"]())).InnerCurves.First();
                var polygon = (IIfcArbitraryClosedProfileDef)builder.NewProfile(Cases["arbitrary not closed"]());
                Assert.IsAssignableFrom<IIfcCircle>(hole);

                if (schema == IfcSchema.Ifc2x3)
                {
                    var segments = Assert.IsAssignableFrom<IIfcCompositeCurve>(closed.OuterCurve).Segments.Cast<IIfcCompositeCurveSegment>().ToList();
                    Assert.Equal(new[] { "IfcPolyline", "IfcTrimmedCurve", "IfcPolyline", "IfcTrimmedCurve" }, segments.Select(s => s.ParentCurve.ExpressType.Name));
                    Assert.All(segments, s => Assert.Equal(IfcTransitionCode.CONTINUOUS, s.Transition));
                    // The slot's right end has a frame facing −Z but runs counterclockwise in the plane; an arc over the top from left to right runs clockwise.
                    Assert.True(((IIfcTrimmedCurve)segments[1].ParentCurve).SenseAgreement);
                    var over = (IIfcArbitraryOpenProfileDef)builder.NewProfile(new OpenProfile(new CompositeCurve(new[]
                        { ArcSegment.Through(new[] { 0.0, 0, 0 }, new[] { 0.5, 0.5, 0 }, new[] { 1.0, 0, 0 }) })));
                    var overArc = (IIfcTrimmedCurve)Assert.IsAssignableFrom<IIfcCompositeCurve>(over.Curve).Segments.Cast<IIfcCompositeCurveSegment>().Single().ParentCurve;
                    Assert.False(overArc.SenseAgreement);
                    var back = reader.ProfileOf(over).Lines().Single();
                    Assert.True(back.All(q => q[1] >= -1e-12) && back.Any(q => q[1] > 0.49));
                    var openSegments = Assert.IsAssignableFrom<IIfcCompositeCurve>(open.Curve).Segments.Cast<IIfcCompositeCurveSegment>().ToList();
                    Assert.Equal(IfcTransitionCode.DISCONTINUOUS, openSegments.Last().Transition);
                    // Unknown, except in IFC2X3, where xBIM would write an unknown LOGICAL as $, which IFC2X3 refuses.
                    Assert.Equal(schema == IfcSchema.Ifc2x3 ? false : (bool?)null, ((IIfcCompositeCurve)open.Curve).SelfIntersect.Value);
                    Assert.Equal(false, ((IIfcCompositeCurve)closed.OuterCurve).SelfIntersect.Value);
                    // A closed polyline ends on its first point.
                    var points = Assert.IsAssignableFrom<IIfcPolyline>(polygon.OuterCurve).Points.ToList();
                    Assert.Equal(4, points.Count);
                    Assert.Same(points[0], points[3]);
                }
                else
                {
                    var curve = Assert.IsAssignableFrom<IIfcIndexedPolyCurve>(closed.OuterCurve);
                    var segments = curve.Segments.Select(s => (s.GetType().Name, Indices(s))).ToList();
                    Assert.Equal(new[] { "IfcLineIndex", "IfcArcIndex", "IfcLineIndex", "IfcArcIndex" }, segments.Select(s => s.Item1));
                    for (int i = 1; i < segments.Count; i++) Assert.Equal(segments[i - 1].Item2.Last(), segments[i].Item2.First());
                    Assert.Equal(1, segments.Last().Item2.Last());
                    Assert.Equal(6, ((IIfcCartesianPointList2D)curve.Points).CoordList.Count);
                    var polygonCurve = Assert.IsAssignableFrom<IIfcIndexedPolyCurve>(polygon.OuterCurve);
                    Assert.Equal(new[] { 1, 2, 3, 1 }, Indices(polygonCurve.Segments.Single()));
                }
            });
        }

        [Fact]
        public void Profiles_AreWrittenOncePerValue_ButTwiceInOneComposite()
        {
            WithBuilder(IfcSchema.Ifc4x3, false, (builder, reader) =>
            {
                var angle = new LShapeProfile(0.1, null, 0.01);
                Assert.Same(builder.NewProfile(angle), builder.NewProfile(angle));
                var twice = (IIfcCompositeProfileDef)builder.NewProfile(new CompositeProfile(new Profile[] { angle, angle }));
                Assert.Equal(2, twice.Profiles.Distinct().Count());
                Assert.Contains(builder.NewProfile(angle), twice.Profiles);
            });
        }

        [Fact]
        public void CurvesOutOfThePlane_AreRefused()
        {
            WithBuilder(IfcSchema.Ifc4x3, false, (builder, reader) =>
                Assert.Throws<ArgumentException>(() => builder.NewProfile(new OpenProfile(Curve(new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0.5 })))));
        }

        // ---- Helpers ----

        private static (Profile Read, IReadOnlyList<string> Warnings) RoundTrip(Profile profile, IfcSchema schema, bool millimetres = false)
        {
            Profile read = null;
            IReadOnlyList<string> warnings = null;
            WithBuilder(schema, millimetres, (builder, reader) =>
            {
                read = reader.ProfileOf(builder.NewProfile(profile));
                warnings = builder.Warnings;
            });
            return (read, warnings);
        }

        /// <summary>A builder on a written file of <paramref name="schema"/> (in millimetres and degrees, or metres and radians) and a reader of it.</summary>
        private static void WithBuilder(IfcSchema schema, bool millimetres, Action<XbimEntityBuilder, XbimGeometryReader> test)
        {
            var units = millimetres ? new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") } : new Units();
            using (var ifc = MemoryModel.OpenRead(GeometryTests.Write(new Element("E"), units, schema)))
            using (var txn = ifc.BeginTransaction("profiles"))
            {
                Assert.Equal(schema, XbimIfcWriter.SchemaOf(ifc));
                test(new XbimEntityBuilder(ifc, new XbimSchemaInfo(), millimetres ? 1000 : 1, null, units), Reader(ifc));
                txn.Commit();
            }
        }

        /// <summary>
        /// The same type and the same values: lengths times <paramref name="scale"/> (the reader keeps file units), angles in radians,
        /// curves by their outlines, positions with null as the identity (IFC2X3 always writes one).
        /// </summary>
        private static void AssertSameValues(Profile expected, Profile actual, double scale)
        {
            Assert.Equal(expected.GetType(), actual.GetType());
            Assert.Equal(expected.Name, actual.Name);
            foreach (var property in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                object a = property.GetValue(expected), b = property.GetValue(actual);
                var isAngle = property.Name.Contains("Slope");
                switch (a)
                {
                    case double d: Assert.Equal(isAngle ? d : d * scale, (double)b, 9); break;
                    case bool flag: Assert.Equal(flag, (bool)b); break;
                    case string text: Assert.Equal(text, (string)b); break;
                    case Profile parent: AssertSameValues(parent, (Profile)b, scale); break;
                    case IReadOnlyList<Profile> parts:
                        var others = (IReadOnlyList<Profile>)b;
                        Assert.Equal(parts.Count, others.Count);
                        for (int i = 0; i < parts.Count; i++) AssertSameValues(parts[i], others[i], scale);
                        break;
                    case IReadOnlyList<double> values:
                        Assert.Equal(values.Select(v => isAngle ? v : v * scale), (IReadOnlyList<double>)b, new Close());
                        break;
                    case IReadOnlyList<string> tags: Assert.Equal(tags, (IReadOnlyList<string>)b); break;
                    case Affine transform: AssertAffine(transform, (Affine)b ?? Affine.Identity, scale); break;
                    case null when property.PropertyType == typeof(Affine): if (b != null) AssertAffine(Affine.Identity, (Affine)b, scale); break;
                    case null: Assert.Null(b); break;
                    case CompositeCurve _:
                    case IReadOnlyList<CompositeCurve> _:
                        break; // compared through the outline
                    default: throw new NotSupportedException($"{property.Name}: {a.GetType().Name}");
                }
            }
        }

        private static void AssertAffine(Affine expected, Affine actual, double scale)
        {
            Assert.Equal(expected.Origin.Select(v => v * scale), actual.Origin, new Close());
            Assert.Equal(expected.X, actual.X, new Close());
            Assert.Equal(expected.Y, actual.Y, new Close());
        }

        private sealed class Close : IEqualityComparer<double>
        {
            public bool Equals(double x, double y) => Math.Abs(x - y) <= 1e-9 * Math.Max(1, Math.Abs(x));
            public int GetHashCode(double value) => 0;
        }

        /// <summary>The farthest either outline (areas and curves) lies from the other, in metres.</summary>
        private static double OutlineDistance(Profile written, Profile read, double scale)
        {
            List<double[]> Lines(Profile p, double s) =>
                Segments(p).Concat(p.Lines().SelectMany(l => l.Zip(l.Skip(1), (a, b) => new[] { a[0], a[1], b[0], b[1] })))
                    .Select(x => x.Select(c => c / s).ToArray()).ToList();
            List<double[]> ours = Lines(written, 1), theirs = Lines(read, scale);
            return Math.Max(Farthest(ours, theirs), Farthest(theirs, ours));
        }
    }
}
