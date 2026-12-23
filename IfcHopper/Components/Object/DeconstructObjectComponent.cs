using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Model;
using IfcHopper.Types;

namespace IfcHopper.Components
{
    public abstract class DeconstructObjectComponentBase : DeconstructComponentBase
    {
        private protected DeconstructObjectComponentBase()
          : base("Deconstruct Object", "DeObject",
              "Deconstructs an IFC element.",
              ComponentCategory.Object)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.secondary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddParameter(new ElementParam(), "Object", "O", "IfcHopper element.", GH_ParamAccess.item);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            RegisterCommonOutputs(pManager);
            pManager.AddTextParameter("Class", "C", "IFC class, e.g. IfcWall.", GH_ParamAccess.item);
            pManager.AddTextParameter("Type", "T", "Predefined type, or the object type when user defined.", GH_ParamAccess.item);
            if (KeepsSolids)
            {
                pManager.AddGeometryParameter("Geometry", "G",
                    "Body items in world coordinates: IfcHopper solids (e.g. extrusions) as solids, meshes as colour-free meshes. Where openings reach " +
                    "an item, it is a cut body: an IfcHopper solid that previews and casts as the item minus the openings (the file stores it uncut); " +
                    "Deconstruct Solid gives the uncut item and the cutting solids. Connected to a Geometry input, a cut body is written as a boolean " +
                    "difference, so its cuts belong to the body, not to openings.", GH_ParamAccess.list);
                pManager.AddColourParameter("Colour", "Col", "Surface colour of each item: its own style (IfcStyledItem), else the colour of the element's material; empty when neither is styled. Alpha holds the transparency.", GH_ParamAccess.list);
            }
            else
            {
                pManager.AddMeshParameter("Geometry", "G",
                    "Body geometry as colour-free meshes in world coordinates, with the openings subtracted (the body stored in the file is uncut); a mesh the openings remove entirely is left out. Read solids are faceted. Use Custom Preview with Colour or Material for explicit styling.", GH_ParamAccess.list);
                pManager.AddColourParameter("Colour", "Col", "Surface colour of each mesh: its own style (IfcStyledItem), else the colour of the element's material; empty when neither is styled. Alpha holds the transparency.", GH_ParamAccess.list);
            }
            pManager.AddParameter(new ElementParam(), "Parts", "P", "Elements this object is made of (IfcRelAggregates).", GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Openings", "Op", "Openings and recesses voiding the element (IfcRelVoidsElement); deconstruct them as objects.", GH_ParamAccess.list);
            pManager.AddParameter(new ElementParam(), "Fills", "Fi", "For an opening: the elements filling it, e.g. doors and windows (IfcRelFillsElement).", GH_ParamAccess.list);
            pManager.AddParameter(new MaterialParam(), "Material", "Mat", "Material of the element, or of its type when the element has none (IfcRelAssociatesMaterial).", GH_ParamAccess.item);
            pManager.AddParameter(new PropertySetParam(), ComponentPropertySets.Name, ComponentPropertySets.NickName, ComponentPropertySets.OutputDescription, GH_ParamAccess.list);
            ComponentClassifications.RegisterOutput(this);
            pManager.AddParameter(new ElementTypeParam(), "Element Type", "ET", "Type of the element (IfcRelDefinesByType).", GH_ParamAccess.item);
            RegisterPlacementOutput(pManager);
            ComponentAttributes.RegisterOutputs(this);
            RegisterLinearPlacementOutput(pManager);
            if (KeepsSolids) ComponentCurves.RegisterOutputs(this);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            ElementGoo goo = null;
            if (!ComponentInputs.TryGetValid(DA, 0, ref goo)) return;

            var element = goo.Value;
            SetCommonOutputs(DA, element);
            DA.SetData(3, element.IfcClass);
            DA.SetData(4, element.HasPredefinedType ? TypeOf(element) : element.ObjectType);
            if (KeepsSolids)
            {
                var items = ComponentGeometry.CutByOpenings(element);
                DA.SetDataList(5, items.Select(i => ComponentGeometry.ToGoo(i, DocumentUnits.For(this))));
                DA.SetDataList(6, items.Select(i => i.Colour ?? element.Material?.DisplayColour).Select(c => c == null ? null : new GH_Colour(DocumentGeometry.ToColor(c))));
            }
            else
            {
                // Shared with previews of the same element and reused across solves (#55); output copies, so downstream
                // components cannot change the cached meshes.
                var cut = CutBodies.Get(element, DocumentUnits.For(this));
                var body = cut.Body;
                if (cut.Failed) AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Some openings could not be subtracted; those meshes are uncut.");
                DA.SetDataList(5, body.Select(b => b.Mesh.DuplicateMesh()));
                DA.SetDataList(6, body.Select(b => b.Colour == null ? null : new GH_Colour(DocumentGeometry.ToColor(b.Colour))));
            }
            DA.SetDataList(7, element.Parts.Select(p => new ElementGoo(p)));
            DA.SetDataList(8, element.Openings.Select(o => new ElementGoo(o)));
            if (element is Opening opening) DA.SetDataList(9, opening.Fills.Select(f => new ElementGoo(f)));
            if (element.Material != null) DA.SetData(10, new MaterialGoo(element.Material));
            ComponentPropertySets.SetOutput(DA, 11, element);
            ComponentClassifications.SetOutput(this, DA, element);
            if (element.Type != null) DA.SetData(13, new ElementTypeGoo(element.Type));
            SetPlacement(DA, 14, element);
            ComponentAttributes.SetOutputs(this, DA, 15, element.Tag, element.Attributes, element.IfcClass);
            SetLinearPlacement(DA, element);
            if (KeepsSolids) ComponentCurves.SetOutputs(this, DA, element);

            if (element.SkippedGeometry.Count > 0)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, "Geometry not converted: " +
                    string.Join(", ", element.SkippedGeometry.GroupBy(s => s).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)));
        }

        /// <summary>Whether IfcHopper solids are kept (1.2), or faceted to meshes as the 1.0 version does.</summary>
        private protected virtual bool KeepsSolids => false;

        protected override Bitmap Icon => Properties.Resources.DeconstructObject;

    }
    /// <summary>The 1.0 Deconstruct Object: geometry faceted to meshes. Hidden; <see cref="DeconstructObjectComponentUpgrade"/> replaces it with <see cref="DeconstructObjectComponent"/>.</summary>
    public sealed class DeconstructObjectComponentV1 : DeconstructObjectComponentBase
    {
        public override GH_Exposure Exposure => GH_Exposure.hidden;

        public override Guid ComponentGuid => new Guid("e9b4a2d7-3c61-4f58-8d0e-6a2f7c1b5e93");
    }

    /// <summary>Deconstruct Object (1.2): IfcHopper solids are kept as solids.</summary>
    public sealed class DeconstructObjectComponent : DeconstructObjectComponentBase
    {
        private protected override bool KeepsSolids => true;

        public override Guid ComponentGuid => new Guid("b83f19a7-ada7-4229-81a9-d607dff63245");
    }

    /// <summary>Replaces the 1.0 Deconstruct Object with the 1.2 one in open definitions, keeping wires and values.</summary>
    public sealed class DeconstructObjectComponentUpgrade : ComponentUpgrade<DeconstructObjectComponentV1, DeconstructObjectComponent>
    {
    }
}
