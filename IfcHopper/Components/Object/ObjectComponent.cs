using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.DocObjects;

namespace IfcHopper.Components
{
    public abstract class ObjectComponentBase : CollapsibleComponent
    {
        private static class Input
        {
            public const int Class = 0;
            public const int Name = 1;
            public const int Description = 2;
            public const int Type = 3;
            public const int Geometry = 4;
            public const int Colour = 5;
            public const int Parts = 6;
            public const int Openings = 7;
            public const int Material = 8;
            public const int PropertySets = 9;
            public const int ElementType = 11;
            public const int Placement = 12;
            public const int GlobalId = 13;
            public const int Tag = 14;
        }

        private const int Output = 0;

        private protected ObjectComponentBase()
          : base("Object", "Object",
              "Creates an IFC element (any instantiable IfcElement subclass, e.g. IfcWall). Connect it to a storey or facility part.",
              ComponentCategory.Tab, ComponentCategory.Object)
        {
        }

        public override Rhino.Geometry.BoundingBox ClippingBox => ComponentPreview.ClippingBox(this);

        public override void DrawViewportMeshes(IGH_PreviewArgs args) => ComponentPreview.DrawMeshes(this, args);

        public override void DrawViewportWires(IGH_PreviewArgs args) => ComponentPreview.DrawWires(this, args);

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddTextParameter("Class", "C", "IFC element class, e.g. IfcWall, IfcSlab, IfcColumn, IfcBeam.", GH_ParamAccess.item, Element.DefaultIfcClass);
            pManager.AddTextParameter("Name", "N", "Object name.", GH_ParamAccess.item, Element.DefaultName);
            pManager[pManager.AddTextParameter("Description", "D", "Object description.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddTextParameter("Type", "T", "Predefined type of the class (e.g. SOLIDWALL for IfcWall). Other values are written as USERDEFINED with the value as object type.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddGeometryParameter(ComponentGeometry.Name, ComponentGeometry.NickName, KeepsSolids ? ComponentGeometry.BodyDescription : ComponentGeometry.Description, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddColourParameter(ComponentGeometry.ColourName, ComponentGeometry.ColourNickName, ComponentGeometry.ColourDescription, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new ElementParam(), "Parts", "P", "Elements this object is made of (IfcRelAggregates), e.g. the members of an IfcElementAssembly.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new ElementParam(), ComponentOpenings.Name, ComponentOpenings.NickName, ComponentOpenings.Description, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new MaterialParam(), ComponentMaterial.Name, ComponentMaterial.NickName, ComponentMaterial.Description, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.Description, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.Description);
            pManager[pManager.AddParameter(new ElementTypeParam(), "Element Type", "ET",
                "Type of the object (IfcRelDefinesByType). Without geometry the object is an instance of the type at its placement (IfcMappedItem); " +
                "with geometry it keeps its own. A single block instance as geometry makes the object an instance of the block's type instead. " +
                "Sets the class when Class is not given.", GH_ParamAccess.item)].Optional = true;
            ComponentPlacement.RegisterInput(this, ComponentPlacement.Description + " For a block instance, empty means the block's insertion plane.");
            pManager[pManager.AddTextParameter(ComponentGlobalId.Name, ComponentGlobalId.NickName, ComponentGlobalId.Description, GH_ParamAccess.item)].Optional = true;
            ComponentAttributes.RegisterInputs(this, false);
            if (KeepsSolids) ComponentCurves.RegisterInputs(this, false);
        }

        /// <summary>Types made from block definitions in this solution, so instances of one block share one type.</summary>
        private readonly Dictionary<(Guid, string), ElementType> _blockTypes = new Dictionary<(Guid, string), ElementType>();

        protected override void BeforeSolveInstance()
        {
            _blockTypes.Clear();
            base.BeforeSolveInstance();
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ElementParam(), "Object", "O", "IfcHopper element.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            string className = null, name = null, description = null, type = null;
            if (!DA.GetData(Input.Class, ref className)) return;
            if (!DA.GetData(Input.Name, ref name)) return;
            DA.GetData(Input.Description, ref description);
            DA.GetData(Input.Type, ref type);

            ElementTypeGoo typeGoo = null;
            var elementType = ComponentInputs.TryGetValid(DA, Input.ElementType, ref typeGoo) ? typeGoo.Value : null;
            // Class has a default value (persistent data), so ComponentInputs.IsSupplied cannot tell it from a user value;
            // an unwired Class still holding the default lets the type choose the class.
            if (elementType != null && Params.Input[Input.Class].SourceCount == 0 && className == Element.DefaultIfcClass)
                className = PluginBackend.Schema.ElementClassOf(elementType.IfcClass) ?? className;

            var ifcClass = PluginBackend.Schema.FindElementClass(className);
            if (ifcClass == null)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"'{className}' is not an instantiable IFC element class (e.g. IfcWall, IfcSlab, IfcColumn).");
                return;
            }
            if (string.IsNullOrWhiteSpace(name))
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Name cannot be empty.");
                return;
            }

            var element = new Element(name.Trim(), ifcClass, PluginBackend.Schema) { Description = ComponentInputs.NormalizeText(description) };
            if (!string.IsNullOrWhiteSpace(type))
            {
                if (!element.HasPredefinedType)
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"{ifcClass} has no predefined type; Type is ignored.");
                else if (!element.SetType(type))
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Remark,
                        $"'{type}' is not a predefined type of {ifcClass} ({string.Join(", ", element.PredefinedTypes)}); written as USERDEFINED.");
            }

            var globalId = ComponentGlobalId.Resolve(this, DA, Input.GlobalId);
            if (globalId == null) return;
            element.GlobalId = globalId;
            element.Placement = ComponentPlacement.Read(this, DA, Input.Placement);
            var colour = ComponentGeometry.ReadColour(DA, Input.Colour);
            var geometry = new List<IGH_GeometricGoo>();
            var units = DocumentUnits.For(this);
            DA.GetDataList(Input.Geometry, geometry);
            geometry.RemoveAll(g => g == null);

            if (elementType == null && geometry.Count == 1 && geometry[0] is GH_InstanceReference instance && DocumentBlocks.Find(instance, units) is InstanceDefinition block)
            {
                var typeClass = PluginBackend.Schema.TypeClassOf(ifcClass) ?? "IfcBuildingElementProxyType";
                if (!_blockTypes.TryGetValue((block.Id, typeClass), out elementType))
                    _blockTypes[(block.Id, typeClass)] = elementType = DocumentBlocks.TypeOf(block, typeClass, units);
                var transform = DocumentBlocks.ToAffine(instance.Value.Xform, units);
                element.Placement = element.Placement ?? DocumentBlocks.PlacementOf(transform);
                element.PlaceType(elementType, transform);
                if (colour != null) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Colour is ignored for block instances: colour the block's objects instead.");
            }
            else
            {
                var meshes = ComponentGeometry.Read(this, geometry, KeepsSolids).Select(m => colour == null ? m : m.WithColour(colour)).ToList();
                if (elementType != null && meshes.Count == 0) element.PlaceType(elementType, (element.Placement ?? Placement.World).ToAffine());
                else
                {
                    element.Body.AddRange(meshes);
                    element.AssignType(elementType);
                }
            }
            var parts = new List<ElementGoo>();
            DA.GetDataList(Input.Parts, parts);
            element.Parts.AddRange(parts.Where(p => p != null && p.IsValid).Select(p => p.Value));
            element.Openings.AddRange(ComponentOpenings.Read(this, DA, Input.Openings));
            ComponentMaterial.Apply(DA, Input.Material, element.SetMaterial);
            ComponentPropertySets.Apply(this, DA, Input.PropertySets, element);
            ComponentClassifications.Apply(this, DA, element);
            if (!ComponentAttributes.Apply(this, DA, Input.Tag, element.IfcClass, t => element.Tag = t, element.Attributes)) return;
            if (KeepsSolids)
            {
                var axis = ComponentCurves.Read(this, DA, ComponentCurves.AxisName);
                var footprint = ComponentCurves.Read(this, DA, ComponentCurves.FootprintName);
                if (axis == null || footprint == null) return;
                element.Axis.AddRange(axis);
                element.Footprint.AddRange(footprint);
                if (!ComponentCurves.CheckFootprint(this, element)) return;
            }
            DA.SetData(Output, new ElementGoo(element));
        }

        /// <summary>Whether IfcHopper solids are kept (1.2), or faceted to meshes as the 1.0 version does.</summary>
        private protected virtual bool KeepsSolids => false;

        protected override Bitmap Icon => Properties.Resources.Element;

    }
    /// <summary>The 1.0 Object: geometry faceted to meshes. Hidden; <see cref="ObjectComponentUpgrade"/> replaces it with <see cref="ObjectComponent"/>.</summary>
    public sealed class ObjectComponentV1 : ObjectComponentBase
    {
        public override GH_Exposure Exposure => GH_Exposure.hidden;

        public override Guid ComponentGuid => new Guid("5d1c8e3a-b7f2-4964-a0d5-e9c3f6b2a871");
    }

    /// <summary>Object (1.2): IfcHopper solids are kept as solids.</summary>
    public sealed class ObjectComponent : ObjectComponentBase
    {
        private protected override bool KeepsSolids => true;

        public override Guid ComponentGuid => new Guid("c0b82889-5602-4fca-abdc-cb533267cdce");
    }

    /// <summary>Replaces the 1.0 Object with the 1.2 one in open definitions, keeping wires and values.</summary>
    public sealed class ObjectComponentUpgrade : ComponentUpgrade<ObjectComponentV1, ObjectComponent>
    {
    }
}
