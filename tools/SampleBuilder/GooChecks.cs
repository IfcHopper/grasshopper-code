using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.DocObjects;

namespace SampleBuilder
{
    internal static class GooChecks
    {
        public static void Run(Assembly plugin)
        {
            var context = new RepresentationContext { TrueNorth = new[] { 0.0, 1.0 } };
            context.SubContexts.Add(new RepresentationSubContext("Body", "Custom view") { TargetScale = 0.1 });
            CheckCopy(plugin, "ContextGoo", context, value =>
            {
                value.TrueNorth[0] = 9;
                value.SubContexts[0].Identifier = "Changed";
                value.SubContexts.Clear();
            }, value => value.TrueNorth[0] == 0 && value.SubContexts[0].Identifier == "Body" &&
                value.SubContexts[0].UserDefinedTargetView == "Custom view" && value.SubContexts[0].TargetScale == 0.1);
            CheckCopy(plugin, "UnitsGoo", new Units(), value => value.Length = Units.Find(UnitKind.Length, "mm"),
                value => value.Length.Symbol == "m");
            CheckCopy(plugin, "GeoreferenceGoo", new Georeference("Test CRS") { Eastings = 12 },
                value => value.Eastings = 34, value => value.CrsName == "Test CRS" && value.Eastings == 12);

            var legacyContext = new GH_LooseChunk("Context");
            legacyContext.SetString("ContextType", RepresentationContext.ModelType);
            var contextGoo = (IGH_Goo)Activator.CreateInstance(plugin.GetType("IfcHopper.Types.ContextGoo", true));
            if (!contextGoo.Read(legacyContext) || !contextGoo.CastTo(out RepresentationContext restoredContext)
                || restoredContext.Dimension != 3 || restoredContext.Precision != RepresentationContext.DefaultPrecision)
                throw new InvalidOperationException("Legacy Context data must use the defaults for missing fields.");

            var invalidUnits = new GH_LooseChunk("Units");
            invalidUnits.SetString("Length", "unknown-unit");
            var unitsGoo = (IGH_Goo)Activator.CreateInstance(plugin.GetType("IfcHopper.Types.UnitsGoo", true));
            if (unitsGoo.Read(invalidUnits) || unitsGoo.IsValid)
                throw new InvalidOperationException("An unknown saved unit must invalidate the Units value.");

            foreach (var name in new[] { "ElementParam", "PlacementParam", "ProfileParam", "SolidParam" })
            {
                var type = plugin.GetType("IfcHopper.Types." + name, throwOnError: true);
                var parameter = (IGH_Param)Activator.CreateInstance(type);
                var reopened = (IGH_Param)Activator.CreateInstance(type);
                parameter.CreateAttributes();
                reopened.CreateAttributes();
                ((IGH_PreviewObject)parameter).Hidden = true;
                var archive = new GH_Archive();
                if (!archive.AppendObject(parameter, "Parameter") || !archive.ExtractObject(reopened, "Parameter")
                    || !((IGH_PreviewObject)reopened).Hidden)
                    throw new InvalidOperationException($"{name} must reopen with its preview hidden.");
            }

            var element = Create(plugin, "ElementGoo", new Element("Wall", "IfcWall"));
            var elementArchive = new GH_Archive();
            if (elementArchive.AppendObject(element, "Element") || elementArchive.MessageCount(false, true, true) == 0)
                throw new InvalidOperationException("An internalised element must report that its value cannot be saved.");
            var oldElement = (IGH_Goo)Activator.CreateInstance(element.GetType());
            if (oldElement.Read(new GH_LooseChunk("Element")) || oldElement.IsValid)
                throw new InvalidOperationException("An element with no archived value must be invalid.");
            CheckGenericParameter(element);
            CheckFailedPreview(plugin);
            CheckBakeAndCasts(plugin);
            CheckSolidBake(plugin);
            CheckDocumentUnits(plugin);
            Console.WriteLine("Goo checks passed: persistence, independent copies, mesh casts, and Brep/mesh/block bake options.");
        }

        private static void CheckFailedPreview(Assembly plugin)
        {
            var broken = new Element("Unreadable wall", "IfcWall");
            Func<ICollection<string>, IEnumerable<MeshGeometry>> load = _ => throw new InvalidDataException("Test geometry read failed.");
            typeof(ProductDefinition).GetMethod("LoadGeometry", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(broken, new object[] { load });
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var input = canvas.Add(new Param_GenericObject(), 0, 0);
                input.PersistentData.Append(Create(plugin, "ElementGoo", broken), new GH_Path(0));
                var parameter = (IGH_Param)canvas.Ifc("Element", 200, 0, parameter: true);
                canvas.Wire(input, parameter, null);
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                if (!parameter.RuntimeMessages(GH_RuntimeMessageLevel.Warning).Any(message =>
                    message.Contains("Unreadable wall") && message.Contains("Test geometry read failed.")))
                    throw new InvalidOperationException("The element preview did not report the backend read failure.");
            }
        }

        private static void CheckGenericParameter(IGH_Goo element)
        {
            var generic = new Param_GenericObject();
            generic.CreateAttributes();
            generic.PersistentData.Append(element, new GH_Path(0));
            var archive = new GH_Archive();
            var saved = archive.AppendObject(generic, "Data");
            if (archive.MessageCount(false, true, true) == 0)
                throw new InvalidOperationException("Saving internalised element data must produce a Grasshopper archive message.");
            var reopened = new Param_GenericObject();
            reopened.CreateAttributes();
            if (saved && archive.ExtractObject(reopened, "Data") && reopened.PersistentData.AllData(true).Any(item => item?.IsValid == true))
                throw new InvalidOperationException("An internalised element without saved data reopened as valid.");
            CheckGenericParameterInDefinition(element);
        }

        /// <summary>
        /// A saved definition must keep a Data parameter holding an internalised element, and the objects beside it,
        /// even though the element itself is not saved (#64). A parameter whose Write fails can otherwise be left out
        /// of the file and reopen with "Missing object chunk in archive", like #40.
        /// </summary>
        private static void CheckGenericParameterInDefinition(IGH_Goo element)
        {
            var file = Path.Combine(Path.GetTempPath(), "ifchopper-generic-" + Guid.NewGuid().ToString("N") + ".gh");
            try
            {
                var document = new GH_Document();
                var generic = new Param_GenericObject { NickName = "Internalised element" };
                generic.CreateAttributes();
                generic.PersistentData.Append(element, new GH_Path(0));
                document.AddObject(generic, false);
                var neighbour = new Param_Number { NickName = "Neighbour" };
                neighbour.CreateAttributes();
                neighbour.PersistentData.Append(new GH_Number(1.5), new GH_Path(0));
                document.AddObject(neighbour, false);
                new GH_DocumentIO(document).SaveQuiet(file);

                var io = new GH_DocumentIO();
                if (!io.Open(file)) throw new InvalidOperationException("The definition with an internalised element did not reopen.");
                var names = io.Document.Objects.Select(obj => obj.NickName).ToList();
                if (!names.Contains("Internalised element") || !names.Contains("Neighbour"))
                    throw new InvalidOperationException("Saving an internalised element dropped objects from the definition; it reopened with: " +
                        string.Join(", ", names));
                var reopened = (Param_GenericObject)io.Document.Objects.First(obj => obj.NickName == "Internalised element");
                if (reopened.PersistentData.AllData(true).Any(item => item?.IsValid == true))
                    throw new InvalidOperationException("An internalised element reopened as valid from a saved definition.");
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
            }
        }

        private static void CheckBakeAndCasts(Assembly plugin)
        {
            Builder.RhinoDocument().ModelUnitSystem = UnitSystem.Meters;
            using var doc = RhinoDoc.CreateHeadless(null);
            doc.ModelUnitSystem = UnitSystem.Millimeters;
            var type = new ElementType("Wall type", "IfcWallType");
            type.Body.Add(new MeshGeometry(new[] { new[] { 0.0, 0.0, 0.0 }, new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 1.0, 0.0 } },
                new[] { new[] { 0, 1, 2 } }));
            var wall = new Element("Wall", "IfcWall");
            wall.PlaceType(type, Placement.Translation(2, 0, 0).ToAffine());
            var element = Create(plugin, "ElementGoo", wall);
            if (!element.CastTo(out GH_Mesh mesh) || mesh.Value.Faces.Count != 1 || element.CastTo(out GH_Plane _))
                throw new InvalidOperationException("Element must cast to its mesh and reject an unsupported plane cast.");
            using (mesh.Value)
                if (element.CastTo(out IGH_Goo genericGoo) && genericGoo is GH_Mesh ||
                    element.CastTo(out object genericObject) && genericObject is GH_Mesh)
                    throw new InvalidOperationException("A generic cast must not replace the element with a mesh.");

            var placement = Create(plugin, "PlacementGoo", Rhino.Geometry.Plane.WorldXY);
            if (!placement.CastTo(out GH_Plane plane) || !plane.Value.IsValid ||
                placement.CastTo(out IGH_Goo _) || placement.CastTo(out object _))
                throw new InvalidOperationException("A placement must support plane casts without coercing generic targets.");

            var invalid = (IGH_BakeAwareData)Activator.CreateInstance(element.GetType());
            if (invalid.BakeGeometry(doc, null, out var invalidId) || invalidId != Guid.Empty)
                throw new InvalidOperationException("An invalid element must not bake an object.");

            var parameterType = plugin.GetType("IfcHopper.Types.ElementParam", throwOnError: true);
            var parameter = (IGH_Param)Activator.CreateInstance(parameterType);
            parameter.CreateAttributes();
            var setting = parameterType.GetProperty("BakeAsBlocks");
            parameter.AddVolatileData(new GH_Path(0), 0, element);
            var bake = (IGH_BakeAwareObject)parameter;
            var ids = new List<Guid>();
            bake.BakeGeometry(doc, ids);
            if (ids.Count != 1 || !(doc.Objects.FindId(ids[0]) is InstanceObject instance) ||
                Math.Abs(instance.InstanceXform.M03 - 2000) > 1e-6 ||
                Math.Abs(instance.Geometry.GetBoundingBox(true).Max.X - 3000) > 1e-6)
                throw new InvalidOperationException("A typed element must bake as a block with the default setting.");

            setting.SetValue(parameter, false);
            var archive = new GH_Archive();
            var reopened = (IGH_Param)Activator.CreateInstance(parameterType);
            reopened.CreateAttributes();
            if (!archive.AppendObject(parameter, "Element") || !archive.ExtractObject(reopened, "Element") || (bool)setting.GetValue(reopened))
                throw new InvalidOperationException("The mesh-only bake setting must survive a round trip.");
            reopened.AddVolatileData(new GH_Path(0), 0, element);
            ids.Clear();
            ((IGH_BakeAwareObject)reopened).BakeGeometry(doc, ids);
            if (ids.Count != 1 || !(doc.Objects.FindId(ids[0]) is MeshObject bakedMesh) ||
                Math.Abs(bakedMesh.Geometry.GetBoundingBox(true).Max.X - 3000) > 1e-6)
                throw new InvalidOperationException("The mesh-only setting must bake a mesh.");
        }

        /// <summary>
        /// Solids bake as Breps (cut by openings), the other items of an element as one mesh, grouped; a type with a solid bakes a block of
        /// Breps; Bake as meshes bakes one mesh and survives a round trip; a Solid parameter bakes its Brep. Volumes in mm³.
        /// </summary>
        private static void CheckSolidBake(Assembly plugin)
        {
            Builder.RhinoDocument().ModelUnitSystem = UnitSystem.Meters;
            using var doc = RhinoDoc.CreateHeadless(null);
            doc.ModelUnitSystem = UnitSystem.Millimeters;
            var red = new Colour(1, 0, 0);
            Affine At(double x, double y, double z) => new Affine(new[] { x, y, z }, new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 });
            ExtrudedAreaSolid Wall() => new ExtrudedAreaSolid(new RectangleProfile(4, 0.2), Affine.Identity, new[] { 0.0, 0, 1 }, 3, red);
            var triangle = new MeshGeometry(new[] { new[] { 0.0, 0.0, 5.0 }, new[] { 1.0, 0.0, 5.0 }, new[] { 0.0, 1.0, 5.0 } }, new[] { new[] { 0, 1, 2 } });

            var parameterType = plugin.GetType("IfcHopper.Types.ElementParam", throwOnError: true);
            List<RhinoObject> Bake(Element value, bool asMeshes = false)
            {
                var parameter = (IGH_Param)Activator.CreateInstance(parameterType);
                parameter.CreateAttributes();
                parameterType.GetProperty("BakeAsMeshes").SetValue(parameter, asMeshes);
                parameter.AddVolatileData(new GH_Path(0), 0, Create(plugin, "ElementGoo", value));
                var ids = new List<Guid>();
                ((IGH_BakeAwareObject)parameter).BakeGeometry(doc, ids);
                return ids.Select(id => doc.Objects.FindId(id)).ToList();
            }
            double Volume(RhinoObject obj) => ((Rhino.Geometry.Brep)obj.Geometry).GetVolume();

            // A wall of a solid and a mesh: a Brep in the wall's colour and a mesh, grouped as the wall.
            var wall = new Element("Wall", "IfcWall");
            wall.Body.Add(Wall());
            wall.Body.Add(triangle);
            var baked = Bake(wall);
            if (baked.Count != 2 || !(baked[0] is BrepObject brep) || !(baked[1] is MeshObject) || !brep.BrepGeometry.IsSolid ||
                Math.Abs(Volume(brep) - 2.4e9) > 1e3 || brep.Attributes.ObjectColor.ToArgb() != System.Drawing.Color.FromArgb(255, 255, 0, 0).ToArgb() ||
                baked.Any(o => o.Attributes.Name != "Wall" || o.Attributes.GetUserString("IfcClass") != "IfcWall"))
                throw new InvalidOperationException("A wall of a solid and a mesh must bake as its Brep and a mesh: " + string.Join(", ", baked.Select(o => o?.ObjectType.ToString())));
            var groups = baked.Select(o => o.Attributes.GetGroupList()).ToList();
            if (groups.Any(g => g == null || g.Length != 1) || groups[0][0] != groups[1][0] || doc.Groups.FindIndex(groups[0][0]).Name != "Wall")
                throw new InvalidOperationException("The objects of one element must bake in one group named after it.");

            // An opening cuts the Brep: 1 x 0.2 x 1 m less.
            var cut = new Element("Cut wall", "IfcWall");
            cut.Body.Add(Wall());
            var opening = new Opening("Hole");
            opening.Body.Add(new Block(At(-0.5, -0.5, 1), 1, 1, 1));
            cut.Openings.Add(opening);
            baked = Bake(cut);
            if (baked.Count != 1 || !(baked[0] is BrepObject cutBrep) || !cutBrep.BrepGeometry.IsSolid || Math.Abs(Volume(cutBrep) - 2.2e9) > 1e3 ||
                baked[0].Attributes.GetGroupList() != null)
                throw new InvalidOperationException("A wall with an opening must bake as one ungrouped Brep with the opening cut.");

            // A part of an assembly bakes with its own name, in the group of the assembly.
            var assembly = new Element("Stand", "IfcElementAssembly");
            assembly.Body.Add(Wall());
            var plate = new Element("Plate", "IfcPlate");
            plate.Body.Add(new Block(At(0, 0, 3), 1, 1, 0.1));
            assembly.Parts.Add(plate);
            baked = Bake(assembly);
            if (baked.Count != 2 || baked.Any(o => !(o is BrepObject)) || baked[1].Attributes.Name != "Plate" || baked[1].Attributes.GetUserString("IfcClass") != "IfcPlate" ||
                baked[0].Attributes.GetGroupList()?[0] != baked[1].Attributes.GetGroupList()?[0] || doc.Groups.FindIndex(baked[0].Attributes.GetGroupList()[0]).Name != "Stand")
                throw new InvalidOperationException("An assembly must bake its parts as Breps with their own names, grouped as the assembly.");

            // A type with a solid: a block of a Brep, placed by the instance.
            var type = new ElementType("Column type", "IfcColumnType");
            type.Body.Add(new Block(Affine.Identity, 0.3, 0.3, 3));
            var column = new Element("Column", "IfcColumn");
            column.PlaceType(type, Placement.Translation(2, 0, 0).ToAffine());
            baked = Bake(column);
            if (baked.Count != 1 || !(baked[0] is InstanceObject instance) || instance.InstanceDefinition.GetObjects().Length != 1 ||
                !(instance.InstanceDefinition.GetObjects()[0] is BrepObject definitionBrep) || Math.Abs(Volume(definitionBrep) - 0.27e9) > 1e3)
                throw new InvalidOperationException("A type with a solid must bake as a block of its Brep.");

            // Bake as meshes: one mesh per element, as 1.1; the setting survives a round trip.
            baked = Bake(wall, asMeshes: true);
            if (baked.Count != 1 || !(baked[0] is MeshObject) || baked[0].Attributes.GetGroupList() != null)
                throw new InvalidOperationException("Bake as meshes must bake one mesh per element.");
            var meshParameter = (IGH_Param)Activator.CreateInstance(parameterType);
            meshParameter.CreateAttributes();
            parameterType.GetProperty("BakeAsMeshes").SetValue(meshParameter, true);
            var reopened = (IGH_Param)Activator.CreateInstance(parameterType);
            reopened.CreateAttributes();
            var archive = new GH_Archive();
            if (!archive.AppendObject(meshParameter, "Element") || !archive.ExtractObject(reopened, "Element") || !(bool)parameterType.GetProperty("BakeAsMeshes").GetValue(reopened))
                throw new InvalidOperationException("The Bake as meshes setting must survive a round trip.");
            var fresh = (IGH_Param)Activator.CreateInstance(parameterType);
            if ((bool)parameterType.GetProperty("BakeAsMeshes").GetValue(fresh))
                throw new InvalidOperationException("Bake as meshes must be off by default.");

            // A Solid parameter bakes its Brep.
            var solidParameter = (IGH_Param)Activator.CreateInstance(plugin.GetType("IfcHopper.Types.SolidParam", throwOnError: true));
            solidParameter.CreateAttributes();
            solidParameter.AddVolatileData(new GH_Path(0), 0, Create(plugin, "SolidGoo", Wall()));
            var solidIds = new List<Guid>();
            ((IGH_BakeAwareObject)solidParameter).BakeGeometry(doc, solidIds);
            if (solidIds.Count != 1 || !(doc.Objects.FindId(solidIds[0]) is BrepObject solidBrep) || Math.Abs(Volume(solidBrep) - 2.4e9) > 1e3)
                throw new InvalidOperationException("A Solid parameter must bake its Brep.");
            Console.WriteLine("Solid bake checks passed: Breps, cut Breps, groups, blocks of Breps, Bake as meshes and Solid parameters.");
        }

        private static void CheckDocumentUnits(Assembly plugin)
        {
            var rhino = Builder.RhinoDocument();
            rhino.ModelUnitSystem = UnitSystem.Meters;
            var canvas = new Canvas();
            using (canvas.Document)
            {
                var storey = canvas.Ifc("Storey", 0, 0);
                Canvas.Set(storey, "Elevation", 2.0);
                var project = canvas.Ifc("Project", 0, 0);
                var qto = canvas.Ifc("Qto", 0, 0);
                Canvas.Set(qto, "Name", "Test quantities");
                Canvas.Set(qto, "Names", "Area");
                Canvas.Set(qto, "Values", 3.0);
                Canvas.Set(qto, "Kinds", "Area");
                canvas.Document.Enabled = true;
                canvas.Document.NewSolution(true, GH_SolutionMode.Silent);
                T Output<T>(IGH_DocumentObject component) => (T)Canvas.Output(component).VolatileData.AllData(true).Single().ScriptVariable();
                if (Output<Storey>(storey).Elevation != 2 || Output<Project>(project).Units.Length.Symbol != "m" ||
                    Output<QuantitySet>(qto).Quantities.Single().Value != 3)
                    throw new InvalidOperationException("The unit-aware component baselines were not solved in metres.");

                var solved = false;
                canvas.Document.SolutionEnd += (sender, args) => solved = true;
                rhino.ModelUnitSystem = UnitSystem.Millimeters;
                // Headless Rhino does not raise DocumentPropertiesChanged on this setter.
                var events = plugin.GetType("IfcHopper.ElementPreviews", throwOnError: true);
                events.GetMethod("RefreshUnits", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { canvas.Document, rhino });
                // A headless document has no canvas timer. Solve expired objects only,
                // so the test cannot pass unless the refresh expired their results.
                canvas.Document.NewSolution(false, GH_SolutionMode.Silent);
                if (!solved || Math.Abs(Output<Storey>(storey).Elevation - 0.002) > 1e-12 ||
                    Output<Project>(project).Units.Length.Symbol != "mm" ||
                    Math.Abs(Output<QuantitySet>(qto).Quantities.Single().Value - 0.000003) > 1e-12)
                    throw new InvalidOperationException("Storey, Project and Qto did not re-solve in the new Rhino units.");
            }
            rhino.ModelUnitSystem = UnitSystem.Meters;
        }

        private static void CheckCopy<T>(Assembly plugin, string type, T value, Action<T> mutate, Func<T, bool> intact)
        {
            var goo = Create(plugin, type, value);
            var archive = new GH_Archive();
            if (!archive.AppendObject(goo, "Value")) throw new InvalidOperationException($"{type} did not write.");
            var reopened = (IGH_Goo)Activator.CreateInstance(goo.GetType());
            if (!archive.ExtractObject(reopened, "Value") || !reopened.CastTo(out T upstream) || !intact(upstream))
                throw new InvalidOperationException($"{type} did not reopen with the saved value.");
            if (!reopened.Duplicate().CastTo(out T copy) || ReferenceEquals(upstream, copy))
                throw new InvalidOperationException($"{type} did not provide an independent copy.");
            mutate(copy);
            if (!intact(upstream)) throw new InvalidOperationException($"{type} changed its upstream value.");
        }

        private static IGH_Goo Create(Assembly plugin, string type, object value) =>
            (IGH_Goo)Activator.CreateInstance(plugin.GetType($"IfcHopper.Types.{type}", throwOnError: true), value);
    }
}
