using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public abstract class DeconstructElementTypeComponentBase : DeconstructComponentBase
    {
        private protected DeconstructElementTypeComponentBase()
          : base("Deconstruct Element Type", "DeType",
              "Deconstructs an IFC element type. Its geometry is in type coordinates, like a block definition; occurrences place it.",
              ComponentCategory.Object)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ElementTypeParam(), "Element Type", "ET", "IfcHopper element type.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            RegisterCommonOutputs(pManager);
            pManager.AddTextParameter("Class", "C", "IFC class, e.g. IfcWallType.", GH_ParamAccess.item);
            pManager.AddTextParameter("Type", "T", "Predefined type, or the element type when user defined.", GH_ParamAccess.item);
            if (KeepsSolids)
            {
                pManager.AddGeometryParameter("Geometry", "G", "Body items of the representation maps in type coordinates: IfcHopper solids as solids, meshes as colour-free meshes.", GH_ParamAccess.list);
                pManager.AddColourParameter("Colour", "Col", "Surface colour of each item: its own style (IfcStyledItem), else the colour of the type's material; empty when neither is styled. Alpha holds the transparency.", GH_ParamAccess.list);
            }
            else
            {
                pManager.AddMeshParameter("Geometry", "G", "Body geometry of the representation maps as colour-free meshes in type coordinates. Read solids are faceted. Use Custom Preview with Colour or Material for explicit styling.", GH_ParamAccess.list);
                pManager.AddColourParameter("Colour", "Col", "Surface colour of each mesh: its own style (IfcStyledItem), else the colour of the type's material; empty when neither is styled. Alpha holds the transparency.", GH_ParamAccess.list);
            }
            pManager.AddParameter(new MaterialParam(), "Material", "Mat", "Material of the type (IfcRelAssociatesMaterial).", GH_ParamAccess.item);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.OutputDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterOutput(this);
            ComponentAttributes.RegisterOutputs(this);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ElementTypeGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var type = goo.Value;
            SetCommonOutputs(DA, type);
            DA.SetData(3, type.IfcClass);
            DA.SetData(4, type.HasPredefinedType ? TypeOf(type) : type.ObjectType);
            var units = DocumentUnits.For(this);
            if (KeepsSolids)
            {
                DA.SetDataList(5, type.Body.Select(i => ComponentGeometry.ToGoo(i, units)));
                DA.SetDataList(6, type.Body.Select(i => i.Colour ?? type.Material?.DisplayColour).Select(c => c == null ? null : new GH_Colour(DocumentGeometry.ToColor(c))));
            }
            else
            {
                DA.SetDataList(5, type.Body.Select(i => DocumentGeometry.ToRhino(i.ToMesh(), units)));
                DA.SetDataList(6, type.Body.Select(i => i.ToMesh()).Select(type.DisplayColour).Select(c => c == null ? null : new GH_Colour(DocumentGeometry.ToColor(c))));
            }
            if (type.Material != null) DA.SetData(7, new MaterialGoo(type.Material));
            ComponentPropertySets.SetOutput(DA, 8, type);
            ComponentClassifications.SetOutput(this, DA, type);
            ComponentAttributes.SetOutputs(this, DA, 10, type.Tag, type.Attributes, type.IfcClass);

            if (type.SkippedGeometry.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Geometry not converted: " +
                    string.Join(", ", type.SkippedGeometry.GroupBy(s => s).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)));
        }

        /// <summary>Whether IfcHopper solids are kept (1.2), or faceted to meshes as the 1.0 version does.</summary>
        private protected virtual bool KeepsSolids => false;

        protected override Bitmap Icon => Properties.Resources.DeconstructElementType;

    }
    /// <summary>The 1.0 Deconstruct Element Type: geometry faceted to meshes. Hidden; <see cref="DeconstructElementTypeComponentUpgrade"/> replaces it with <see cref="DeconstructElementTypeComponent"/>.</summary>
    public sealed class DeconstructElementTypeComponentV1 : DeconstructElementTypeComponentBase
    {
        public override GH_Exposure Exposure => GH_Exposure.hidden;

        public override Guid ComponentGuid => new Guid("a3e6b9d1-2c47-4f8a-b05e-7d93c1f4e268");
    }

    /// <summary>Deconstruct Element Type (1.2): IfcHopper solids are kept as solids.</summary>
    public sealed class DeconstructElementTypeComponent : DeconstructElementTypeComponentBase
    {
        private protected override bool KeepsSolids => true;

        public override Guid ComponentGuid => new Guid("5ae566e5-d701-496b-8c6c-0207deda2b4c");
    }

    /// <summary>Replaces the 1.0 Deconstruct Element Type with the 1.2 one in open definitions, keeping wires and values.</summary>
    public sealed class DeconstructElementTypeComponentUpgrade : ComponentUpgrade<DeconstructElementTypeComponentV1, DeconstructElementTypeComponent>
    {
    }
}
