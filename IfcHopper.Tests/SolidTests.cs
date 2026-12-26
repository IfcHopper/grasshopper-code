using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Extruded and revolved solids, plain and tapered (1.2 step 3): faceting, rules, writing, reading and in-place edits.</summary>
    public class SolidTests
    {
        private static readonly double[] Up = { 0, 0, 1.0 };
        private static readonly double[] YAxis = { 0, 1.0, 0 };

        /// <summary>The volume measured from a vertex of the mesh, so world coordinates far from the origin do not cancel out.</summary>
        private static double Volume(BodyItem item)
        {
            var mesh = item.ToMesh();
            var o = mesh.Vertices[0];
            return new MeshGeometry(mesh.Vertices.Select(v => new[] { v[0] - o[0], v[1] - o[1], v[2] - o[2] }).ToList(), mesh.Faces).SignedVolume();
        }

        /// <summary>A rectangle w × h centred at (r, 0), revolved about the Y axis.</summary>
        private static RevolvedAreaSolid Ring(double r, double w, double h, double angle) =>
            new RevolvedAreaSolid(new RectangleProfile(w, h, new Affine(new[] { r, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up)), Affine.Identity,
                new[] { 0.0, 0, 0 }, YAxis, angle);

        /// <summary>Volume of the faceted ring: each of n steps is a prism whose section moves along a chord, by Pappus on the polygon.</summary>
        private static double FacetedRing(double r, double w, double h, double angle)
        {
            var steps = (int)Math.Ceiling(angle / (2 * Math.PI / ProfileOutlines.CircleSegments) - 1e-9);
            var step = angle / steps;
            // Each step sweeps the section through a wedge of angle step; the faceted wedge between two planes is exact for a section whose
            // points rotate on straight chords: volume = h · (r2² − r1²) / 2 · sin(step).
            double r1 = r - w / 2, r2 = r + w / 2;
            return steps * h * (r2 * r2 - r1 * r1) / 2 * Math.Sin(step);
        }

        [Theory]
        [InlineData(2 * Math.PI)]
        [InlineData(Math.PI)]
        [InlineData(1.0)]
        public void Revolution_HasTheVolumeOfItsFacetedWedges(double angle)
        {
            var ring = Ring(3, 1, 0.5, angle);
            var mesh = ring.ToMesh();
            Assert.True(mesh.IsClosed);
            Assert.Equal(FacetedRing(3, 1, 0.5, angle), mesh.SignedVolume(), 9);
            // Within 2 % of Pappus: angle × centroid radius × area (24 steps a turn).
            Assert.InRange(mesh.SignedVolume() / (angle * 3 * 0.5), 0.98, 1.0);
        }

        [Fact]
        public void Revolution_OfAProfileTouchingTheAxis_SharesTheAxisPoints()
        {
            // A rectangle from the axis to x = 1, revolved once: a faceted cylinder of radius 1 and height 2.
            var cylinder = new RevolvedAreaSolid(new RectangleProfile(1, 2, new Affine(new[] { 0.5, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up)), Affine.Identity,
                new[] { 0.0, 0, 0 }, YAxis, 2 * Math.PI);
            var mesh = cylinder.ToMesh();
            Assert.True(mesh.IsClosed);
            var n = ProfileOutlines.CircleSegments;
            Assert.Equal(0.5 * n * Math.Sin(2 * Math.PI / n) * 2, mesh.SignedVolume(), 9);
            Assert.Equal(2 + 2 * n, mesh.Vertices.Count);
        }

        [Fact]
        public void Revolution_AboutAnAxisMovedAndPlaced_StaysWhereItsPositionPutsIt()
        {
            var position = new Affine(new[] { 10.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up);
            var ring = new RevolvedAreaSolid(new RectangleProfile(1, 1), position, new[] { -2.0, 0, 0 }, YAxis, Math.PI / 2);
            var mesh = ring.ToMesh();
            Assert.Equal(FacetedRing(2, 1, 1, Math.PI / 2), mesh.SignedVolume(), 9);
            // The axis runs through (−2, 0) in the plane, which the position puts at world (10, −2).
            Assert.All(mesh.Vertices, v => Assert.InRange(Math.Sqrt((v[1] + 2) * (v[1] + 2) + v[2] * v[2]), 1.5 - 1e-9, Math.Sqrt(2.5 * 2.5 + 0.25) + 1e-9));
        }

        [Fact]
        public void TaperedExtrusion_ToADerivedProfile_IsAFrustum()
        {
            var start = new RectangleProfile(2, 1);
            var end = new DerivedProfile(start, new Affine(new[] { 0.0, 0, 0 }, new[] { 0.5, 0, 0 }, new[] { 0, 0.5, 0 }, Up));
            var solid = new ExtrudedAreaSolidTapered(start, end, Affine.Identity, Up, 3);
            double a1 = 2, a2 = 0.5;
            Assert.Equal(3.0 / 3 * (a1 + a2 + Math.Sqrt(a1 * a2)), Volume(solid), 9);
            Assert.True(solid.ToMesh().IsClosed);
        }

        [Fact]
        public void TaperedExtrusion_BetweenTwoProfilesOfOneType_FollowsThePrismatoidFormula()
        {
            var solid = new ExtrudedAreaSolidTapered(new RectangleProfile(2, 1), new RectangleProfile(1, 2), Affine.Identity, Up, 3);
            // Linear loft between the corners: h/6 · (A1 + A2 + 4·Am), with the middle section 1.5 × 1.5.
            Assert.Equal(3.0 / 6 * (2 + 2 + 4 * 2.25), Volume(solid), 9);
        }

        [Fact]
        public void TaperedRevolution_ChangesItsProfileWithTheAngle()
        {
            var start = new RectangleProfile(1, 1, new Affine(new[] { 3.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up));
            var end = new RectangleProfile(1, 0.5, new Affine(new[] { 3.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up));
            var solid = new RevolvedAreaSolidTapered(start, end, Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, Math.PI);
            var volume = Volume(solid);
            Assert.True(solid.ToMesh().IsClosed);
            Assert.InRange(volume, FacetedRing(3, 1, 0.5, Math.PI), FacetedRing(3, 1, 1, Math.PI));
            Assert.InRange(volume / (Math.PI * 3 * 0.75), 0.98, 1.0);
        }

        [Fact]
        public void InvalidSolids_AreRefused()
        {
            var square = new RectangleProfile(1, 1);
            // The axis crosses the profile; outside the plane; no angle or more than a turn.
            Assert.Throws<ArgumentException>(() => new RevolvedAreaSolid(square, Affine.Identity, new[] { 0.0, 0, 0 }, YAxis, 1));
            Assert.Throws<ArgumentException>(() => new RevolvedAreaSolid(square, Affine.Identity, new[] { 2.0, 0, 0 }, Up, 1));
            Assert.Throws<ArgumentException>(() => new RevolvedAreaSolid(square, Affine.Identity, new[] { 2.0, 0, 1 }, YAxis, 1));
            Assert.Throws<ArgumentException>(() => new RevolvedAreaSolid(square, Affine.Identity, new[] { 2.0, 0, 0 }, YAxis, 0));
            Assert.Throws<ArgumentException>(() => new RevolvedAreaSolid(square, Affine.Identity, new[] { 2.0, 0, 0 }, YAxis, 7));
            // Tapered end profiles: another type, a derived profile of another profile, a different set of rounded corners.
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolidTapered(square, new CircleProfile(1), Affine.Identity, Up, 1));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolidTapered(square, new DerivedProfile(new RectangleProfile(1, 1), Affine.Identity), Affine.Identity, Up, 1));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolidTapered(new IShapeProfile(0.2, 0.4, 0.01, 0.02), new IShapeProfile(0.2, 0.4, 0.01, 0.02, 0.015),
                Affine.Identity, Up, 1));
            Assert.Throws<ArgumentException>(() => new ExtrudedAreaSolidTapered(new ArbitraryProfile(Square()), new ArbitraryProfile(Square()), Affine.Identity, Up, 1));
        }

        private static CompositeCurve Square() =>
            new CompositeCurve(new CurveSegment[] { new PolylineSegment(new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 1.0, 1, 0 }, new[] { 0.0, 1, 0 }, new[] { 0.0, 0, 0 } }) });

        [Fact]
        public void Solids_MovedRigidly_StaySolids_AndShareTheirFaceting()
        {
            var ring = Ring(3, 1, 0.5, Math.PI);
            var moved = Assert.IsType<RevolvedAreaSolid>(ring.Transform(new Affine(new[] { 5.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up)));
            Assert.Equal(Volume(ring), Volume(moved), 9);
            Assert.Equal(new[] { 5.0, 0, 0 }, moved.Position.Origin);
            Assert.IsType<MeshGeometry>(ring.Transform(new Affine(new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 }, YAxis, Up)));
        }

        /// <summary>One solid of each kind, the tapered ones with a derived end and with an end of the same type.</summary>
        public static IEnumerable<object[]> Kinds() => new[] { "extruded", "revolved", "tapered extruded", "tapered revolved", "tapered extruded same type" }
            .SelectMany(k => new[] { IfcSchema.Ifc4x3, IfcSchema.Ifc4, IfcSchema.Ifc2x3 }.Select(s => new object[] { k, s }));

        private static SweptAreaSolid Make(string kind)
        {
            var place = new Affine(new[] { 1.0, 2, 0.5 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up);
            var profile = new RoundedRectangleProfile(0.4, 0.3, 0.05, new Affine(new[] { 2.0, 0.1, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up), "R");
            switch (kind)
            {
                case "extruded": return new ExtrudedAreaSolid(profile, place, new[] { 0.1, 0, 1 }, 3, new Colour(1, 0, 0));
                case "revolved": return new RevolvedAreaSolid(profile, place, new[] { 0.5, 0, 0 }, YAxis, 1.5);
                case "tapered extruded":
                    return new ExtrudedAreaSolidTapered(profile, new DerivedProfile(profile, new Affine(new[] { 0.2, 0, 0 }, new[] { 0.5, 0, 0 }, new[] { 0, 0.5, 0 }, Up)), place, Up, 2);
                case "tapered extruded same type":
                    return new ExtrudedAreaSolidTapered(profile, new RoundedRectangleProfile(0.2, 0.6, 0.02, profile.Position), place, Up, 2);
                default:
                    return new RevolvedAreaSolidTapered(profile, new RoundedRectangleProfile(0.2, 0.6, 0.02, profile.Position), place, new[] { 0.5, 0, 0 }, YAxis, 1.5);
            }
        }

        [Theory]
        [MemberData(nameof(Kinds))]
        public void Solids_AreWrittenAndReadBackAsSolids_InMillimetres(string kind, IfcSchema schema)
        {
            var solid = Make(kind);
            var element = new Element("E") { Placement = Placement.Translation(10, 20, 0) };
            element.Body.Add(solid);
            var model = TestModel.WithElements(element);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm"), Angle = Units.Find(UnitKind.Angle, "deg") };
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path, schema);

            var read = Assert.Single(GeometryReadTests.ReadElement(path).Body);
            var tapered = kind.StartsWith("tapered", StringComparison.Ordinal);
            if (tapered && schema == IfcSchema.Ifc2x3)
            {
                Assert.IsType<MeshGeometry>(read);
                Assert.Contains(warnings, w => w.Contains("IFC2X3"));
            }
            else
            {
                Assert.Empty(warnings);
                Assert.Equal(solid.GetType(), read.GetType());
                var back = (SweptAreaSolid)read;
                AssertClose(solid.Position.Origin, back.Position.Origin);
                AssertClose(solid.Position.X, back.Position.X);
                Assert.Equal(ProfileType.Of((ParameterizedProfile)solid.SweptArea).Values((ParameterizedProfile)solid.SweptArea),
                    ProfileType.Of((ParameterizedProfile)back.SweptArea).Values((ParameterizedProfile)back.SweptArea).Select(v => v.HasValue ? Math.Round(v.Value, 9) : v));
                Assert.Equal(solid.Colour, back.Colour);
                if (back is RevolvedAreaSolid revolved) Assert.Equal(((RevolvedAreaSolid)solid).Angle, revolved.Angle, 9);
                if (back is ExtrudedAreaSolidTapered taper) Assert.Equal(kind.EndsWith("same type", StringComparison.Ordinal), !(taper.EndSweptArea is DerivedProfile));
            }
            Assert.Equal(Volume(solid), Volume(read), 6);

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var representation = ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                var expected = tapered ? (schema == IfcSchema.Ifc2x3 ? "Brep" : "AdvancedSweptSolid") : "SweptSolid";
                Assert.Equal(expected, representation.RepresentationType.ToString());
            }
        }

        [Fact]
        public void Solids_FarFromTheOrigin_KeepTheirValues()
        {
            // Projected coordinates of several hundred kilometres: the solid is written relative to the placement, so its values stay small.
            var far = new Affine(new[] { 500_000.0, 5_000_000, 120 }, new[] { 0, 1.0, 0 }, new[] { -1.0, 0, 0 }, Up);
            var solid = (SweptAreaSolid)Make("tapered revolved").Transform(far);
            var element = new Element("E") { Placement = Placement.Translation(500_000, 5_000_000, 120) };
            element.Body.Add(solid);
            var model = TestModel.WithElements(element);
            model.Project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path);

            var back = Assert.IsType<RevolvedAreaSolidTapered>(Assert.Single(GeometryReadTests.ReadElement(path).Body));
            AssertClose(solid.Position.Origin, back.Position.Origin);
            Assert.Equal(Volume(Make("tapered revolved")), Volume(back), 6);
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.All(ifc.Instances.OfType<IIfcRevolvedAreaSolidTapered>().Single().Position.Location.Coordinates, c => Assert.InRange(Math.Abs((double)c.Value), 0, 10_000));
        }

        private static void AssertClose(double[] expected, double[] actual)
        {
            for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], 9);
        }

        [Theory]
        [InlineData(IfcSchema.Ifc4x3, "SurfaceOrSolidModel")]
        [InlineData(IfcSchema.Ifc2x3, "SolidModel")]
        public void MixedBodies_UseTheGeneralRepresentationType(IfcSchema schema, string type)
        {
            var element = new Element("E");
            element.Body.Add(Make("extruded"));
            element.Body.Add(GeometryTests.Cube(5));
            var path = GeometryTests.Write(element, schema: schema);
            using (var ifc = MemoryModel.OpenRead(path))
                Assert.Equal(type, ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body").RepresentationType.ToString());
            var body = GeometryReadTests.ReadElement(path).Body;
            Assert.IsType<ExtrudedAreaSolid>(body[0]);
            Assert.IsType<MeshGeometry>(body[1]);
        }

        [Fact]
        public void OpenMeshesWithSolids_AreFacetedInIfc2x3_WithAWarning()
        {
            var element = new Element("E");
            element.Body.Add(Make("extruded"));
            element.Body.Add(new MeshGeometry(new[] { new[] { 0.0, 0, 0 }, new[] { 1.0, 0, 0 }, new[] { 0.0, 1, 0 } }, new[] { new[] { 0, 1, 2 } }));
            var model = TestModel.WithElements(element);
            var path = TestFiles.NewPath();
            var warnings = IfcBackend.Writer.Write(model, path, IfcSchema.Ifc2x3);
            Assert.Contains(warnings, w => w.Contains("open meshes"));
            Assert.All(GeometryReadTests.ReadElement(path).Body, i => Assert.IsType<MeshGeometry>(i));
        }

        [Fact]
        public void TypeGeometry_KeepsItsSolids_ForItsInstances()
        {
            var type = new ElementType("T", "IfcBuildingElementProxyType");
            type.Body.Add(Make("revolved"));
            var element = new Element("E");
            element.PlaceType(type, new Affine(new[] { 5.0, 0, 0 }, new[] { 1.0, 0, 0 }, YAxis, Up));
            var model = TestModel.WithElements(element);
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path);

            var read = GeometryReadTests.ReadElement(path);
            var solid = Assert.IsType<RevolvedAreaSolid>(Assert.Single(read.Body));
            AssertClose(new[] { 6.0, 2, 0.5 }, solid.Position.Origin);
            Assert.Equal(Volume(Make("revolved")), Volume(solid), 9);
        }

        [Fact]
        public void InPlace_AnUnchangedSolidKeepsItsEntity_WhenTheBodyChanges()
        {
            var element = new Element("E") { Placement = Placement.Translation(1, 0, 0) };
            element.Body.Add(Make("extruded"));
            element.Body.Add(Make("revolved"));
            var source = GeometryTests.Write(element);
            int extruded, revolved;
            using (var ifc = MemoryModel.OpenRead(source))
            {
                extruded = ifc.Instances.OfType<IIfcExtrudedAreaSolid>().Single().EntityLabel;
                revolved = ifc.Instances.OfType<IIfcRevolvedAreaSolid>().Single().EntityLabel;
            }

            // Move the element with its body, recolour the revolution and add a mesh: the extrusion keeps its entity.
            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            var target = Placement.Translation(4, 0, 0);
            read.MoveGeometry(read.Placement, target);
            read.Placement = target;
            read.Body[1] = read.Body[1].WithColour(new Colour(0, 0, 1));
            read.Body.Add(GeometryTests.Cube(1));
            var edited = TestFiles.NewPath();
            Assert.Empty(IfcBackend.Writer.Write(model, edited));

            using (var ifc = MemoryModel.OpenRead(edited))
            {
                Assert.Equal(extruded, ifc.Instances.OfType<IIfcExtrudedAreaSolid>().Single(s => !(s is IIfcExtrudedAreaSolidTapered)).EntityLabel);
                Assert.NotEqual(revolved, ifc.Instances.OfType<IIfcRevolvedAreaSolid>().Single().EntityLabel);
                var body = ifc.Instances.OfType<IIfcShapeRepresentation>().Single(r => r.RepresentationIdentifier == "Body");
                Assert.Equal(3, body.Items.Count);
                Assert.Equal("SurfaceOrSolidModel", body.RepresentationType.ToString());
                Assert.Single(ifc.Instances.OfType<IIfcStyledItem>(), s => s.Item.EntityLabel == extruded);
            }
            var back = GeometryReadTests.ReadElement(edited).Body;
            Assert.Equal(new Colour(0, 0, 1), back[1].Colour);
            Assert.Equal(Volume(Make("extruded")), Volume(back[0]), 9);
            Assert.Equal(Make("extruded").Position.Origin[0] + 3, ((SweptAreaSolid)back[0]).Position.Origin[0], 9);
        }

        [Fact]
        public void InPlace_AnUnchangedBodyOfSolids_IsLeftAlone()
        {
            var element = new Element("E");
            element.Body.Add(Make("tapered revolved"));
            var source = GeometryTests.Write(element);
            var model = IfcBackend.Reader.Read(source);
            var read = TestModel.FirstStorey(model).Elements[0];
            Assert.IsType<RevolvedAreaSolidTapered>(Assert.Single(read.Body));
            read.Name = "Renamed";
            var edited = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, edited);
            using (var a = MemoryModel.OpenRead(source))
            using (var b = MemoryModel.OpenRead(edited))
                Assert.Equal(a.Instances.OfType<IIfcRevolvedAreaSolidTapered>().Single().EntityLabel, b.Instances.OfType<IIfcRevolvedAreaSolidTapered>().Single().EntityLabel);
        }

        [Theory]
        [InlineData("extruded")]
        [InlineData("revolved")]
        [InlineData("tapered extruded")]
        [InlineData("tapered extruded same type")]
        [InlineData("tapered revolved")]
        public void SavedSolids_ReadBackAsTheyWere(string kind)
        {
            var solid = Make(kind);
            var text = IfcBackend.SolidText.Write(solid, out var changes);
            Assert.Empty(changes);
            Assert.StartsWith("IfcHopperSolid 1\nIFC4X3_ADD2 #", text, StringComparison.Ordinal);
            var back = (SweptAreaSolid)IfcBackend.SolidText.Read(text);
            Assert.Equal(solid.GetType(), back.GetType());
            AssertClose(solid.Position.Origin, back.Position.Origin);
            AssertClose(solid.Position.Z, back.Position.Z);
            Assert.Equal(solid.Colour, back.Colour);
            Assert.Equal(Volume(solid), Volume(back), 12);
            if (back is ExtrudedAreaSolidTapered taper) Assert.Same(taper.SweptArea, (taper.EndSweptArea as DerivedProfile)?.Parent ?? taper.SweptArea);
        }

        [Fact]
        public void SavedSolids_WithCraneRails_UseIfc2x3_OrCannotBeSaved()
        {
            var rail = new CraneRailAShapeProfile(0.15, 0.22, 0.02, 0.1, 0.05, 0.03, 0.04, 0.16, 0.012, 0.035, 0.022);
            var text = IfcBackend.SolidText.Write(new ExtrudedAreaSolid(rail, Affine.Identity, Up, 2), out var changes);
            Assert.Empty(changes);
            Assert.StartsWith("IfcHopperSolid 1\nIFC2X3 #", text, StringComparison.Ordinal);
            Assert.IsType<CraneRailAShapeProfile>(((ExtrudedAreaSolid)IfcBackend.SolidText.Read(text)).SweptArea);

            // Tapered: IFC4X3 writes the rail as its outline, which a derived end can keep as its parent; a rail end of the same type it cannot.
            text = IfcBackend.SolidText.Write(new ExtrudedAreaSolidTapered(rail, new DerivedProfile(rail, Affine.Scaling(0.5)), Affine.Identity, Up, 2), out changes);
            Assert.Contains(changes, c => c.Contains("rail"));
            Assert.IsType<ArbitraryProfile>(((ExtrudedAreaSolidTapered)IfcBackend.SolidText.Read(text)).SweptArea);
            var smaller = new CraneRailAShapeProfile(0.12, 0.2, 0.02, 0.08, 0.04, 0.03, 0.04, 0.14, 0.012, 0.03, 0.02);
            Assert.Null(IfcBackend.SolidText.Write(new ExtrudedAreaSolidTapered(rail, smaller, Affine.Identity, Up, 2), out changes));
            Assert.Contains(changes, c => c.Contains("cannot be saved"));
        }

        [Theory]
        [InlineData("IfcHopperProfile 1\nIFC4X3_ADD2 #1\n#1=IFCRECTANGLEPROFILEDEF(.AREA.,$,$,1.,1.);", "not a saved IfcHopper solid")]
        [InlineData("IfcHopperSolid 9\nIFC4X3_ADD2 #1", "later IfcHopper")]
        [InlineData("IfcHopperSolid 1\nIFC4X3_ADD2 #1\n#1=IFCRECTANGLEPROFILEDEF(.AREA.,$,$,1.,1.);", "is not a swept solid")]
        public void SavedSolids_RefuseOtherText(string text, string message)
        {
            Assert.Contains(message, Assert.Throws<FormatException>(() => IfcBackend.SolidText.Read(text)).Message);
        }

        [Fact]
        public void Profiles_ScaledToMetres_KeepArcsAsArcs()
        {
            var slot = new ArbitraryProfile(new CompositeCurve(new CurveSegment[]
            {
                new PolylineSegment(new[] { new[] { 0.0, 0, 0 }, new[] { 100.0, 0, 0 } }),
                ArcSegment.Through(new[] { 100.0, 0, 0 }, new[] { 150.0, 50, 0 }, new[] { 100.0, 100, 0 }),
                new PolylineSegment(new[] { new[] { 100.0, 100, 0 }, new[] { 0.0, 100, 0 }, new[] { 0.0, 0, 0 } }),
            }));
            var solid = new ExtrudedAreaSolid(slot, Affine.Identity, Up, 1000).Scaled(0.001);
            var scaled = (ArbitraryProfile)((ExtrudedAreaSolid)solid).SweptArea;
            var arc = Assert.IsType<ArcSegment>(scaled.Outer.Segments[1]);
            Assert.Equal(0.05, arc.SemiAxis1, 12);
            Assert.Equal(Volume(new ExtrudedAreaSolid(slot, Affine.Identity, Up, 1000)) * 1e-9, Volume(solid), 12);
        }
    }
}
