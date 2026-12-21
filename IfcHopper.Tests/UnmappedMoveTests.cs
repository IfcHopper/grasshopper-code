using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Backends.Xbim;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Xunit;
using static IfcHopper.Tests.AlignmentEditTests;
using static IfcHopper.Tests.AlignmentWriteTests;

namespace IfcHopper.Tests
{
    /// <summary>Move Model on files with products that have no object in the model: they are moved in the file.</summary>
    public class UnmappedMoveTests
    {
        private const double X = -400, Y = 250;

        private static T New<T>(MemoryModel ifc, string name) where T : IPersistEntity => (T)ifc.Instances.New(ifc.Metadata.ExpressType(name.ToUpperInvariant()).Type);

        private static IIfcAnnotation Note(MemoryModel ifc, string name, IIfcObjectPlacement placement)
        {
            var note = New<IIfcAnnotation>(ifc, "IfcAnnotation");
            note.GlobalId = GlobalIds.FromSeed(name);
            note.Name = name;
            note.ObjectPlacement = placement;
            return note;
        }

        private static IIfcLocalPlacement Local(MemoryModel ifc, IIfcObjectPlacement parent, double x, double y)
        {
            var point = New<IIfcCartesianPoint>(ifc, "IfcCartesianPoint");
            point.Coordinates.AddRange(new[] { x, y, 2.0 }.Select(v => new IfcLengthMeasure(v)));
            var ahead = New<IIfcDirection>(ifc, "IfcDirection");
            ahead.DirectionRatios.AddRange(new[] { 0.6, 0.8, 0 }.Select(v => new IfcReal(v)));
            var up = New<IIfcDirection>(ifc, "IfcDirection");
            up.DirectionRatios.AddRange(new[] { 0, 0, 1.0 }.Select(v => new IfcReal(v)));
            var axis = New<IIfcAxis2Placement3D>(ifc, "IfcAxis2Placement3D");
            axis.Location = point;
            axis.RefDirection = ahead;
            axis.Axis = up;
            var placement = New<IIfcLocalPlacement>(ifc, "IfcLocalPlacement");
            placement.PlacementRelTo = parent;
            placement.RelativePlacement = axis;
            return placement;
        }

        private static string Change(string source, Action<MemoryModel> change)
        {
            var path = TestFiles.NewPath();
            using (var ifc = MemoryModel.OpenRead(source))
            {
                using (var transaction = ifc.BeginTransaction("Change"))
                {
                    change(ifc);
                    transaction.Commit();
                }
                using (var stream = System.IO.File.Create(path)) ifc.SaveAsStep21(stream);
            }
            return path;
        }

        /// <summary>A wall with notes placed in all kinds of ways.</summary>
        private static string WriteNotes(IfcSchema schema, string unit)
        {
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(SyntheticLargeCoordinates.Create(true, unit), path, schema);
            return Change(path, ifc =>
            {
                var wall = ifc.Instances.OfType<IIfcWall>().Single();
                var storey = ifc.Instances.OfType<IIfcBuildingStorey>().Single();
                var own = Local(ifc, null, 10, 20);
                // A child first, so that its parent has not been moved when it is looked at.
                var child = Note(ifc, "On a note", Local(ifc, own, 3, 4));
                Note(ifc, "World", own);
                Note(ifc, "Shared with a note", own);
                Note(ifc, "Below a placement of nothing", Local(ifc, Local(ifc, null, 5, 5), 1, 1));
                Note(ifc, "On the wall", Local(ifc, wall.ObjectPlacement, 1, 2));
                Note(ifc, "Shared with the wall", wall.ObjectPlacement);
                Note(ifc, "On the storey", Local(ifc, storey.ObjectPlacement, 1, 2));
                Note(ifc, "Nothing", null);
                Note(ifc, "World geometry", null).Representation = wall.Representation;
            });
        }

        /// <summary>World position and axes of every product by GlobalId, in metres; null without a placement.</summary>
        private static Dictionary<string, double[]> Positions(string path)
        {
            using (var ifc = MemoryModel.OpenRead(path))
            {
                var placements = new XbimAlignments();
                return ifc.Instances.OfType<IIfcProduct>().ToDictionary(p => p.Name + "/" + p.GlobalId, p =>
                {
                    if (p.ObjectPlacement == null) return null;
                    var frame = placements.Resolve(p.ObjectPlacement);
                    return frame.Origin.Select(v => v / ifc.ModelFactors.OneMetre).Concat(frame.X).Concat(frame.Z).ToArray();
                });
            }
        }

        private static void AssertMoved(Dictionary<string, double[]> before, Dictionary<string, double[]> after, double x, double y, params string[] others)
        {
            Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
            foreach (var pair in before)
            {
                var name = pair.Key.Split('/')[0];
                if (others.Contains(name)) continue;
                var old = pair.Value;
                if (name == "World geometry") old = new double[] { 0, 0, 0, 1, 0, 0, 0, 0, 1 };
                if (old == null)
                {
                    Assert.Null(after[pair.Key]);
                    continue;
                }
                var expected = old.ToArray();
                expected[0] += x;
                expected[1] += y;
                for (int i = 0; i < 9; i++) Assert.True(Math.Abs(expected[i] - after[pair.Key][i]) < 1e-5, $"{name}: {string.Join(", ", after[pair.Key])} instead of {string.Join(", ", expected)}");
            }
        }

        private static string Save(IfcHopperModel model)
        {
            var path = TestFiles.NewPath();
            IfcBackend.Writer.Write(model, path);
            return path;
        }

        [Theory]
        [InlineData(IfcSchema.Ifc2x3, "m")]
        [InlineData(IfcSchema.Ifc4, "mm")]
        [InlineData(IfcSchema.Ifc4x3, "m")]
        [InlineData(IfcSchema.Ifc4x3, "mm")]
        public void EveryProduct_MovesOnce(IfcSchema schema, string unit)
        {
            var source = WriteNotes(schema, unit);
            var model = IfcBackend.Reader.Read(source);
            Assert.Equal(9, Assert.Single(IfcBackend.Reader.GetUnmappedProducts(model), p => p.Key == "IfcAnnotation").Value);
            var before = Positions(source);
            AssertMoved(before, Positions(Save(ModelTranslation.Move(model, X, Y))), X, Y);
            AssertMoved(before, Positions(Save(ModelTranslation.Move(ModelTranslation.Move(model, 1, 2), X, Y))), X + 1, Y + 2);

            // The input model is still where it was, and so is one that is moved back.
            foreach (var same in new[] { model, ModelTranslation.Move(ModelTranslation.Move(model, X, Y), -X, -Y) })
                AssertMoved(before, Positions(Save(same)), 0, 0, "World geometry");
        }

        /// <summary>A note on the wall also follows the wall when that is moved further; the others only move with the model.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void EditedObjects_KeepWhatIsPlacedOnThem(bool moveFirst)
        {
            var source = WriteNotes(IfcSchema.Ifc4x3, "m");
            var model = IfcBackend.Reader.Read(source);
            IfcHopperModel Edit(IfcHopperModel from)
            {
                var wall = (Element)TestModel.FirstStorey(from).Elements[0].Copy();
                var old = wall.Placement;
                wall.Placement = new Placement(new[] { old.Origin[0] + 7, old.Origin[1], old.Origin[2] }, old.XAxis, old.ZAxis);
                return ModelEdits.Apply(from, new[] { wall }, out _);
            }
            var written = Positions(Save(moveFirst ? Edit(ModelTranslation.Move(model, X, Y)) : ModelTranslation.Move(Edit(model), X, Y)));
            var before = Positions(source);
            var onWall = new[] { "On the wall", "Shared with the wall", TestModel.FirstStorey(model).Elements[0].Name };
            AssertMoved(before, written, X, Y, onWall);
            AssertMoved(before.Where(p => onWall.Contains(p.Key.Split('/')[0])).ToDictionary(p => p.Key, p => p.Value),
                written.Where(p => onWall.Contains(p.Key.Split('/')[0])).ToDictionary(p => p.Key, p => p.Value), X + 7, Y);
        }

        /// <summary>Notes along the line of an alignment and along another curve, which need not be readable.</summary>
        [Fact]
        public void ProductsAlongCurves_Move()
        {
            var source = Change(WriteObjects(NewAlignment("HVC"), "m"), ifc =>
            {
                var plate = (IfcLinearPlacement)ifc.Instances.OfType<IIfcElement>().Single(e => e.Name == "Plate").ObjectPlacement;
                var alignment = ifc.Instances.OfType<IfcAlignment>().Single();
                IfcLinearPlacement Along(IfcCurve curve, IIfcObjectPlacement parent) => ifc.Instances.New<IfcLinearPlacement>(p =>
                {
                    p.PlacementRelTo = (IfcObjectPlacement)parent;
                    p.RelativePlacement = ifc.Instances.New<IfcAxis2PlacementLinear>(a => a.Location = ifc.Instances.New<IfcPointByDistanceExpression>(e =>
                    {
                        e.DistanceAlong = new Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure(30);
                        e.BasisCurve = curve;
                    }));
                });
                var line = ((IfcPointByDistanceExpression)plate.RelativePlacement.Location).BasisCurve;
                var loose = ifc.Instances.New<IfcPolyline>(p => p.Points.AddRange(new[] { 0.0, 100.0 }.Select(x => ifc.Instances.New<IfcCartesianPoint>(c => c.SetXYZ(x, 50, 0)))));
                var circle = ifc.Instances.New<IfcCircle>(c =>
                {
                    c.Radius = 80;
                    c.Position = ifc.Instances.New<IfcAxis2Placement2D>(a => a.Location = ifc.Instances.New<IfcCartesianPoint>(p => p.SetXY(0, 0)));
                });
                Note(ifc, "On the alignment", Along(line, alignment.ObjectPlacement));
                Note(ifc, "On its curve in world coordinates", Along(line, null));
                Note(ifc, "On a loose curve", Along(loose, null));
                Note(ifc, "On a circle", Along(circle, null));
            });
            var written = Save(ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y));
            using (var before = MemoryModel.OpenRead(source))
            using (var after = MemoryModel.OpenRead(written))
            {
                var old = new XbimAlignments();
                var now = new XbimAlignments();
                foreach (var note in before.Instances.OfType<IfcAnnotation>())
                {
                    var placement = (IfcLinearPlacement)((IfcAnnotation)after.Instances[note.EntityLabel]).ObjectPlacement;
                    // The link to the curve stays.
                    Assert.Equal(((IfcLinearPlacement)note.ObjectPlacement).RelativePlacement.EntityLabel, placement.RelativePlacement.EntityLabel);
                    if (note.Name == "On a circle")
                    {
                        AssertClose(new[] { X, Y, 0 }, now.Resolve(placement.PlacementRelTo).Origin, 1e-6);
                        continue;
                    }
                    var origin = old.Resolve(note.ObjectPlacement).Origin;
                    AssertClose(new[] { origin[0] + X, origin[1] + Y, origin[2] }, now.Resolve(placement).Origin, 1e-6);
                }
            }
        }

        [Fact]
        public void PlacementOnAGrid_IsRefused()
        {
            var source = Change(WriteNotes(IfcSchema.Ifc4, "m"), ifc => Note(ifc, "Grid note", New<IIfcGridPlacement>(ifc, "IfcGridPlacement")));
            var model = IfcBackend.Reader.Read(source);
            var error = Assert.Throws<NotSupportedException>(() => ModelTranslation.Move(model, X, Y));
            Assert.Contains("'Grid note'", error.Message);
        }

        /// <summary>Files with objects placed on a grid could not be read at all.</summary>
        [Fact]
        public void ObjectOnAGrid_IsReadWithAWarning()
        {
            var source = Change(WriteNotes(IfcSchema.Ifc4, "m"), ifc => ifc.Instances.OfType<IIfcWall>().Single().ObjectPlacement = New<IIfcGridPlacement>(ifc, "IfcGridPlacement"));
            Assert.Contains(IfcBackend.Reader.Read(source).ReadWarnings, w => w.Contains("Grid placements are not supported"));
        }

        [Fact]
        public void DeletedObject_TakesNothingElseAlong()
        {
            var source = WriteNotes(IfcSchema.Ifc4x3, "m");
            var moved = ModelTranslation.Move(IfcBackend.Reader.Read(source), X, Y);
            TestModel.FirstStorey(moved).Elements.Clear();
            var before = Positions(source).Where(p => !p.Key.StartsWith("Survey wall", StringComparison.OrdinalIgnoreCase)).ToDictionary(p => p.Key, p => p.Value);
            var after = Positions(Save(moved));
            before = before.Where(p => after.ContainsKey(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            Assert.Equal(9, after.Keys.Count(k => k.StartsWith("World") || k.StartsWith("On") || k.StartsWith("Shared") || k.StartsWith("Below") || k.StartsWith("Nothing")));
            AssertMoved(before, after, X, Y);
        }
    }
}
