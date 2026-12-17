using System;
using System.IO;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xunit;

namespace IfcHopper.Tests
{
    /// <summary>Edits of models read from a file, written back onto a copy of that file.</summary>
    public class InPlaceEditTests
    {
        /// <summary>Project > Site > (Building > Storey "L1" with a wall and a slab) + (Bridge > Substructure > Pier with a column).</summary>
        private static string WriteSource(IfcSchema? schema = null)
        {
            var wall = new Element("Wall", "IfcWall");
            wall.SetType("SOLIDWALL");
            var storey = new Storey("L1", 3.0);
            storey.Elements.AddRange(new[] { wall, new Element("Slab", "IfcSlab") });
            var building = new Building("Building");
            building.Storeys.Add(storey);

            var pier = new FacilityPart(FacilityType.Bridge, "Pier");
            pier.Elements.Add(new Element("Column", "IfcColumn"));
            var substructure = new FacilityPart(FacilityType.Bridge, "Substructure");
            substructure.Parts.Add(pier);
            var bridge = new Facility(FacilityType.Bridge, "Bridge");
            bridge.Parts.Add(substructure);

            var site = new Site("Site");
            site.Facilities.AddRange(new Facility[] { building, bridge });
            var project = new Project("Project");
            project.Sites.Add(site);

            var path = TestFiles.NewPath("source.ifc");
            IfcBackend.Writer.Write(new IfcHopperModel(project), path, schema);
            return path;
        }

        /// <summary>Copies of the project and its first site, with the site list replaced so edits to the site are written.</summary>
        private static (Project project, Site site) EditSite(IfcHopperModel model)
        {
            var project = (Project)model.Project.Copy();
            var site = (Site)project.Sites[0].Copy();
            project.Sites.Clear();
            project.Sites.Add(site);
            return (project, site);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void InvalidChildGlobalId_RejectsInPlaceEdit(bool duplicate)
        {
            var source = WriteSource();
            var lines = File.ReadAllLines(source);
            var wall = Array.FindIndex(lines, line => line.Contains("=IFCWALL("));
            var slab = Array.FindIndex(lines, line => line.Contains("=IFCSLAB("));
            var wallId = lines[wall].Split('\'')[1];
            var slabId = lines[slab].Split('\'')[1];
            lines[slab] = lines[slab].Replace($"'{slabId}'", duplicate ? $"'{wallId}'" : "''");
            File.WriteAllLines(source, lines);

            var (project, site) = EditSite(IfcBackend.Reader.Read(source));
            site.Name = "Renamed";
            var destination = TestFiles.NewPath("invalid-global-id.ifc");

            var error = Assert.Throws<NotSupportedException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), destination));
            Assert.Contains("IfcSlab", error.Message);
            Assert.Contains(duplicate ? "duplicate GlobalId" : "has no GlobalId", error.Message);
            if (duplicate) Assert.Contains(wallId, error.Message);
            Assert.False(File.Exists(destination));
            Assert.Equal(lines, File.ReadAllLines(source));
        }

        [Theory]
        [InlineData(IfcSchema.Ifc2x3)]
        [InlineData(IfcSchema.Ifc4)]
        [InlineData(IfcSchema.Ifc4x3)]
        public void RenameAndDelete_WorkInTheSourceSchema(IfcSchema schema)
        {
            var model = IfcBackend.Reader.Read(WriteSource(schema));
            var storey = (Storey)TestModel.FirstStorey(model).Copy();
            storey.Name = "Edited storey";
            storey.Elements.RemoveAll(element => element.Name == "Slab");
            var edited = ModelEdits.Apply(model, new[] { storey }, out var missing);
            Assert.Empty(missing);

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(edited, path);
            var result = IfcBackend.Reader.Read(path);
            Assert.Equal(model.SourceSchemas, result.SourceSchemas);
            var saved = TestModel.FirstStorey(result);
            Assert.Equal("Edited storey", saved.Name);
            Assert.Equal("Wall", Assert.Single(saved.Elements).Name);
        }

        private static IfcHopperModel WriteAndRead(Project project, out string path) =>
            TestFiles.WriteAndRead(new IfcHopperModel(project), out path, fileName: "edited.ifc");

        [Fact]
        public void Copy_DoesNotChangeTheOriginal()
        {
            var original = IfcBackend.Reader.Read(WriteSource()).Project.Sites[0];
            var copy = (Site)original.Copy();
            copy.Name = "Renamed";
            copy.Facilities.RemoveAt(0);

            Assert.Equal("Site", original.Name);
            Assert.Equal(2, original.Facilities.Count);
            Assert.Equal(original.GlobalId, copy.GlobalId);
            Assert.Same(original.Source, copy.Source);
        }

        [Fact]
        public void Rename_ChangesOnlyTheName()
        {
            var source = WriteSource();
            var (project, site) = EditSite(IfcBackend.Reader.Read(source));
            site.Name = "Renamed";

            var read = WriteAndRead(project, out var path).Project.Sites[0];

            Assert.Equal("Renamed", read.Name);
            Assert.Equal(project.Sites[0].GlobalId, read.GlobalId);
            Assert.Equal(File.ReadLines(source).Count(), File.ReadLines(path).Count());
        }

        [Fact]
        public void RemovingAChild_DeletesItsSubtree()
        {
            var (project, site) = EditSite(IfcBackend.Reader.Read(WriteSource()));
            site.Facilities.RemoveAll(f => f.Type == FacilityType.Bridge);

            WriteAndRead(project, out var path);
            var lines = File.ReadAllLines(path);

            Assert.DoesNotContain(lines, l => l.Contains("IFCBRIDGE") || l.Contains("IFCCOLUMN"));
            Assert.Contains(lines, l => l.Contains("IFCWALL"));
            var readSite = IfcBackend.Reader.Read(path).Project.Sites[0];
            Assert.Equal("Building", Assert.Single(readSite.Facilities).Name);
        }

        [Fact]
        public void AddingAChild_CreatesIt()
        {
            var (project, site) = EditSite(IfcBackend.Reader.Read(WriteSource()));
            var building = (Building)site.Facilities[0].Copy();
            site.Facilities[0] = building;
            building.Storeys.Add(new Storey("L2", 6.0) { GlobalId = GlobalIds.FromSeed("new storey") });

            var readBuilding = (Building)WriteAndRead(project, out _).Project.Sites[0].Facilities[0];

            Assert.Equal(new[] { "L1", "L2" }, readBuilding.Storeys.Select(s => s.Name));
            Assert.Equal(6.0, readBuilding.Storeys[1].Elevation, 9);
            Assert.Equal(6.0, readBuilding.Storeys[1].Placement.Origin[2], 9);
        }

        [Fact]
        public void TypeAndElevation_AreUpdated()
        {
            var (project, site) = EditSite(IfcBackend.Reader.Read(WriteSource()));
            var building = (Building)site.Facilities[0].Copy();
            site.Facilities[0] = building;
            var storey = (Storey)building.Storeys.First().Copy();
            building.Storeys[0] = storey;
            storey.Elevation = 4.0;
            var wall = (Element)storey.Elements[0].Copy();
            storey.Elements[0] = wall;
            wall.SetType("PARAPET");

            var readStorey = TestModel.FirstStorey(WriteAndRead(project, out _));

            Assert.Equal(4.0, readStorey.Elevation, 9);
            Assert.Equal(4.0, readStorey.Placement.Origin[2], 9);
            Assert.Equal("PARAPET", readStorey.Elements[0].PredefinedType);
            Assert.Equal(4.0, readStorey.Elements[0].Placement.Origin[2], 9);
        }

        [Fact]
        public void MovingAParent_MovesItsChildren()
        {
            var (project, site) = EditSite(IfcBackend.Reader.Read(WriteSource()));
            var building = (Building)site.Facilities[0].Copy();
            site.Facilities[0] = building;
            building.Placement = Placement.Translation(10, 0, 0);

            var readBuilding = (Building)WriteAndRead(project, out _).Project.Sites[0].Facilities[0];

            Assert.Equal(new[] { 10.0, 0.0, 0.0 }, readBuilding.Placement.Origin);
            Assert.Equal(new[] { 10.0, 0.0, 3.0 }, readBuilding.Storeys.First().Placement.Origin);
        }

        [Fact]
        public void Georeference_IsAdded()
        {
            var project = (Project)IfcBackend.Reader.Read(WriteSource()).Project.Copy();
            project.Georeference = new Georeference("EPSG:25832") { Eastings = 500000, Northings = 5000000 };

            var read = WriteAndRead(project, out _).Project.Georeference;

            Assert.Equal("EPSG:25832", read.CrsName);
            Assert.Equal(500000, read.Eastings, 6);
        }

        [Fact]
        public void ChangingUnits_IsRejected()
        {
            var project = (Project)IfcBackend.Reader.Read(WriteSource()).Project.Copy();
            project.Units = new Units { Length = Units.Find(UnitKind.Length, "mm") };

            Assert.Throws<NotSupportedException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), TestFiles.NewPath()));
        }

        [Fact]
        public void LoadedButUnchangedModel_IsWrittenUnchanged()
        {
            var source = WriteSource();
            var model = IfcBackend.Reader.Read(source);
            foreach (var facility in model.Project.Sites.SelectMany(s => s.Facilities))
            {
                foreach (var storey in (facility as Building)?.Storeys ?? Enumerable.Empty<Storey>()) _ = storey.Elements.Count;
                foreach (var part in facility.Parts) _ = part.Parts.SelectMany(p => p.Elements).Count();
            }

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path);

            Assert.Equal(File.ReadLines(source).Skip(4), File.ReadLines(path).Skip(4));
        }

        [Fact]
        public void NewProjectWithReadObjects_IsReportedAsRebuild()
        {
            var read = IfcBackend.Reader.Read(WriteSource());
            var project = new Project();
            project.Sites.Add(read.Project.Sites[0]);

            Assert.True(new IfcHopperModel(project).RebuildsReadObjects);
            Assert.False(read.RebuildsReadObjects);
        }

        /// <summary>
        /// In-place edits write predefined types like a new file (#49): RETAININGWALL exists in IFC4X3 only, so on an IFC4 or IFC2X3
        /// source it is written as USERDEFINED with the value as ObjectType/ElementType and a warning, instead of aborting the
        /// write (IFC4) or clearing the type (IFC2X3 walls have no PredefinedType and keep it in ObjectType).
        /// </summary>
        [Theory]
        [InlineData(IfcSchema.Ifc2x3)]
        [InlineData(IfcSchema.Ifc4)]
        public void PredefinedTypeMissingFromTheSchema_IsWrittenAsUserDefined(IfcSchema schema)
        {
            var wallType = new ElementType("Wall type", "IfcWallType");
            wallType.SetType("STANDARD");
            var wall = new Element("Wall", "IfcWall");
            wall.SetType("STANDARD");
            wall.AssignType(wallType);
            var storey = new Storey("L1", 0);
            storey.Elements.Add(wall);
            var building = new Building("Building");
            building.Storeys.Add(storey);
            var site = new Site("Site");
            site.Facilities.Add(building);
            var project = new Project("Project");
            project.Sites.Add(site);
            var source = TestFiles.NewPath("source.ifc");
            IfcBackend.Writer.Write(new IfcHopperModel(project), source, schema);

            var read = IfcBackend.Reader.Read(source);
            var (edited, editedSite) = EditSite(read);
            var editedBuilding = (Building)editedSite.Facilities[0].Copy();
            editedSite.Facilities[0] = editedBuilding;
            var editedStorey = (Storey)editedBuilding.Storeys.First().Copy();
            editedBuilding.Storeys[0] = editedStorey;
            var editedWall = (Element)editedStorey.Elements[0].Copy();
            editedStorey.Elements[0] = editedWall;
            editedWall.SetType("RETAININGWALL");
            var editedType = (ElementType)editedWall.Type.Copy();
            editedType.SetType("RETAININGWALL");
            var model = new IfcHopperModel(edited);
            model.Types.Add(editedType);
            var path = TestFiles.NewPath();

            var warnings = IfcBackend.Writer.Write(model, path);

            Assert.Contains(warnings, w => w.Contains("IfcWall predefined type RETAININGWALL is written as object type"));
            Assert.Contains(warnings, w => w.Contains("IfcWallType predefined type RETAININGWALL is written as element type"));
            using (var ifc = Xbim.IO.Memory.MemoryModel.OpenRead(path))
            {
                var ifcWall = ifc.Instances.OfType<Xbim.Ifc4.Interfaces.IIfcWall>().Single();
                Assert.Equal("RETAININGWALL", ifcWall.ObjectType?.ToString());
                if (schema == IfcSchema.Ifc4) Assert.Equal("USERDEFINED", ifcWall.PredefinedType?.ToString());
                var ifcType = ifc.Instances.OfType<Xbim.Ifc4.Interfaces.IIfcWallType>().Single();
                Assert.Equal("USERDEFINED", ifcType.PredefinedType.ToString());
                Assert.Equal("RETAININGWALL", ifcType.ElementType?.ToString());
            }
            var readWall = TestModel.FirstStorey(IfcBackend.Reader.Read(path)).Elements[0];
            Assert.Equal("RETAININGWALL", readWall.PredefinedType);
            Assert.Equal("RETAININGWALL", readWall.Type.PredefinedType);
        }

        /// <summary>
        /// In-place edits map read entities to a fresh copy of the source by entity label (#48). A source rewritten after
        /// the read has other labels, so the write must fail before anything is written instead of editing the wrong entities.
        /// </summary>
        [Fact]
        public void SourceChangedSinceRead_IsRejected()
        {
            var source = WriteSource();
            var (project, site) = EditSite(IfcBackend.Reader.Read(source));
            site.Name = "Renamed";

            var other = new Project("Other project");
            other.Sites.Add(new Site("Other site"));
            IfcBackend.Writer.Write(new IfcHopperModel(other), source);
            var rewritten = File.ReadAllBytes(source);
            var path = TestFiles.NewPath();

            var error = Assert.Throws<InvalidOperationException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), path));
            Assert.Contains("changed since it was read", error.Message);
            Assert.False(File.Exists(path));
            Assert.Equal(rewritten, File.ReadAllBytes(source));
        }

        /// <summary>
        /// Writing an edited model onto its own source replaces the file; a second write of the same model must not apply
        /// the edits again onto the already edited file, and a fresh read can be written again.
        /// </summary>
        [Fact]
        public void WritingOntoItsOwnSource_IsStable()
        {
            var source = WriteSource();
            var (project, site) = EditSite(IfcBackend.Reader.Read(source));
            site.Name = "Renamed";
            site.Facilities.RemoveAt(1);

            IfcBackend.Writer.Write(new IfcHopperModel(project), source);
            var written = File.ReadAllBytes(source);
            var reread = IfcBackend.Reader.Read(source).Project.Sites[0];
            Assert.Equal("Renamed", reread.Name);
            Assert.Equal(new[] { "Building" }, reread.Facilities.Select(f => f.Name));

            Assert.Throws<InvalidOperationException>(() => IfcBackend.Writer.Write(new IfcHopperModel(project), source));
            Assert.Equal(written, File.ReadAllBytes(source));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(source), "*.tmp"));

            var (again, againSite) = EditSite(IfcBackend.Reader.Read(source));
            againSite.Description = "Edited twice";
            IfcBackend.Writer.Write(new IfcHopperModel(again), source);
            var final = IfcBackend.Reader.Read(source).Project.Sites[0];
            Assert.Equal("Renamed", final.Name);
            Assert.Equal("Edited twice", final.Description);
            Assert.Equal(new[] { "Building" }, final.Facilities.Select(f => f.Name));
        }

        /// <summary>Two Modify components in a row: the second one copies the edited object and does not look at the lists the first one changed.</summary>
        [Fact]
        public void EditsOfAnEditedObject_AreKept()
        {
            var source = WriteSource();
            var (project, site) = EditSite(IfcBackend.Reader.Read(source));
            var set = new PropertySet("Pset_First");
            set.Add("Value", 1.0, "IfcReal");
            site.MergePropertySets(new[] { set });
            site.MergeClassifications(new[] { new ClassificationReference("System", "Code") });
            site.Facilities.RemoveAt(1);
            var second = (Site)site.Copy();
            second.Name = "Second";
            project.Sites[project.Sites.IndexOf(site)] = (Site)second.Copy();

            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), path);
            var read = IfcBackend.Reader.Read(path).Project.Sites[0];
            Assert.Equal("Second", read.Name);
            Assert.Contains(read.PropertySets, s => s.Name == "Pset_First");
            Assert.Equal("Code", Assert.Single(read.Classifications).Code);
            Assert.Equal(new[] { "Building" }, read.Facilities.Select(f => f.Name));
        }
    }
}
