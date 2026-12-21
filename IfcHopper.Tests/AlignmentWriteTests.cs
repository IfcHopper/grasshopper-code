using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common.Enumerations;
using Xbim.Common.ExpressValidation;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.MeasureResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>
    /// Alignments created from layouts, written and read back. The reader takes the line from the curves in the file and warns when they differ from
    /// the layouts in the file, so a written file is checked in both forms.
    /// </summary>
    public class AlignmentWriteTests
    {
        private static readonly string Fixture = TestFiles.PublicFixture("linear-placement-of-signal.ifc");

        /// <summary>
        /// The curve in a file gives the tilt at the ends of a transition as an angle, the layout as its sine. Between the ends they differ by up to
        /// 0.385·θ³/6: 3.3e-5 for the 120 mm cant used here, or 0.025 mm at the rails.
        /// </summary>
        private const double TiltTolerance = 4e-5;

        internal static HorizontalLayout Curves(double x = 0, double y = 0) => HorizontalLayout.Create(x, y, 0.4, new[]
        {
            ("LINE", 120.0, 0.0, 0.0), ("CLOTHOID", 60, 0, 400), ("CIRCULARARC", 150, 400, 400), ("BLOSSCURVE", 60, 400, 0),
            ("LINE", 50, 0, 0), ("COSINECURVE", 70, 0, -300), ("CIRCULARARC", 90, -300, -300), ("SINECURVE", 80, -300, 0), ("LINE", 40, 0, 0),
        });

        internal static VerticalLayout Profile() => VerticalLayout.Create(0, 250, new[]
        {
            ("CONSTANTGRADIENT", 200.0, 0.01, 0.01), ("PARABOLICARC", 100, 0.01, -0.02), ("CONSTANTGRADIENT", 120, -0.02, -0.02),
            ("CIRCULARARC", 80, -0.02, 0.015), ("CONSTANTGRADIENT", 220, 0.015, 0.015),
        });

        internal static CantLayout Cant() => CantLayout.Create(0, 1.5, new[]
        {
            ("CONSTANTCANT", 120.0, 0.0, 0.0, 0.0, 0.0), ("LINEARTRANSITION", 60, 0, 0, 0, 0.12), ("CONSTANTCANT", 150, 0, 0, 0.12, 0.12),
            ("BLOSSCURVE", 60, 0, 0, 0.12, 0), ("CONSTANTCANT", 50, 0, 0, 0, 0), ("COSINECURVE", 70, 0, 0.05, 0, -0.05),
            ("CONSTANTCANT", 90, 0.05, 0.05, -0.05, -0.05), ("SINECURVE", 80, 0.05, 0, -0.05, 0), ("CONSTANTCANT", 40, 0, 0, 0, 0),
        });

        [Theory]
        [InlineData("m", "rad", 0)]
        [InlineData("mm", "deg", 0)]
        [InlineData("m", "deg", 2600000)]
        [InlineData("mm", "rad", 2600000)]
        public void Alignment_IsReadBackAsWritten(string length, string angle, double offset)
        {
            var alignment = new Alignment("Track", Curves(offset, offset / 2), Profile(), Cant()) { Description = "Main track", Placement = new Placement(new[] { 5.0, 6, 7 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 }) };
            alignment.SetType("Railway");
            alignment.PropertySets.Add(new PropertySet("Extra"));
            ((PropertySet)alignment.PropertySets[0]).Add("Speed", 160L);
            alignment.AddStartStation(1200.5);
            Assert.Empty(alignment.PathWarnings);

            var path = Write(alignment, length, angle);
            var read = Assert.Single(IfcBackend.Reader.Read(path).Project.Alignments);

            Assert.Equal(("Track", "Main track", "Railway", alignment.GlobalId), (read.Name, read.Description, read.ObjectType, read.GlobalId));
            Assert.Equal(160L, ((PropertySet)read.PropertySets.Single())["Speed"].Value);
            Assert.Empty(read.PathWarnings);
            // Large coordinates leave fewer digits.
            var tolerance = offset == 0 ? 1e-6 : 1e-5;
            AssertSameLine(alignment.Path, read.Path, tolerance);
            AssertSameLayout(alignment.Horizontal.Segments, read.Horizontal.Segments, tolerance, s => new[] { s.StartX, s.StartY, s.StartDirection, s.StartRadius, s.EndRadius });
            AssertSameLayout(alignment.Vertical.Segments, read.Vertical.Segments, 1e-6, s => new[] { s.StartHeight, s.StartGradient, s.EndGradient, s.Radius ?? 0 });
            AssertSameLayout(alignment.Cant.Segments, read.Cant.Segments, 1e-9, s => new[] { s.StartLeft, s.EndLeft, s.StartRight, s.EndRight });
            Assert.Equal(1.5, read.Cant.RailHeadDistance, 1e-12);

            var station = Assert.Single(read.Referents);
            Assert.Equal(("Start", "STATION"), (station.Name, station.PredefinedType));
            Assert.Equal(0, station.DistanceAlong.Value, 1e-12);
            Assert.Equal(1200.5, station.Station.Value, 1e-9);
            // Referents stand on the line without cant.
            AssertClose(LinearPlacement.Place(alignment, 0).Origin, station.Placement.Origin, tolerance);
        }

        /// <summary>Referents are written in the order of their distance, the start station first, with their station, offsets and properties.</summary>
        [Theory]
        [InlineData("m")]
        [InlineData("mm")]
        public void Referents_AreWrittenInOrder(string length)
        {
            var alignment = new Alignment("Track", Curves(), Profile(), Cant());
            var jump = new Referent("Jump", 300.5) { IdSeed = "b" };
            Assert.True(jump.SetType("station"));
            var stationing = new PropertySet("Pset_Stationing");
            stationing.Add("IncomingStation", 1300.5);
            jump.PropertySets.Add(stationing);
            jump.SetStation(2000);
            var bridge = new Referent("Bridge", 100) { IdSeed = "a", Description = "East abutment" };
            Assert.False(bridge.SetType("Abutment"));
            alignment.AddReferents(new[] { jump, bridge });
            alignment.AddStartStation(1000);
            Assert.Null(jump.GlobalId);
            Assert.Null(stationing["Station"]);

            var read = Assert.Single(IfcBackend.Reader.Read(Write(alignment, length)).Project.Alignments);
            Assert.Equal(new[] { ("Start", "STATION", null), ("Bridge", "USERDEFINED", "Abutment"), ("Jump", "STATION", null) }, read.Referents.Select(r => (r.Name, r.PredefinedType, r.ObjectType)));
            AssertClose(new[] { 0, 100, 300.5 }, read.Referents.Select(r => r.DistanceAlong.Value).ToArray(), 1e-9);
            Assert.Equal(new double?[] { 1000, null, 2000 }, read.Referents.Select(r => r.Station.HasValue ? Math.Round(r.Station.Value, 6) : (double?)null));
            Assert.Equal(1300.5, (double)read.Referents[2].PropertySets.OfType<PropertySet>().Single()["IncomingStation"].Value, 1e-9);
            Assert.Equal("East abutment", read.Referents[1].Description);
            Assert.Equal(alignment.Referents.Skip(1).Select(r => r.GlobalId), read.Referents.Skip(1).Select(r => r.GlobalId));
            foreach (var referent in read.Referents) AssertSame(LinearPlacement.Place(alignment, referent.DistanceAlong.Value), referent.Placement, 1e-6);
        }

        /// <summary>One referent can be used in several alignments: each gets its own with a stable id. Referents of a file keep their values.</summary>
        [Fact]
        public void Referents_CanBeUsedInSeveralAlignments()
        {
            Alignment Create(string id, params Referent[] referents)
            {
                var alignment = new Alignment("A", Curves()) { GlobalId = GlobalIds.FromSeed(id) };
                alignment.AddReferents(referents);
                return alignment;
            }
            var shared = new Referent("km 1", 100) { IdSeed = "x" };
            Alignment first = Create("1", shared), second = Create("2", shared);
            Assert.NotEqual(first.Referents[0].GlobalId, second.Referents[0].GlobalId);
            Assert.Equal(first.Referents[0].GlobalId, Create("1", shared).Referents[0].GlobalId);
            Assert.Equal(first.GlobalId, first.Referents[0].Placement.Linear.AlignmentId);
            Assert.Null(shared.Placement);

            var given = new Referent("km 2", 200) { GlobalId = GlobalIds.New() };
            Assert.Equal(given.GlobalId, Create("1", given).Referents[0].GlobalId);

            var source = IfcBackend.Reader.Read(Fixture).Project.Alignments[0];
            var copy = new Alignment("Copy", source.Horizontal, source.Vertical, source.Cant);
            copy.AddReferents(source.Referents);
            // The file lists its end station second.
            var sorted = source.Referents.OrderBy(r => r.DistanceAlong).ToList();
            Assert.Equal(sorted.Select(r => (r.Name, r.Station)), copy.Referents.Select(r => (r.Name, r.Station)));
            Assert.Empty(source.Referents.Select(r => r.GlobalId).Intersect(copy.Referents.Select(r => r.GlobalId)));
            var read = IfcBackend.Reader.Read(Write(copy)).Project.Alignments[0];
            for (int i = 0; i < sorted.Count; i++) AssertClose(sorted[i].Placement.Origin, read.Referents[i].Placement.Origin, 0.001);
        }

        [Fact]
        public void UnusableReferents_AreRefused()
        {
            var alignment = new Alignment("A", Curves());
            var referent = new Referent("km 1", 100) { IdSeed = "x" };
            Assert.Contains("used twice", Assert.Throws<ArgumentException>(() => alignment.AddReferents(new[] { referent, referent })).Message);
            Assert.Contains("no distance", Assert.Throws<ArgumentException>(() => alignment.AddReferents(new[] { new Referent("Free") })).Message);
            Assert.Empty(alignment.Referents);
            Assert.Throws<ArgumentException>(() => new Referent("A", double.NaN));
            Assert.Throws<ArgumentException>(() => referent.SetStation(double.PositiveInfinity));
        }

        /// <summary>The rules of IFC for nesting, closing segments, representations and transition codes.</summary>
        [Fact]
        public void File_FollowsTheStructureOfTheSpecification()
        {
            var alignment = new Alignment("Track", Curves(), Profile(), Cant());
            alignment.AddStartStation(0);
            var path = Write(alignment);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var entity = ifc.Instances.OfType<IfcAlignment>().Single();
                Assert.IsType<IfcProject>(entity.Decomposes.Single().RelatingObject);
                Assert.DoesNotContain(ifc.Instances.OfType<IfcRelContainedInSpatialStructure>(), r => r.RelatedElements.Contains(entity));

                var nested = entity.IsNestedBy.Single(r => r.RelatedObjects.Any(o => o is IfcAlignmentHorizontal)).RelatedObjects.ToList();
                Assert.Equal(new[] { typeof(IfcAlignmentHorizontal), typeof(IfcAlignmentVertical), typeof(IfcAlignmentCant) }, nested.Select(n => n.GetType()));
                Assert.Equal(new[] { 10, 6, 10 }, nested.Select(n => n.IsNestedBy.Single().RelatedObjects.Count));
                Assert.Equal(new[] { 0.0, 0, 0 }, nested.Select(n => Length(((IfcAlignmentSegment)n.IsNestedBy.Single().RelatedObjects.Last()).DesignParameters)));

                var representations = entity.Representation.Representations.ToDictionary(r => (string)r.RepresentationIdentifier);
                Assert.Equal(("Curve3D", "Curve2D"), ((string)representations["Axis"].RepresentationType, (string)representations["FootPrint"].RepresentationType));
                var cant = Assert.IsType<IfcSegmentedReferenceCurve>(representations["Axis"].Items.Single());
                var gradient = Assert.IsType<IfcGradientCurve>(cant.BaseCurve);
                Assert.Same(gradient.BaseCurve, representations["FootPrint"].Items.Single());
                var curves = new[] { (IfcCompositeCurve)gradient.BaseCurve, gradient, cant };
                for (int i = 0; i < curves.Length; i++)
                {
                    var segments = curves[i].Segments.Cast<IfcCurveSegment>().ToList();
                    Assert.Equal(0.0, (double)(IfcLengthMeasure)segments.Last().SegmentLength);
                    Assert.Equal(IfcTransitionCode.DISCONTINUOUS, segments.Last().Transition);
                    // Every segment shows the curve segment that belongs to it.
                    Assert.Equal(segments, nested[i].IsNestedBy.Single().RelatedObjects.Cast<IfcAlignmentSegment>()
                        .Select(s => s.Representation.Representations.Single()).Select(r =>
                        {
                            Assert.Equal(("Axis", "Segment"), ((string)r.RepresentationIdentifier, (string)r.RepresentationType));
                            return (IfcCurveSegment)r.Items.Single();
                        }));
                    Assert.DoesNotContain(segments.Take(segments.Count - 1), s => s.Transition == IfcTransitionCode.DISCONTINUOUS);
                }
                Assert.All(curves[0].Segments.Cast<IfcCurveSegment>().Take(8), s => Assert.Equal(IfcTransitionCode.CONTSAMEGRADIENTSAMECURVATURE, s.Transition));
                Assert.Equal(IfcTransitionCode.CONTSAMEGRADIENT, curves[1].Segments[0].Transition);
                // Right turns run backwards along the circle.
                Assert.Equal(new[] { 150.0, -90 }, curves[0].Segments.Cast<IfcCurveSegment>().Where(s => s.ParentCurve is IfcCircle).Select(s => (double)(IfcLengthMeasure)s.SegmentLength));

                var referent = ifc.Instances.OfType<IfcReferent>().Single();
                Assert.Same(entity, referent.Nests.Single().RelatingObject);
                Assert.NotNull(((IfcLinearPlacement)referent.ObjectPlacement).CartesianPosition);
            }
        }

        /// <summary>Mandatory attributes, cardinalities and inverse attributes of the schema. xBIM has no WHERE rules for IFC4X3.</summary>
        [Fact]
        public void File_IsValidByTheSchema()
        {
            var alignment = new Alignment("Track", Curves(), Profile(), Cant());
            alignment.AddStartStation(0);
            var (project, _) = ProjectWithObject(alignment);
            using (var ifc = MemoryModel.OpenRead(Write(project)))
            {
                var validator = new Validator { ValidateLevel = ValidationFlags.All, CreateEntityHierarchy = true };
                var results = validator.Validate(ifc).ToList();
                Assert.True(results.Count == 0, string.Join(Environment.NewLine, results.Select(r => r.Report()).Take(20)));

                // The validator does find a missing attribute.
                using (ifc.BeginTransaction("Break"))
                {
                    ifc.Instances.OfType<IfcCircle>().First().Position = null;
                    Assert.Single(validator.Validate(ifc));
                }
            }
        }

        public static IEnumerable<object[]> Transitions() =>
            from type in new[] { "CLOTHOID", "CUBIC", "HELMERTCURVE", "BLOSSCURVE", "COSINECURVE", "SINECURVE" }
            from radii in new[] { (0.0, 300.0), (0, -300), (300, 0), (-300, 0), (300, 500), (-500, -300), (400, -400), (-300, 900) }
            select new object[] { type, radii.Item1, radii.Item2 };

        /// <summary>Each transition in the file against the curvature formulas of the specification, integrated independently.</summary>
        [Theory]
        [MemberData(nameof(Transitions))]
        public void Transition_HasTheCurvatureOfItsType(string type, double start, double end)
        {
            const double length = 80;
            var alignment = new Alignment("T", HorizontalLayout.Create(10, 20, Math.PI / 6, new[] { (type, length, start, end) }));
            var read = IfcBackend.Reader.Read(Write(alignment, "mm")).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            Assert.Equal((type, 1), (read.Horizontal.Segments[0].Type, read.Horizontal.Segments.Count));
            AssertSameLine(alignment.Path, read.Path, 1e-6);
            // A cubic only approximates its curvature formula.
            if (type == "CUBIC") return;

            double k0 = start == 0 ? 0 : 1 / start, change = (end == 0 ? 0 : 1 / end) - k0;
            foreach (var distance in new[] { 20.0, 40, 80 })
            {
                const int steps = 20000;
                double h = distance / steps, x = 10, y = 20, heading = Math.PI / 6;
                for (int i = 0; i < steps; i++)
                {
                    var turn = (k0 + change * Share(type, (i + 0.5) * h / length)) * h;
                    x += h * Math.Cos(heading + turn / 2);
                    y += h * Math.Sin(heading + turn / 2);
                    heading += turn;
                }
                var placement = read.Path.PlacementAt(distance);
                AssertClose(new[] { x, y, 0 }, placement.Origin, 1e-6);
                AssertClose(new[] { Math.Cos(heading), Math.Sin(heading), 0 }, placement.XAxis, 1e-8);
            }
        }

        private static double Share(string type, double x) =>
            type == "HELMERTCURVE" ? (x < 0.5 ? 2 * x * x : 1 - 2 * (1 - x) * (1 - x))
            : type == "VIENNESEBEND" ? x * x * x * x * (35 - 84 * x + 70 * x * x - 20 * x * x * x)
            : type == "BLOSSCURVE" ? 3 * x * x - 2 * x * x * x : type == "COSINECURVE" ? (1 - Math.Cos(Math.PI * x)) / 2
            : type == "SINECURVE" ? x - Math.Sin(2 * Math.PI * x) / (2 * Math.PI) : x;

        [Theory]
        [InlineData("CIRCULARARC", 0.02, -0.03)]
        [InlineData("CIRCULARARC", -0.3, 0.4)]
        [InlineData("PARABOLICARC", 0.02, -0.03)]
        [InlineData("PARABOLICARC", -0.3, 0.4)]
        public void VerticalCurve_JoinsItsGradients(string type, double start, double end)
        {
            var vertical = VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 50.0, start, start), (type, 60, start, end), ("CONSTANTGRADIENT", 40, end, end) });
            var curve = vertical.Segments[1];
            Assert.Equal(Math.Sign(end - start), Math.Sign(curve.Radius.Value));
            Assert.Equal(end, VerticalLayout.EndGradient(type, 60, start, curve.Radius.Value), 1e-12);

            var alignment = new Alignment("V", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 150.0, 0.0, 0.0) }), vertical);
            var read = IfcBackend.Reader.Read(Write(alignment, "mm")).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            AssertSameLine(alignment.Path, read.Path, 1e-6);
            // The middle of a parabola is at a quarter of the change in gradient above the start tangent; a circle has its radius everywhere.
            var middle = read.Path.PlacementAt(80).Origin[2];
            if (type == "PARABOLICARC") Assert.Equal(10 + 80 * start + 30 * (end - start) / 4, middle, 1e-6);
            else
            {
                double angle = Math.Atan(start), radius = curve.Radius.Value, centreX = 50 - radius * Math.Sin(angle), centreZ = 10 + 50 * start + radius * Math.Cos(angle);
                Assert.Equal(Math.Abs(radius), Math.Sqrt((80 - centreX) * (80 - centreX) + (middle - centreZ) * (middle - centreZ)), 1e-6);
            }
            Assert.Equal(vertical.Segments[2].StartHeight + 40 * end, read.Path.PlacementAt(150).Origin[2], 1e-6);
        }

        public static IEnumerable<object[]> Cants() =>
            from type in new[] { "LINEARTRANSITION", "HELMERTCURVE", "BLOSSCURVE", "COSINECURVE", "SINECURVE", "VIENNESEBEND" }
            from rails in new[] { (0.0, 0.0, 0.0, 0.1), (0.1, 0, 0, 0), (-0.05, 0.05, 0.05, -0.05), (0.02, 0.06, 0.12, 0.03), (0.03, 0.09, 0.03, 0.09), (0.04, 0.04, 0.1, 0.1) }
            select new object[] { type, rails.Item1, rails.Item2, rails.Item3, rails.Item4 };

        /// <summary>The height and tilt of the rails in the file against the formulas of the specification, for rails that move alone, together or apart.</summary>
        [Theory]
        [MemberData(nameof(Cants))]
        public void CantTransition_MovesBothRails(string type, double startLeft, double endLeft, double startRight, double endRight)
        {
            const double rail = 1.5, length = 60;
            var alignment = new Alignment("C", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }), VerticalLayout.Create(0, 0, new[] { ("CONSTANTGRADIENT", 100.0, 0.0, 0.0) }),
                CantLayout.Create(0, rail, new[] { (type, length, startLeft, endLeft, startRight, endRight), ("CONSTANTCANT", 40, endLeft, endLeft, endRight, endRight) }));
            var read = IfcBackend.Reader.Read(Write(alignment, "mm")).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            foreach (var distance in new[] { 0.0, 15, 37, 60, 90 })
            {
                var share = Share(type == "LINEARTRANSITION" ? "CLOTHOID" : type, Math.Min(1, distance / length));
                double left = startLeft + share * (endLeft - startLeft), right = startRight + share * (endRight - startRight);
                // Y points to the left and down when the right rail is higher.
                var placement = read.Path.PlacementAt(distance);
                Assert.Equal((left + right) / 2, placement.Origin[2], 1e-9);
                Assert.Equal(-(right - left) / rail, placement.YAxis[2], TiltTolerance);
            }
        }

        /// <summary>The fixture's layouts, written as a new alignment, give the line that the fixture has.</summary>
        [Fact]
        public void LayoutsOfTheFixture_GiveItsCurve()
        {
            var source = IfcBackend.Reader.Read(Fixture).Project.Alignments[0];
            var copy = new Alignment("Copy", source.Horizontal, source.Vertical, source.Cant);
            var read = IfcBackend.Reader.Read(Write(copy)).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            AssertSameLine(source.Path, read.Path, 0.001);
        }

        /// <summary>An alignment read from a file keeps its referents and properties in a new file.</summary>
        [Fact]
        public void AlignmentReadFromAFile_IsWrittenToANewFile()
        {
            var source = IfcBackend.Reader.Read(Fixture).Project.Alignments[0];
            var read = IfcBackend.Reader.Read(Write(source, "mm")).Project.Alignments[0];
            Assert.Equal((source.GlobalId, source.Name, source.ObjectType), (read.GlobalId, read.Name, read.ObjectType));
            AssertSameLine(source.Path, read.Path, 0.001);
            Assert.Equal(source.Referents.Select(r => (r.GlobalId, r.Name, r.PredefinedType)), read.Referents.Select(r => (r.GlobalId, r.Name, r.PredefinedType)));
            for (int i = 0; i < source.Referents.Count; i++)
            {
                Assert.Equal(source.Referents[i].DistanceAlong.Value, read.Referents[i].DistanceAlong.Value, 1e-6);
                Assert.Equal(source.Referents[i].Station ?? -1, read.Referents[i].Station ?? -1, 1e-6);
                AssertClose(source.Referents[i].Placement.Origin, read.Referents[i].Placement.Origin, 0.001);
            }
        }

        [Fact]
        public void PlanOnly_HasOneRepresentation()
        {
            var path = Write(new Alignment("Plan", Curves()));
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = Assert.Single(ifc.Instances.OfType<IfcAlignment>().Single().Representation.Representations);
                Assert.Equal(("Axis", "Curve2D"), ((string)representation.RepresentationIdentifier, (string)representation.RepresentationType));
                Assert.IsType<IfcCompositeCurve>(representation.Items.Single());
            }
            var read = IfcBackend.Reader.Read(path).Project.Alignments[0];
            Assert.Null(read.Vertical);
            Assert.Null(read.Cant);
            Assert.False(read.Path.HasCant);
        }

        [Theory]
        [InlineData("m")]
        [InlineData("mm")]
        public void ObjectsInTheSameNewFile_StayOnTheAlignment(string length)
        {
            var alignment = new Alignment("Track", Curves(), Profile(), Cant());
            Placement upright = LinearPlacement.Place(alignment, 200, 3, 1), tilted = LinearPlacement.Place(alignment, 200, followCant: true);
            var project = NewProject(length);
            var site = new Site("Site");
            site.Elements.Add(new Element("Signal", "IfcSignal") { Placement = upright });
            site.Elements.Add(new Element("Sleeper", "IfcTrackElement") { Placement = tilted });
            site.Elements.Add(new Element("Hut", "IfcBuildingElementProxy") { Placement = Placement.Translation(1, 2, 3) });
            project.Sites.Add(site);
            project.Alignments.Add(alignment);
            var path = Write(project);

            var read = IfcBackend.Reader.Read(path).Project;
            var elements = read.Sites[0].Elements.ToDictionary(e => e.Name);
            AssertSame(upright, elements["Signal"].Placement, 1e-6);
            AssertSame(tilted, elements["Sleeper"].Placement, 1e-6);
            Assert.Equal((200.0, 3.0, 1.0, false), Rounded(elements["Signal"].Placement.Linear));
            Assert.Equal((200.0, 0.0, 0.0, true), Rounded(elements["Sleeper"].Placement.Linear));
            Assert.Same(read.Alignments[0], elements["Signal"].Placement.Linear.Alignment);
            Assert.Null(elements["Hut"].Placement.Linear);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var positions = Assert.Single(ifc.Instances.OfType<IfcRelPositions>());
                Assert.IsType<IfcAlignment>(positions.RelatingPositioningElement);
                Assert.Equal(new[] { "Signal", "Sleeper" }, positions.RelatedProducts.Select(p => (string)p.Name).OrderBy(n => n));
            }
        }

        private static (double, double, double, bool) Rounded(LinearPlacement linear) =>
            (Math.Round(linear.DistanceAlong, 6), Math.Round(linear.OffsetLateral, 6), Math.Round(linear.OffsetVertical, 6), linear.FollowsCant);

        /// <summary>The file's own alignment keeps its entities, and an object moves to the new one although its site comes first.</summary>
        [Fact]
        public void NewAlignment_IsAddedToAnExistingFile()
        {
            var model = IfcBackend.Reader.Read(Fixture);
            var project = (Project)model.Project.Copy();
            var alignment = new Alignment("Siding", Curves(), Profile());
            project.Sites[0] = (Site)project.Sites[0].Copy();
            project.Sites[0].Facilities[0] = (Facility)project.Sites[0].Facilities[0].Copy();
            var signal = project.Sites[0].Facilities[0].Elements[0] = (Element)project.Sites[0].Facilities[0].Elements[0].Copy();
            var target = LinearPlacement.Place(alignment, 100, 2);
            signal.MoveGeometry(signal.Placement, target);
            signal.Placement = target;
            project.Alignments.Add(alignment);
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project) { SourcePath = model.SourcePath }, path));

            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Equal(new[] { "Siding", "Track alignment" }, read.Alignments.Select(a => a.Name).OrderBy(n => n));
            var added = read.Alignments.Single(a => a.Name == "Siding");
            Assert.Empty(added.PathWarnings);
            AssertSameLine(alignment.Path, added.Path, 1e-6);
            var moved = TestModel.Descendants(read).OfType<Element>().Single(e => e.GlobalId == signal.GlobalId);
            Assert.Same(added, moved.Placement.Linear.Alignment);
            AssertSame(target, moved.Placement, 1e-6);
            using (MemoryModel before = MemoryModel.OpenRead(Fixture), after = MemoryModel.OpenRead(path))
            {
                var label = before.Instances.OfType<IfcAlignment>().Single().EntityLabel;
                Assert.Equal("Track alignment", (string)((IfcAlignment)after.Instances[label]).Name);
                Assert.Equal(2, after.Instances.OfType<IfcRelPositions>().Count());
                Assert.Single(after.Instances.OfType<IfcRelAggregates>(), r => r.RelatingObject is IfcProject && r.RelatedObjects.Any(o => (string)o.Name == "Siding"));
            }
        }

        /// <summary>IFC4 and IFC2X3 have no alignments: they are left out and the objects keep their position.</summary>
        [Theory]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc2x3)]
        public void OlderSchemas_LeaveTheAlignmentOut(IfcSchema schema)
        {
            var (project, target) = ProjectWithObject(new Alignment("Track", Curves(), Profile()));
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(project), path, schema);
            Assert.Contains(warnings, w => w.StartsWith("Alignments are not written"));
            Assert.Contains(warnings, w => w.Contains("fixed position"));
            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Empty(read.Alignments);
            AssertSame(target, read.Sites[0].Elements[0].Placement, 1e-9);
        }

        /// <summary>Alignments without a horizontal layout, also a child alignment that was not given to a parent, are left out.</summary>
        [Fact]
        public void AlignmentsWithoutAHorizontalLayout_AreLeftOut()
        {
            var (project, target) = ProjectWithObject(new Alignment("Track", Curves()));
            project.Alignments.Add(new Alignment("Empty"));
            project.Alignments.Add(new Alignment("Child", ChildProfile()));
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(new IfcHopperModel(project), path);
            Assert.Contains(warnings, w => w.Contains("'Empty' is not written") && w.Contains("no horizontal layout"));
            Assert.Contains(warnings, w => w.Contains("'Child' is not written") && w.Contains("no horizontal layout"));
            Assert.Equal(2, warnings.Count);
            var read = IfcBackend.Reader.Read(path).Project;
            Assert.Equal("Track", Assert.Single(read.Alignments).Name);
            AssertSame(target, read.Sites[0].Elements[0].Placement, 1e-9);
        }

        [Fact]
        public void ObjectOnAnAlignmentOutsideTheModel_IsRefused()
        {
            var (project, _) = ProjectWithObject(new Alignment("Track", Curves()));
            project.Alignments.Clear();
            var error = Assert.Throws<ArgumentException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), TestFiles.NewPath()));
            Assert.Contains("'Track'", error.Message);
        }

        [Fact]
        public void WritingTwice_GivesTheSameIds()
        {
            var alignment = new Alignment("Track", Curves(), Profile(), Cant());
            alignment.AddStartStation(10);
            string[] Ids()
            {
                using (var ifc = MemoryModel.OpenRead(Write(alignment)))
                    return ifc.Instances.OfType<IfcObjectDefinition>().Where(o => !(o is IfcProject)).Select(o => (string)o.GlobalId).OrderBy(i => i, StringComparer.Ordinal).ToArray();
            }
            Assert.Equal(Ids(), Ids());
        }

        [Fact]
        public void Line_FollowsThePlacement()
        {
            var alignment = new Alignment("Track", Curves(), Profile());
            var start = alignment.Path.PlacementAt(30).Origin;
            var copy = (Alignment)alignment.Copy();
            copy.Placement = Placement.Translation(100, 0, 5);
            AssertClose(new[] { start[0] + 100, start[1], start[2] + 5 }, copy.Path.PlacementAt(30).Origin, 1e-9);
            AssertClose(start, alignment.Path.PlacementAt(30).Origin, 1e-12);
            copy.Placement = null;
            AssertClose(start, copy.Path.PlacementAt(30).Origin, 1e-12);
        }

        [Theory]
        [InlineData("LINE", 10, 0, 100, "Segment 1: A line")]
        [InlineData("CIRCULARARC", 10, 0, 0, "Segment 1: A circular arc")]
        [InlineData("CIRCULARARC", 10, 100, 200, "Segment 1: A circular arc")]
        [InlineData("CLOTHOID", 10, 100, 100, "Segment 1: A transition")]
        [InlineData("CLOTHOID", 0, 0, 100, "Segment 1: The length")]
        [InlineData("CLOTHOID", double.NaN, 0, 100, "Segment 1: All values")]
        [InlineData("VIENNESEBEND", 10, 0, 100, "Segment 1: A Viennese bend")]
        public void InvalidHorizontalSegments_AreNamed(string type, double length, double start, double end, string message) =>
            Assert.StartsWith(message, Assert.Throws<ArgumentException>(() => HorizontalLayout.Create(0, 0, 0, new[] { ("line", 5.0, 0.0, 0.0), (type, length, start, end) })).Message);

        [Theory]
        [InlineData("CONSTANTGRADIENT", 0.01, 0.02, "Segment 0: A constant gradient")]
        [InlineData("PARABOLICARC", 0.01, 0.01, "Segment 0: A vertical curve")]
        [InlineData("CLOTHOID", 0.01, 0.02, "Segment 0: A vertical clothoid")]
        public void InvalidVerticalSegments_AreNamed(string type, double start, double end, string message) =>
            Assert.StartsWith(message, Assert.Throws<ArgumentException>(() => VerticalLayout.Create(0, 0, new[] { (type, 10.0, start, end) })).Message);

        [Fact]
        public void InvalidCombinations_AreRefused()
        {
            void Refused(string message, Func<object> create) => Assert.Contains(message, Assert.Throws<ArgumentException>(() => { create(); }).Message);
            Refused("at least one", () => HorizontalLayout.Create(0, 0, 0, new (string, double, double, double)[0]));
            Refused("too small", () => VerticalLayout.EndGradient("CIRCULARARC", 100, 0, 50));
            Refused("Segment 1: The cant at the start", () => CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 10.0, 0.0, 0.0, 0.0, 0.0), ("CONSTANTCANT", 10, 0, 0, 0.1, 0.1) }));
            Refused("Segment 0: The cant must be smaller", () => CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 10.0, 0.0, 0.0, 1.5, 1.5) }));
            Refused("rail head distance", () => CantLayout.Create(0, 0, new[] { ("CONSTANTCANT", 10.0, 0.0, 0.0, 0.0, 0.0) }));
            Refused("vertical layout", () => new Alignment("A", Curves(), null, Cant()));
            Refused("finite", () => new Alignment("A", Curves()).AddStartStation(double.NaN));
        }

        /// <summary>A Helmert curve has two halves with their own formula: each is a curve segment with a second order spiral, in plan and in the cant.</summary>
        [Fact]
        public void HelmertCurve_IsWrittenAsTwoHalves()
        {
            var alignment = new Alignment("Helmert", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 30.0, 0.0, 0.0), ("HELMERTCURVE", 80, 0, 300), ("CIRCULARARC", 40, 300, 300) }),
                VerticalLayout.Create(0, 0, new[] { ("CONSTANTGRADIENT", 150.0, 0.0, 0.0) }),
                CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 30.0, 0.0, 0.0, 0.0, 0.0), ("HELMERTCURVE", 80, 0, 0, 0, 0.1), ("CONSTANTCANT", 40, 0, 0, 0.1, 0.1) }));
            var path = Write(alignment, "mm");
            using (var ifc = MemoryModel.OpenRead(path))
            {
                foreach (var segment in ifc.Instances.OfType<IfcAlignmentSegment>().Where(s =>
                    (s.DesignParameters as IfcAlignmentHorizontalSegment)?.PredefinedType == IfcAlignmentHorizontalSegmentTypeEnum.HELMERTCURVE ||
                    (s.DesignParameters as IfcAlignmentCantSegment)?.PredefinedType == IfcAlignmentCantSegmentTypeEnum.HELMERTCURVE))
                {
                    var halves = segment.Representation.Representations.Single().Items.OfType<IfcCurveSegment>().ToList();
                    Assert.Equal(2, halves.Count);
                    Assert.All(halves, h => Assert.IsType<IfcSecondOrderPolynomialSpiral>(h.ParentCurve));
                }
                Assert.Equal(4, ifc.Instances.OfType<IfcSecondOrderPolynomialSpiral>().Count());
                AlignmentEditTests.AssertValid(ifc);
            }
            var read = IfcBackend.Reader.Read(path).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            Assert.Equal(new[] { "LINE", "HELMERTCURVE", "CIRCULARARC" }, read.Horizontal.Segments.Select(s => s.Type));
            AssertSameLine(alignment.Path, read.Path, 1e-6);
        }

        /// <summary>A Viennese bend also turns with the change of the cant over it, so the segments after it start where it ends with the cant.</summary>
        [Fact]
        public void VienneseBend_IsWrittenWithItsCant()
        {
            var horizontal = HorizontalLayout.Create(0, 0, 0, new (string, double, double, double, double?)[]
            {
                ("LINE", 50, 0, 0, null), ("VIENNESEBEND", 80, 0, 300, 1.8), ("CIRCULARARC", 60, 300, 300, null), ("VIENNESEBEND", 80, 300, 0, 1.8), ("LINE", 30, 0, 0, null),
            });
            var cant = CantLayout.Create(0, 1.5, new[]
            {
                ("CONSTANTCANT", 50.0, 0.0, 0.0, 0.0, 0.0), ("VIENNESEBEND", 80, 0, 0, 0, 0.12), ("CONSTANTCANT", 60, 0, 0, 0.12, 0.12),
                ("VIENNESEBEND", 80, 0, 0, 0.12, 0), ("CONSTANTCANT", 30, 0, 0, 0, 0),
            });
            var alignment = new Alignment("Vienna", horizontal, VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 300.0, 0.0, 0.0) }), cant);

            // Without the cant the arc would start about 0.14 m elsewhere; with it, it starts where the bend ends.
            HorizontalSegment bend = alignment.Horizontal.Segments[1], arc = alignment.Horizontal.Segments[2];
            Assert.True(Math.Abs(arc.StartY - horizontal.Segments[2].StartY) > 0.05);
            var end = LayoutCurves.Horizontal(bend, LayoutCurves.CantOf(cant)).At(bend.Length);
            AssertClose(end.Point, new[] { arc.StartX, arc.StartY }, 1e-9);

            var path = Write(alignment, "mm");
            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Equal(4, ifc.Instances.OfType<IfcSeventhOrderPolynomialSpiral>().Count());
                Assert.All(ifc.Instances.OfType<IfcAlignmentHorizontalSegment>().Where(s => s.PredefinedType == IfcAlignmentHorizontalSegmentTypeEnum.VIENNESEBEND),
                    s => Assert.Equal(1800, (double)s.GravityCenterLineHeight.Value, 9));
                AlignmentEditTests.AssertValid(ifc);
            }
            var read = IfcBackend.Reader.Read(path).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            AssertSameLine(alignment.Path, read.Path, 1e-6);
            Assert.Equal(1.8, read.Horizontal.Segments[1].GravityCenterLineHeight.Value, 9);
        }

        [Fact]
        public void VienneseBend_NeedsItsGravityHeight() =>
            Assert.StartsWith("Segment 0: A Viennese bend needs the height", Assert.Throws<ArgumentException>(() =>
                HorizontalLayout.Create(0, 0, 0, new[] { ("VIENNESEBEND", 80.0, 0.0, 300.0) })).Message);

        /// <summary>
        /// A vertical clothoid changes its curvature linearly along its sloping length, which covers the horizontal length of the segment. The file
        /// gives no radius in the layout, so the radii are read from its curve.
        /// </summary>
        [Theory]
        [InlineData(0.0, 2000.0, 0.01)]
        [InlineData(2000, 0, -0.02)]
        [InlineData(-1500, -4000, 0.03)]
        [InlineData(3000, -3000, 0.3)]
        public void VerticalClothoid_ChangesCurvatureAlongItsSlope(double startRadius, double endRadius, double gradient)
        {
            const double length = 60;
            var vertical = VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 40.0, gradient, gradient, 0.0, 0.0), ("CLOTHOID", length, gradient, 0.0, startRadius, endRadius) });

            // Independently: step along a sloping length, and find the one that covers the horizontal length by bisection.
            double k0 = startRadius == 0 ? 0 : 1 / startRadius, k1 = endRadius == 0 ? 0 : 1 / endRadius;
            (double X, double Z, double Angle) Along(double slope)
            {
                const int steps = 20000;
                double h = slope / steps, x = 0, z = 0, angle = Math.Atan(gradient);
                for (int i = 0; i < steps; i++)
                {
                    var turn = (k0 + (k1 - k0) * (i + 0.5) / steps) * h;
                    x += h * Math.Cos(angle + turn / 2);
                    z += h * Math.Sin(angle + turn / 2);
                    angle += turn;
                }
                return (x, z, angle);
            }
            double low = length, high = 2 * length;
            for (int i = 0; i < 60; i++)
            {
                var middle = (low + high) / 2;
                if (Along(middle).X < length) low = middle; else high = middle;
            }
            var end = Along((low + high) / 2);
            Assert.Equal(Math.Tan(end.Angle), vertical.Segments[1].EndGradient, 1e-7);

            var alignment = new Alignment("V", HorizontalLayout.Create(0, 0, 0, new[] { ("LINE", 100.0, 0.0, 0.0) }), vertical);
            Assert.Equal(10 + 40 * gradient + end.Z, alignment.Path.PlacementAt(100).Origin[2], 1e-6);
            var path = Write(alignment, "mm");
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var clothoid = ifc.Instances.OfType<IfcAlignmentVerticalSegment>().Single(s => s.PredefinedType == IfcAlignmentVerticalSegmentTypeEnum.CLOTHOID);
                Assert.Null(clothoid.RadiusOfCurvature);
                Assert.Single(ifc.Instances.OfType<IfcClothoid>());
                AlignmentEditTests.AssertValid(ifc);
            }
            var read = IfcBackend.Reader.Read(path).Project.Alignments[0];
            Assert.Empty(read.PathWarnings);
            AssertSameLine(alignment.Path, read.Path, 1e-6);
            var radii = read.Vertical.Segments[1].ClothoidRadii.Value;
            Assert.Equal(startRadius, radii.Start, 1e-6 * Math.Max(1, Math.Abs(startRadius)));
            Assert.Equal(endRadius, radii.End, 1e-6 * Math.Max(1, Math.Abs(endRadius)));
        }

        [Fact]
        public void VerticalClothoid_IsRefusedWhenItWouldTurnVertical()
        {
            Assert.Contains("Segment 0: A vertical clothoid needs different radii", Assert.Throws<ArgumentException>(() =>
                VerticalLayout.Create(0, 0, new[] { ("CLOTHOID", 10.0, 0.0, 0.0, 500.0, 500.0) })).Message);
            Assert.Contains("too small", Assert.Throws<ArgumentException>(() =>
                VerticalLayout.Create(0, 0, new[] { ("CLOTHOID", 100.0, 0.0, 0.0, 0.0, 20.0) })).Message);
        }

        internal static VerticalLayout ChildProfile() => VerticalLayout.Create(0, 252, new[]
        {
            ("CONSTANTGRADIENT", 300.0, 0.005, 0.005), ("PARABOLICARC", 120, 0.005, -0.01), ("CONSTANTGRADIENT", 400, -0.01, -0.01),
        });

        /// <summary>The Viennese bends of the shared horizontal curve turn with the cant of the parent, also for a child without cant.</summary>
        [Fact]
        public void ChildAlignment_OfAParentWithVienneseBends_SharesItsPlan()
        {
            var horizontal = HorizontalLayout.Create(0, 0, 0, new (string, double, double, double, double?)[]
            {
                ("LINE", 50, 0, 0, null), ("VIENNESEBEND", 80, 0, 300, 1.8), ("CIRCULARARC", 60, 300, 300, null),
            });
            var cant = CantLayout.Create(0, 1.5, new[] { ("CONSTANTCANT", 50.0, 0.0, 0.0, 0.0, 0.0), ("VIENNESEBEND", 80, 0, 0, 0, 0.12), ("CONSTANTCANT", 60, 0, 0, 0.12, 0.12) });
            var parent = new Alignment("Vienna", horizontal, VerticalLayout.Create(0, 10, new[] { ("CONSTANTGRADIENT", 190.0, 0.0, 0.0) }), cant);
            var added = parent.AddChild(new Alignment("Edge", VerticalLayout.Create(0, 11, new[] { ("CONSTANTGRADIENT", 190.0, 0.01, 0.01) })));
            Assert.Empty(added.PathWarnings);
            for (var d = 0.0; d <= 190; d += 10)
            {
                double[] a = parent.Path.PlacementAt(d).Origin, b = added.Path.PlacementAt(d).Origin;
                Assert.Equal(a[0], b[0], 9);
                Assert.Equal(a[1], b[1], 9);
                Assert.Equal(11 + 0.01 * d, b[2], 9);
            }

            var project = NewProject("m");
            project.Alignments.Add(parent);
            var read = Assert.Single(Assert.Single(IfcBackend.Reader.Read(Write(project)).Project.Alignments).Alignments);
            Assert.Empty(read.PathWarnings);
            AssertSameLine(added.Path, read.Path, 1e-6);
        }

        /// <summary>A child alignment nests only its own heights and aggregates to its parent, whose horizontal curve its gradient curve uses.</summary>
        [Fact]
        public void ChildAlignment_UsesTheHorizontalCurveOfItsParent()
        {
            var parent = new Alignment("Parent", Curves(), Profile());
            var child = new Alignment("Child", ChildProfile());
            Assert.Null(child.Path);
            Assert.Contains(Alignment.WaitsForParent, child.PathWarnings);
            child.AddReferents(new[] { new Referent("Km 1", 100) });
            child.AddStartStation(500);
            var added = parent.AddChild(child);
            Assert.Equal(child.GlobalId, added.GlobalId);
            Assert.Null(child.Path);

            var target = LinearPlacement.Place(added, 150, 2);
            var project = NewProject("mm");
            project.Alignments.Add(parent);
            var site = new Site("Site");
            site.Elements.Add(new Element("On child", "IfcBuildingElementProxy") { Placement = target });
            project.Sites.Add(site);
            var path = Write(project);

            var read = IfcBackend.Reader.Read(path).Project;
            var readChild = Assert.Single(Assert.Single(read.Alignments).Alignments);
            Assert.Empty(readChild.PathWarnings);
            AssertSameLine(new Alignment("Expected", Curves(), ChildProfile()).Path, readChild.Path, 1e-6);
            Assert.Equal(new[] { ("Start", 0.0, (double?)500), ("Km 1", 100, null) }, readChild.Referents.Select(r => (r.Name, Math.Round(r.DistanceAlong.Value, 6), r.Station)));
            var element = TestModel.Descendants(read).OfType<Element>().Single();
            Assert.Equal(readChild.GlobalId, element.Placement.Linear.AlignmentId);
            AssertSame(target, element.Placement, 1e-6);
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var alignments = ifc.Instances.OfType<IfcAlignment>().ToList();
                IfcAlignment parentEntity = alignments.Single(a => a.Name == "Parent"), childEntity = alignments.Single(a => a.Name == "Child");
                Assert.Same(parentEntity, childEntity.Decomposes.Single().RelatingObject);
                Assert.Equal(new[] { "IfcAlignmentVertical" }, childEntity.IsNestedBy.SelectMany(r => r.RelatedObjects).Where(o => !(o is IfcReferent)).Select(o => o.GetType().Name));
                Assert.Single(ifc.Instances.OfType<IfcAlignmentHorizontal>());
                var plans = ifc.Instances.OfType<IfcGradientCurve>().Select(g => g.BaseCurve.EntityLabel).ToList();
                Assert.Equal(2, plans.Count);
                Assert.Single(plans.Distinct());
                AlignmentEditTests.AssertValid(ifc);
            }
        }

        [Fact]
        public void ChildAlignment_NeedsHeightsAndAParentWithAHorizontalLayout()
        {
            Assert.Contains("vertical layout", Assert.Throws<ArgumentException>(() => new Alignment("Child", (VerticalLayout)null)).Message);
            var parent = new Alignment("Parent", Curves());
            Assert.Contains("no vertical layout", Assert.Throws<ArgumentException>(() => parent.AddChild(new Alignment("Plan only", OtherCurvesForChild()))).Message);
            Assert.Contains("no horizontal layout", Assert.Throws<ArgumentException>(() => new Alignment("Orphan", ChildProfile()).AddChild(new Alignment("Child", ChildProfile()))).Message);

            // A horizontal layout of the child's own is replaced by that of its parent.
            var own = parent.AddChild(new Alignment("Own", OtherCurvesForChild(), ChildProfile()));
            Assert.Same(parent.Horizontal, own.Horizontal);
        }

        private static HorizontalLayout OtherCurvesForChild() => HorizontalLayout.Create(5, 5, 1, new[] { ("LINE", 800.0, 0.0, 0.0) });

        private static (Project Project, Placement Target) ProjectWithObject(Alignment alignment)
        {
            var target = LinearPlacement.Place(alignment, 60, 1);
            var project = NewProject("m");
            var site = new Site("Site");
            site.Elements.Add(new Element("Signal", "IfcBuildingElementProxy") { Placement = target });
            project.Sites.Add(site);
            project.Alignments.Add(alignment);
            return (project, target);
        }

        internal static Project NewProject(string length, string angle = "rad") =>
            new Project("P") { Units = new Units { Length = Units.Find(UnitKind.Length, length), Angle = Units.Find(UnitKind.Angle, angle) } };

        private static string Write(Alignment alignment, string length = "m", string angle = "rad")
        {
            var project = NewProject(length, angle);
            project.Alignments.Add(alignment);
            return Write(project);
        }

        internal static string Write(Project project)
        {
            var path = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(new IfcHopperModel(project), path));
            return path;
        }

        private static double Length(IfcAlignmentParameterSegment segment) =>
            segment is IfcAlignmentHorizontalSegment horizontal ? (double)horizontal.SegmentLength
            : segment is IfcAlignmentVerticalSegment vertical ? (double)vertical.HorizontalLength : (double)((IfcAlignmentCantSegment)segment).HorizontalLength;

        private static void AssertSameLayout<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, double tolerance, Func<T, double[]> values) where T : AlignmentLayoutSegment
        {
            Assert.Equal(expected.Select(s => s.Type), actual.Select(s => s.Type));
            for (int i = 0; i < expected.Count; i++)
            {
                AssertClose(new[] { expected[i].StartDistance, expected[i].Length }, new[] { actual[i].StartDistance, actual[i].Length }, 1e-6);
                AssertClose(values(expected[i]), values(actual[i]), tolerance);
            }
        }

        /// <summary>Same length, points and axes, with and without cant.</summary>
        internal static void AssertSameLine(AlignmentPath expected, AlignmentPath actual, double tolerance)
        {
            Assert.Equal(expected.Length, actual.Length, tolerance);
            Assert.Equal(expected.HasCant, actual.HasCant);
            for (int i = 0; i <= 200; i++)
                foreach (var cant in new[] { true, false })
                {
                    var distance = expected.Length * i / 200;
                    AssertClose(expected.PlacementAt(distance, 0, 0, cant).Origin, actual.PlacementAt(distance, 0, 0, cant).Origin, tolerance);
                    AssertClose(expected.PlacementAt(distance, 0, 0, cant).ZAxis, actual.PlacementAt(distance, 0, 0, cant).ZAxis, Math.Max(tolerance, TiltTolerance));
                    AssertClose(expected.PlacementAt(distance, 0, 0, cant).XAxis, actual.PlacementAt(distance, 0, 0, cant).XAxis, Math.Max(tolerance, 1e-8));
                }
        }

        internal static void AssertSame(Placement expected, Placement actual, double tolerance)
        {
            AssertClose(expected.Origin, actual.Origin, tolerance);
            AssertClose(expected.XAxis, actual.XAxis, tolerance);
            AssertClose(expected.ZAxis, actual.ZAxis, tolerance);
        }

        internal static void AssertClose(double[] expected, double[] actual, double tolerance)
        {
            Assert.Equal(expected.Length, actual.Length);
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
        }
    }
}
