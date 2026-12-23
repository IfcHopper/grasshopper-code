using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>Base of the CSG primitive components: Position, the dimensions in document units, the Solid and Brep outputs.</summary>
    public abstract class CsgPrimitiveComponent : SweptSolidComponent
    {
        protected CsgPrimitiveComponent(string name, string nickname, string description) : base(name, nickname, description)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.tertiary;

        /// <summary>Adds a dimension input, in document units.</summary>
        protected static void AddLength(GH_InputParamManager pManager, string name, string nickname, string description) =>
            pManager.AddNumberParameter(name, nickname, description + ", in document units; positive.", GH_ParamAccess.item);

        /// <summary>Makes the primitive from the position and the dimensions of inputs 1 and later, in metres.</summary>
        private protected abstract CsgPrimitive Create(Affine position, double[] metres);

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var units = DocumentUnits.For(this);
            if (!GetPositionInput(DA, 0, units, out var position)) return;
            var metres = new double[Params.Input.Count - 1];
            for (int i = 0; i < metres.Length; i++)
            {
                double value = 0;
                if (!DA.GetData(i + 1, ref value)) return;
                metres[i] = units.ToMetres(value);
            }
            SetSolidOutputs(DA, () => Create(position, metres));
        }
    }

    /// <summary>A block (IfcBlock).</summary>
    public class BlockComponent : CsgPrimitiveComponent
    {
        public BlockComponent()
          : base("Block", "Block", "A rectangular box (IfcBlock), a CSG primitive: from the origin of Position along its X, Y and Z axes.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddPosition(pManager, "Plane of the box: its origin is a corner, its axes the edges from it. World XY by default.");
            AddLength(pManager, "X Length", "X", "Size along the X axis of Position");
            AddLength(pManager, "Y Length", "Y", "Size along the Y axis of Position");
            AddLength(pManager, "Z Length", "Z", "Size along the Z axis of Position");
        }

        private protected override CsgPrimitive Create(Affine position, double[] m) => new Block(position, m[0], m[1], m[2]);

        protected override Bitmap Icon => Properties.Resources.Block;

        public override Guid ComponentGuid => new Guid("c4088813-db55-464c-8d33-8827237af1f7");
    }

    /// <summary>A rectangular pyramid (IfcRectangularPyramid).</summary>
    public class PyramidComponent : CsgPrimitiveComponent
    {
        public PyramidComponent()
          : base("Pyramid", "Pyramid",
              "A pyramid on a rectangular base (IfcRectangularPyramid), a CSG primitive: the base from the origin of Position along its X and Y axes, the apex above its middle.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddPosition(pManager, "Plane of the base: its origin is a corner of the base, its Z axis points to the apex. World XY by default.");
            AddLength(pManager, "X Length", "X", "Size of the base along the X axis of Position");
            AddLength(pManager, "Y Length", "Y", "Size of the base along the Y axis of Position");
            AddLength(pManager, "Height", "H", "Height of the apex above the base");
        }

        private protected override CsgPrimitive Create(Affine position, double[] m) => new RectangularPyramid(position, m[0], m[1], m[2]);

        protected override Bitmap Icon => Properties.Resources.Pyramid;

        public override Guid ComponentGuid => new Guid("e02205bb-0fb6-46e4-9c25-1cca7fb7d474");
    }

    /// <summary>A right circular cone (IfcRightCircularCone).</summary>
    public class ConeComponent : CsgPrimitiveComponent
    {
        public ConeComponent()
          : base("Cone", "Cone", "A right circular cone (IfcRightCircularCone), a CSG primitive: its base centred on the origin of Position, the apex on its Z axis.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddPosition(pManager, "Plane of the base: its origin is the centre of the base, its Z axis points to the apex. World XY by default.");
            AddLength(pManager, "Height", "H", "Height of the apex above the base");
            AddLength(pManager, "Bottom Radius", "R", "Radius of the base");
        }

        private protected override CsgPrimitive Create(Affine position, double[] m) => new RightCircularCone(position, m[0], m[1]);

        protected override Bitmap Icon => Properties.Resources.Cone;

        public override Guid ComponentGuid => new Guid("84146ea1-c16f-492f-9e92-1f22291bd9a9");
    }

    /// <summary>A right circular cylinder (IfcRightCircularCylinder).</summary>
    public class CylinderComponent : CsgPrimitiveComponent
    {
        public CylinderComponent()
          : base("Cylinder", "Cyl", "A right circular cylinder (IfcRightCircularCylinder), a CSG primitive: its base centred on the origin of Position, its axis the Z axis.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddPosition(pManager, "Plane of the base: its origin is the centre of the base, its Z axis the cylinder's axis. World XY by default.");
            AddLength(pManager, "Height", "H", "Distance between the base and the top");
            AddLength(pManager, "Radius", "R", "Radius of the cylinder");
        }

        private protected override CsgPrimitive Create(Affine position, double[] m) => new RightCircularCylinder(position, m[0], m[1]);

        protected override Bitmap Icon => Properties.Resources.Cylinder;

        public override Guid ComponentGuid => new Guid("6aa04f2e-33bf-41dc-a3ea-0cf59f41b9ff");
    }

    /// <summary>A sphere (IfcSphere).</summary>
    public class SphereComponent : CsgPrimitiveComponent
    {
        public SphereComponent()
          : base("Sphere", "Sph", "A sphere (IfcSphere), a CSG primitive, centred on the origin of Position.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            AddPosition(pManager, "Plane whose origin is the centre of the sphere. World XY by default.");
            AddLength(pManager, "Radius", "R", "Radius of the sphere");
        }

        private protected override CsgPrimitive Create(Affine position, double[] m) => new CsgSphere(position, m[0]);

        protected override Bitmap Icon => Properties.Resources.Sphere;

        public override Guid ComponentGuid => new Guid("28b3c038-f29f-4f54-bf33-6e6f0c1dd46b");
    }

    /// <summary>Base of Solid Boolean and Clip: operands from geometry inputs, and the Solid and Brep outputs.</summary>
    public abstract class SolidOperationComponent : SweptSolidComponent
    {
        protected SolidOperationComponent(string name, string nickname, string description) : base(name, nickname, description)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.quarternary;

        /// <summary>The body item of a geometry input: an IfcHopper solid as it is, a closed Brep as an advanced Brep, a mesh as a mesh.</summary>
        private protected bool GetOperand(IGH_DataAccess DA, int index, out BodyItem item)
        {
            item = null;
            IGH_GeometricGoo goo = null;
            if (!DA.GetData(index, ref goo) || goo == null) return false;
            var items = ComponentGeometry.Read(this, new[] { goo }, keepSolids: true);
            if (items.Count != 1)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, $"{Params.Input[index].Name} must be one solid, closed Brep or closed mesh.");
                return false;
            }
            item = items[0];
            return true;
        }
    }

    /// <summary>Union, difference or intersection of two solids.</summary>
    public class SolidBooleanComponent : SolidOperationComponent
    {
        public SolidBooleanComponent()
          : base("Solid Boolean", "SBool",
              "Union, difference or intersection of two solids (IfcBooleanResult). A difference is a cut body, as Deconstruct Object gives for an element with openings.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGeometryParameter("A", "A", "First operand: an IfcHopper solid, a closed Brep or a closed mesh. The result takes its colour.", GH_ParamAccess.item);
            pManager.AddGeometryParameter("B", "B", "Second operand, in the same coordinates: what is added, subtracted or intersected.", GH_ParamAccess.item);
            pManager.AddIntegerParameter("Operation", "O", "0 union (default), 1 difference (A minus B), 2 intersection.", GH_ParamAccess.item, 0);
            if (pManager[2] is Param_Integer operation)
            {
                operation.AddNamedValue("Union", 0);
                operation.AddNamedValue("Difference", 1);
                operation.AddNamedValue("Intersection", 2);
            }
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            if (!GetOperand(DA, 0, out var first) || !GetOperand(DA, 1, out var second)) return;
            var operation = 0;
            DA.GetData(2, ref operation);
            if (operation < 0 || operation > 2)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Operation must be 0 (union), 1 (difference) or 2 (intersection).");
                return;
            }
            SetSolidOutputs(DA, () => operation == 1 ? new CutBody(first, new[] { second })
                : (BodyItem)new BooleanResult(operation == 0 ? BooleanOperation.Union : BooleanOperation.Intersection, first, second));
            if (operation != 1 && BooleanResult.MeshBoolean == null)
                AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, "Rhino's mesh booleans are not available, so the solid previews approximately.");
        }

        protected override Bitmap Icon => Properties.Resources.SolidBoolean;

        public override Guid ComponentGuid => new Guid("c9efa3f2-0e75-4ca9-8cce-3a0288163f25");
    }

    /// <summary>A half space (IfcHalfSpaceSolid, IfcBoxedHalfSpace, IfcPolygonalBoundedHalfSpace) for Clip.</summary>
    public class HalfSpaceComponent : IfcComponent
    {
        public HalfSpaceComponent()
          : base("Half Space", "HSpace",
              "The space on one side of a plane, for Clip: plain (IfcHalfSpaceSolid), with an enclosing box (IfcBoxedHalfSpace), or limited to a closed polyline (IfcPolygonalBoundedHalfSpace).",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
        }

        public override GH_Exposure Exposure => GH_Exposure.quarternary;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddPlaneParameter("Plane", "P", "The plane bounding the half space. The half space is the side its Z axis points into (what Clip cuts away).", GH_ParamAccess.item, Plane.WorldXY);
            pManager.AddBooleanParameter("Flip", "F", "True takes the other side of the plane: the side its Z axis points away from (IFC's AgreementFlag true). False by default.", GH_ParamAccess.item, false);
            pManager.AddCurveParameter("Boundary", "B",
                "Optional closed planar polyline: the half space is limited to the prism of this polyline, extended without end square to its plane (IfcPolygonalBoundedHalfSpace). Its plane must not be square to Plane.",
                GH_ParamAccess.item);
            pManager.AddBoxParameter("Box", "Bx",
                "Optional box enclosing the result of the clipping, in world coordinates (IfcBoxedHalfSpace); its world-aligned bounding box is written. It helps viewers' computation and does not change the result.",
                GH_ParamAccess.item);
            pManager[2].Optional = true;
            pManager[3].Optional = true;
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager) =>
            pManager.AddParameter(new HalfSpaceParam(), "Half Space", "H", "IfcHopper half space, for Clip.", GH_ParamAccess.item);

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var units = DocumentUnits.For(this);
            var plane = Plane.WorldXY;
            if (!DA.GetData(0, ref plane)) return;
            if (!plane.IsValid)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Plane is not a valid plane.");
                return;
            }
            var flip = false;
            DA.GetData(1, ref flip);
            Curve boundary = null;
            var box = Box.Unset;
            var hasBoundary = DA.GetData(2, ref boundary) && boundary != null;
            var hasBox = DA.GetData(3, ref box) && box.IsValid;
            if (hasBoundary && hasBox)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "A half space has either a Boundary or a Box, not both.");
                return;
            }
            var position = HalfSpaceGoo.ToAffine(plane, units);
            try
            {
                HalfSpace halfSpace;
                if (hasBoundary)
                {
                    if (!boundary.TryGetPolyline(out var polyline) || !polyline.IsClosed || !boundary.TryGetPlane(out var boundaryPlane, Math.Max(units.FromMetres(units.ToleranceMetres), 1e-6)))
                    {
                        AddRuntimeMessage(GH_RuntimeMessageLevel.Error, "Boundary must be a closed planar polyline.");
                        return;
                    }
                    var points = polyline.Take(polyline.Count - 1).Select(p =>
                    {
                        boundaryPlane.ClosestParameter(p, out var u, out var v);
                        return new[] { units.ToMetres(u), units.ToMetres(v) };
                    });
                    halfSpace = new PolygonalBoundedHalfSpace(position, flip, HalfSpaceGoo.ToAffine(boundaryPlane, units), points);
                }
                else if (hasBox)
                {
                    var bounds = box.BoundingBox;
                    halfSpace = new BoxedHalfSpace(position, flip, new[] { units.ToMetres(bounds.Min.X), units.ToMetres(bounds.Min.Y), units.ToMetres(bounds.Min.Z) },
                        new[] { units.ToMetres(bounds.Max.X - bounds.Min.X), units.ToMetres(bounds.Max.Y - bounds.Min.Y), units.ToMetres(bounds.Max.Z - bounds.Min.Z) });
                }
                else halfSpace = new HalfSpace(position, flip);
                DA.SetData(0, new HalfSpaceGoo(halfSpace));
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
            }
        }

        protected override Bitmap Icon => Properties.Resources.HalfSpace;

        public override Guid ComponentGuid => new Guid("b14d64ee-2ab9-4956-ac56-c40b8cf9b005");
    }

    /// <summary>Clipping of a solid by half spaces (IfcBooleanClippingResult).</summary>
    public class ClipComponent : SolidOperationComponent
    {
        public ClipComponent()
          : base("Clip", "Clip",
              "Cuts half spaces away from a solid (IfcBooleanClippingResult for swept solids, else IfcBooleanResult with DIFFERENCE): a wall trimmed under a roof, a beam cut to a mitre.")
        {
        }

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            pManager.AddGeometryParameter("Solid", "S", "The solid to clip: an IfcHopper solid, a closed Brep or a closed mesh. The result takes its colour.", GH_ParamAccess.item);
            pManager.AddParameter(new HalfSpaceParam(), "Half Spaces", "H", "Half spaces to cut away, in order.", GH_ParamAccess.list);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            if (!GetOperand(DA, 0, out var body)) return;
            var goos = new List<HalfSpaceGoo>();
            if (!DA.GetDataList(1, goos)) return;
            var halfSpaces = goos.Where(g => g?.Value != null).Select(g => g.Value).ToList();
            if (halfSpaces.Count == 0) return;
            SetSolidOutputs(DA, () => new ClippedSolid(body, halfSpaces));
        }

        protected override Bitmap Icon => Properties.Resources.Clip;

        public override Guid ComponentGuid => new Guid("626d6328-a7de-4224-b28d-cd931d6b3da1");
    }
}
