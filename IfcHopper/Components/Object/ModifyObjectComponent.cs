using System;
using System.Collections.Generic;
using System.Drawing;
using IfcHopper.Core.Geometry;
using Grasshopper.Kernel;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public abstract class ModifyObjectComponentBase : ModifyComponentBase
    {
        private static class Input
        {
            public const int Object = 0;
            public const int Type = 3;
            public const int Geometry = 4;
            public const int Colour = 5;
            public const int Parts = 6;
            public const int Openings = 7;
            public const int Material = 8;
            public const int PropertySets = 9;
            public const int ElementType = 11;
            public const int Placement = 12;
            public const int Tag = 13;
        }

        private const int Output = 0;

        private protected ModifyObjectComponentBase()
          : base("Modify Object", "ModObject",
              "Edits an IFC element. Unconnected inputs keep their value; the GlobalId and class are kept.",
              ComponentCategory.Object)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        public override Rhino.Geometry.BoundingBox ClippingBox => ComponentPreview.ClippingBox(this);

        public override void DrawViewportMeshes(IGH_PreviewArgs args) => ComponentPreview.DrawMeshes(this, args);

        public override void DrawViewportWires(IGH_PreviewArgs args) => ComponentPreview.DrawWires(this, args);

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ElementParam(), "Object", "O", "IfcHopper element to edit.", GH_ParamAccess.item);
            RegisterCommonInputs(pManager);
            pManager[pManager.AddTextParameter("Type", "T", "New predefined type of the class. Unconnected: unchanged. Connected but empty: clears the type.", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddGeometryParameter(ComponentGeometry.Name, ComponentGeometry.NickName,
                (KeepsSolids ? "New body geometry in world coordinates (IfcHopper solids kept, other geometry faceted)" : "New body geometry in world coordinates, faceted to meshes") + "; replaces the body when written back. Unconnected: unchanged (moves with a new placement). Connected but empty: clears the body.", GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddColourParameter(ComponentGeometry.ColourName, ComponentGeometry.ColourNickName,
                "New surface colour of all geometry; alpha sets the transparency. A changed colour replaces the body when written back. Unconnected or connected but empty: unchanged (new geometry has no colour).", GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new ElementParam(), "Parts", "P", "Elements this object is made of." + ChildListNote, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new ElementParam(), ComponentOpenings.Name, ComponentOpenings.NickName, ComponentOpenings.ModifyDescription, GH_ParamAccess.list)].Optional = true;
            pManager[pManager.AddParameter(new MaterialParam(), ComponentMaterial.Name, ComponentMaterial.NickName, ComponentMaterial.ModifyDescription, GH_ParamAccess.item)].Optional = true;
            pManager[pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.ModifyDescription, GH_ParamAccess.list)].Optional = true;
            ComponentClassifications.RegisterInput(this, ComponentClassifications.ModifyDescription);
            pManager[pManager.AddParameter(new ElementTypeParam(), "Element Type", "ET",
                "New type of the object (IfcRelDefinesByType). An instance of its type becomes an instance of the new type in the same place, " +
                "like replacing a block; other objects keep their geometry. Connected but empty: removes the type (an instance keeps its geometry). " +
                "Unconnected: unchanged.", GH_ParamAccess.item)].Optional = true;
            ComponentPlacement.RegisterInput(this, ComponentPlacement.ModifyDescription);
            ComponentAttributes.RegisterInputs(this, true);
            if (KeepsSolids) ComponentCurves.RegisterInputs(this, true);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ElementParam(), "Object", "O", "Edited IfcHopper element.", GH_ParamAccess.item);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ElementGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, Input.Object, ref goo)) return;

            if (!ChildListsValid(DA, Input.Parts, Input.Openings)) return;

            var element = (Element)goo.Value.Copy();
            if (!ApplyCommon(DA, element)) return;
            ApplyType(DA, Input.Type, element);

            var oldPlacement = element.Placement;
            ApplyPlacement(DA, Input.Placement, element);
            if (ComponentInputs.IsSupplied(Params.Input[Input.Geometry]))
            {
                element.ReplaceBody(ComponentGeometry.Read(this, DA, Input.Geometry, KeepsSolids));
                // New geometry is given in world coordinates; the curves still move with a new placement.
                if (oldPlacement != null && element.Placement != oldPlacement && KeepsSolids)
                {
                    var move = element.Placement.Compose(Placement.World.RelativeTo(oldPlacement)).ToAffine();
                    MoveAll(element.Axis, move);
                    MoveAll(element.Footprint, move);
                }
            }
            else if (oldPlacement != null && element.Placement != oldPlacement) element.MoveGeometry(oldPlacement, element.Placement);
            if (KeepsSolids)
            {
                foreach (var (name, list) in new[] { (ComponentCurves.AxisName, element.Axis), (ComponentCurves.FootprintName, element.Footprint) })
                {
                    if (!ComponentCurves.IsSupplied(this, name)) continue;
                    var curves = ComponentCurves.Read(this, DA, name);
                    if (curves == null) return;
                    list.Clear();
                    list.AddRange(curves);
                }
                if (!ComponentCurves.CheckFootprint(this, element)) return;
            }

            var colour = ComponentGeometry.ReadColour(DA, Input.Colour);
            if (colour != null) element.SetColour(colour);
            if (ComponentInputs.TryReadChange(this, DA, Input.ElementType, out ElementTypeGoo type))
            {
                // Removing a type keeps the instance's geometry as its own.
                if (type != null && element.TypeTransform != null) element.PlaceType(type.Value, element.TypeTransform);
                else element.AssignType(type?.Value);
            }
            ReplaceList(DA, Input.Parts, element.Parts);
            if (ComponentInputs.IsSupplied(Params.Input[Input.Openings]))
            {
                element.Openings.Clear();
                element.Openings.AddRange(ComponentOpenings.Read(this, DA, Input.Openings));
            }
            ComponentMaterial.Modify(this, DA, Input.Material, element.SetMaterial);
            ComponentPropertySets.Apply(this, DA, Input.PropertySets, element);
            ComponentClassifications.Apply(this, DA, element);

            if (!ComponentAttributes.Apply(this, DA, Input.Tag, element.IfcClass, t => element.Tag = t, element.Attributes)) return;
            DA.SetData(Output, new ElementGoo(element));
        }

        private static void MoveAll(List<CompositeCurve> curves, Affine move)
        {
            for (int i = 0; i < curves.Count; i++) curves[i] = curves[i].Transform(move);
        }

        /// <summary>Whether IfcHopper solids are kept (1.2), or faceted to meshes as the 1.0 version does.</summary>
        private protected virtual bool KeepsSolids => false;

        protected override Bitmap Icon => Properties.Resources.ModifyObject;

    }
    /// <summary>The 1.0 Modify Object: geometry faceted to meshes. Hidden; <see cref="ModifyObjectComponentUpgrade"/> replaces it with <see cref="ModifyObjectComponent"/>.</summary>
    public sealed class ModifyObjectComponentV1 : ModifyObjectComponentBase
    {
        public override GH_Exposure Exposure => GH_Exposure.hidden;

        public override Guid ComponentGuid => new Guid("3e7a1d9c-b2f6-48c5-a1e3-6b9f0d4c7e28");
    }

    /// <summary>Modify Object (1.2): IfcHopper solids are kept as solids.</summary>
    public sealed class ModifyObjectComponent : ModifyObjectComponentBase
    {
        private protected override bool KeepsSolids => true;

        public override Guid ComponentGuid => new Guid("07779e72-aab2-46e7-9fc1-fca88c27f7ea");
    }

    /// <summary>Replaces the 1.0 Modify Object with the 1.2 one in open definitions, keeping wires and values.</summary>
    public sealed class ModifyObjectComponentUpgrade : ComponentUpgrade<ModifyObjectComponentV1, ModifyObjectComponent>
    {
    }
}
