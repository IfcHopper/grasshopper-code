using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.IO.Memory;
using Xunit;

// These tests also cover ProductDefinition.Geometry, the obsolete mesh view of Body, which scripts written before 1.2 still use.
#pragma warning disable CS0618
namespace IfcHopper.Tests
{
    /// <summary>Objects left out of a child list are deleted when the model is written in place, with what only they used.</summary>
    public class DeleteInPlaceTests
    {
        /// <summary>
        /// A storey with A and B (walls with a mesh, a colour, an own property set and quantity set) and a slab, and a space. Added in the
        /// file: a path connection A–B, a space boundary for each wall, a set shared by A and B, a port nested in A, a group of A and B, a
        /// group of A only, and a group relationship that is already empty.
        /// </summary>
        private static string WriteSource()
        {
            Element Wall(string name)
            {
                var wall = new Element(name, "IfcWall");
                wall.Geometry.Add(GeometryTests.Cube().WithColour(new Colour(0.8, 0.2, 0.1)));
                var own = new PropertySet("Pset_" + name);
                own.Add("Note", name);
                wall.PropertySets.Add(own);
                var quantities = new QuantitySet("Qto_" + name);
                quantities.Add("Area", 2, QuantityKind.Area);
                wall.PropertySets.Add(quantities);
                return wall;
            }
            var storey = new Storey("L1", 0);
            storey.Elements.AddRange(new[] { Wall("A"), Wall("B"), new Element("Slab", "IfcSlab") });
            storey.Spaces.Add(new Space("Room"));
            var building = new Building();
            building.Storeys.Add(storey);
            var site = new Site();
            site.Facilities.Add(building);
            var project = new Project();
            project.Sites.Add(site);
            var written = TestFiles.NewPath();
            IfcBackend.Writer.Write(new IfcHopperModel(project), written);

            var path = TestFiles.NewPath("delete-source.ifc");
            using (var ifc = MemoryModel.OpenRead(written))
            {
                using (var txn = ifc.BeginTransaction("relationships"))
                {
                    var a = ifc.Instances.OfType<IIfcWall>().Single(w => w.Name == "A");
                    var b = ifc.Instances.OfType<IIfcWall>().Single(w => w.Name == "B");
                    var room = ifc.Instances.OfType<IIfcSpace>().Single();

                    ifc.Instances.New<Xbim.Ifc4x3.SharedBldgElements.IfcRelConnectsPathElements>(r =>
                    {
                        r.GlobalId = GlobalIds.New();
                        r.RelatingElement = (Xbim.Ifc4x3.ProductExtension.IfcElement)a;
                        r.RelatedElement = (Xbim.Ifc4x3.ProductExtension.IfcElement)b;
                        r.RelatingConnectionType = Xbim.Ifc4x3.SharedBldgElements.IfcConnectionTypeEnum.ATEND;
                        r.RelatedConnectionType = Xbim.Ifc4x3.SharedBldgElements.IfcConnectionTypeEnum.ATSTART;
                    });
                    foreach (var wall in new[] { a, b })
                        ifc.Instances.New<Xbim.Ifc4x3.ProductExtension.IfcRelSpaceBoundary>(r =>
                        {
                            r.GlobalId = GlobalIds.New();
                            r.Name = "Boundary " + wall.Name;
                            r.RelatingSpace = (Xbim.Ifc4x3.ProductExtension.IfcSpace)room;
                            r.RelatedBuildingElement = (Xbim.Ifc4x3.ProductExtension.IfcElement)wall;
                            r.PhysicalOrVirtualBoundary = Xbim.Ifc4x3.ProductExtension.IfcPhysicalOrVirtualEnum.PHYSICAL;
                            r.InternalOrExternalBoundary = Xbim.Ifc4x3.ProductExtension.IfcInternalOrExternalEnum.INTERNAL;
                        });

                    var shared = ifc.Instances.New<Xbim.Ifc4x3.Kernel.IfcPropertySet>(s =>
                    {
                        s.GlobalId = GlobalIds.New();
                        s.Name = "Pset_Shared";
                        s.HasProperties.Add(ifc.Instances.New<Xbim.Ifc4x3.PropertyResource.IfcPropertySingleValue>(p => p.Name = "Shared"));
                    });
                    ifc.Instances.New<Xbim.Ifc4x3.Kernel.IfcRelDefinesByProperties>(r =>
                    {
                        r.GlobalId = GlobalIds.New();
                        r.RelatingPropertyDefinition = shared;
                        r.RelatedObjects.Add((Xbim.Ifc4x3.Kernel.IfcObjectDefinition)a);
                        r.RelatedObjects.Add((Xbim.Ifc4x3.Kernel.IfcObjectDefinition)b);
                    });

                    var port = ifc.Instances.New<Xbim.Ifc4x3.SharedBldgServiceElements.IfcDistributionPort>(p => { p.GlobalId = GlobalIds.New(); p.Name = "Port"; });
                    ifc.Instances.New<Xbim.Ifc4x3.Kernel.IfcRelNests>(r =>
                    {
                        r.GlobalId = GlobalIds.New();
                        r.RelatingObject = (Xbim.Ifc4x3.Kernel.IfcObjectDefinition)a;
                        r.RelatedObjects.Add(port);
                    });

                    void Group(string name, params IIfcObjectDefinition[] members)
                    {
                        var group = ifc.Instances.New<Xbim.Ifc4x3.Kernel.IfcGroup>(g => { g.GlobalId = GlobalIds.New(); g.Name = name; });
                        ifc.Instances.New<Xbim.Ifc4x3.Kernel.IfcRelAssignsToGroup>(r =>
                        {
                            r.GlobalId = GlobalIds.New();
                            r.Name = name;
                            r.RelatingGroup = group;
                            foreach (var member in members) r.RelatedObjects.Add((Xbim.Ifc4x3.Kernel.IfcObjectDefinition)member);
                        });
                    }
                    Group("Both", a, b);
                    Group("Only A", a);
                    Group("Already empty");
                    txn.Commit();
                }
                using (var stream = File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        /// <summary>Reads <paramref name="source"/>, leaves out the storey's elements named in <paramref name="names"/>, and writes in place.</summary>
        private static string Delete(string source, IList<string> remarks, out IReadOnlyList<string> warnings, params string[] names)
        {
            var model = IfcBackend.Reader.Read(source);
            var storey = (Storey)TestModel.FirstStorey(model).Copy();
            storey.Elements.RemoveAll(e => names.Contains(e.Name));
            var path = TestFiles.NewPath("deleted.ifc");
            warnings = IfcBackend.Writer.Write(ModelEdits.Apply(model, new ModelObject[] { storey }, out _), path, null, remarks);
            return path;
        }

        [Fact]
        public void DeletedElement_TakesWhatOnlyItUsed()
        {
            var remarks = new List<string>();
            var path = Delete(WriteSource(), remarks, out _, "A");

            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Equal(new[] { "B", "Slab" }, ifc.Instances.OfType<IIfcElement>().Where(e => !(e is IIfcDistributionPort)).Select(e => (string)e.Name).OrderBy(n => n));
                Assert.Empty(ifc.Instances.OfType<IIfcDistributionPort>());

                Assert.DoesNotContain(ifc.Instances.OfType<IIfcPropertySetDefinition>(), s => s.Name == "Pset_A" || s.Name == "Qto_A");
                Assert.Single(ifc.Instances.OfType<IIfcPropertySingleValue>(), p => p.Name == "Note");
                Assert.All(ifc.Instances.OfType<IIfcPropertySetDefinition>(), s => Assert.True(s.DefinesOccurrence.Any() || s.DefinesType.Any(), $"{s.Name} is unused"));
                Assert.All(ifc.Instances.OfType<IIfcShapeRepresentation>(), r => Assert.True(r.OfProductRepresentation.Any() || r.RepresentationMap.Any(), "unused representation"));
                Assert.All(ifc.Instances.OfType<IIfcStyledItem>(), s => Assert.NotNull(s.Item));
                Assert.All(ifc.Instances.OfType<IIfcObjectPlacement>(), p => Assert.True(p.PlacesObject.Any() || p.ReferencedByPlacements.Any(), "unused placement"));
                // A and B have the same colour: B keeps the style.
                Assert.Empty(UnusedDataTests.Unused(ifc));
                Assert.Single(ifc.Instances.OfType<IIfcSurfaceStyle>());
            }
            Assert.Contains(remarks, r => r.Contains("1 IfcWall") && r.Contains("1 IfcDistributionPort"));
        }

        [Fact]
        public void SharedData_StaysWithTheObjectsStillUsingIt()
        {
            var path = Delete(WriteSource(), new List<string>(), out _, "A");

            using (var ifc = MemoryModel.OpenRead(path))
            {
                var b = ifc.Instances.OfType<IIfcWall>().Single();
                Assert.Contains(b.IsDefinedBy.Select(r => r.RelatingPropertyDefinition).OfType<IIfcPropertySet>(), s => s.Name == "Pset_Shared");
                Assert.Contains(b.IsDefinedBy.Select(r => r.RelatingPropertyDefinition).OfType<IIfcPropertySet>(), s => s.Name == "Pset_B");
                Assert.NotNull(b.Representation);
                Assert.NotNull(b.ObjectPlacement);
                Assert.Single(ifc.Instances.OfType<IIfcRelSpaceBoundary>(), r => r.RelatedBuildingElement == b);
            }
        }

        [Fact]
        public void RelationshipsLeftInvalid_AreDeleted_OthersLoseTheObject()
        {
            var path = Delete(WriteSource(), new List<string>(), out _, "A");

            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Empty(ifc.Instances.OfType<IIfcRelConnectsPathElements>());
                Assert.Empty(ifc.Instances.OfType<IIfcRelNests>());
                Assert.Equal(new[] { "Boundary B" }, ifc.Instances.OfType<IIfcRelSpaceBoundary>().Select(r => (string)r.Name));

                var groups = ifc.Instances.OfType<IIfcRelAssignsToGroup>().ToDictionary(r => (string)r.Name);
                Assert.Equal(new[] { "B" }, groups["Both"].RelatedObjects.Select(o => (string)o.Name));
                Assert.False(groups.ContainsKey("Only A"));
                Assert.Equal(3, ifc.Instances.OfType<IIfcGroup>().Count());
            }
        }

        [Fact]
        public void RelationshipsTheDeleteDidNotTouch_AreLeftAlone()
        {
            var path = Delete(WriteSource(), new List<string>(), out _, "A");

            using (var ifc = MemoryModel.OpenRead(path))
                Assert.Contains(ifc.Instances.OfType<IIfcRelAssignsToGroup>(), r => r.Name == "Already empty" && !r.RelatedObjects.Any());
        }

        [Fact]
        public void FillOfADeletedOpening_IsKeptWithAWarning()
        {
            var source = TestFiles.NewPath("openings.ifc");
            IfcBackend.Writer.Write(OpeningTests.NewOpeningModel(), source);

            var path = Delete(source, new List<string>(), out var warnings, "Wall");

            using (var ifc = MemoryModel.OpenRead(path))
            {
                Assert.Single(ifc.Instances.OfType<IIfcDoor>());
                Assert.Empty(ifc.Instances.OfType<IIfcOpeningElement>());
                Assert.Empty(ifc.Instances.OfType<IIfcRelVoidsElement>());
                Assert.Empty(ifc.Instances.OfType<IIfcRelFillsElement>());
                Assert.DoesNotContain(ifc.Instances.OfType<IIfcPropertySet>(), s => s.Name == "Pset_OpeningElementCommon");
            }
            Assert.Contains(warnings, w => w.Contains("IfcDoor 'Door'"));
        }

        [Fact]
        public void NothingDeleted_GivesNoRemark()
        {
            var remarks = new List<string>();
            Delete(WriteSource(), remarks, out var warnings);

            Assert.Empty(remarks);
            Assert.Empty(warnings);
        }
    }
}
