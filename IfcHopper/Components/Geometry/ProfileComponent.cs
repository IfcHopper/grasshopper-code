using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Types;
using Rhino.Geometry;

namespace IfcHopper.Components
{
    /// <summary>
    /// A parameterised profile (rectangle, I, L, …): the type is chosen from the context menu and the inputs are its dimensions, in IFC
    /// attribute order, followed by Position and Name.
    /// </summary>
    /// <remarks>
    /// The type is saved with the definition ("ProfileType", the IFC entity name) and read before the parameters, so saved wires and
    /// values find inputs of the same type. Changing the type keeps the wires of inputs with the same name (Position, Name, shared
    /// dimensions) and is recorded for undo.
    /// </remarks>
    public class ProfileComponent : IfcComponent, IGH_VariableParameterComponent
    {
        private const string TypeKey = "ProfileType";
        private static readonly ProfileType DefaultType = ProfileType.Find("Rectangle");

        private ProfileType _type = DefaultType;

        public ProfileComponent()
          : base("Profile", "Profile",
              "Creates a parameterised profile (IfcParameterizedProfileDef subtypes): choose the type (rectangle, I, L, T, U, C, Z, …) from the " +
              "context menu; the inputs become its dimensions. Lengths in document units, slopes in radians (or degrees, from each input's menu). " +
              "The profile is centred on its bounding box in the XY plane, as IFC defines it.",
              ComponentCategory.Tab, ComponentCategory.Geometry)
        {
            Message = _type.Name;
        }

        /// <summary>The chosen type.</summary>
        internal ProfileType Type => _type;

        protected override void RegisterInputParams(GH_InputParamManager pManager)
        {
            foreach (var parameter in CreateInputs(DefaultType)) pManager.AddParameter(parameter);
        }

        protected override void RegisterOutputParams(GH_OutputParamManager pManager)
        {
            pManager.AddParameter(new ProfileParam(), "Profile", "Pf", "IfcHopper profile, previewed in the world XY plane.", GH_ParamAccess.item);
        }

        private static IEnumerable<IGH_Param> CreateInputs(ProfileType type)
        {
            foreach (var dimension in type.Dimensions)
            {
                var unit = dimension.Kind == ProfileDimensionKind.Angle ? "Angle (radians unless set to degrees)" : "Length in document units";
                var optional = dimension.IsOptional ? " Optional." : "";
                yield return new Param_Number
                {
                    Name = dimension.DisplayName,
                    NickName = dimension.Nickname,
                    Description = $"{dimension.Description} {unit} ({type.IfcClass}.{dimension.Name}).{optional}",
                    Access = GH_ParamAccess.item,
                    Optional = dimension.IsOptional,
                    AngleParameter = dimension.Kind == ProfileDimensionKind.Angle,
                };
            }
            yield return new Param_Plane
            {
                Name = "Position",
                NickName = "P",
                Description = "Position of the profile in its XY plane: a plane parallel to world XY, facing up; its origin and X axis move and turn " +
                    "the profile. Empty: centred on the origin.",
                Access = GH_ParamAccess.item,
                Optional = true,
            };
            yield return new Param_String
            {
                Name = "Name",
                NickName = "N",
                Description = "Profile name (ProfileName), e.g. a section designation such as HEA 200. Optional.",
                Access = GH_ParamAccess.item,
                Optional = true,
            };
        }

        protected override void AppendAdditionalComponentMenuItems(ToolStripDropDown menu)
        {
            base.AppendAdditionalComponentMenuItems(menu);
            var types = Menu_AppendItem(menu, "Profile type");
            foreach (var type in ProfileType.All)
            {
                var item = Menu_AppendItem(types.DropDown, type.Name, (s, e) => SetType(type), true, type == _type);
                item.ToolTipText = $"{type.Description} ({type.IfcClass})";
            }
        }

        /// <summary>Switches to <paramref name="type"/>, keeping the parameters (and so the wires and values) of inputs with the same name.</summary>
        internal void SetType(ProfileType type)
        {
            if (type == _type) return;
            RecordUndoEvent($"Profile type {type.Name}");
            Rebuild(type);
            ExpireSolution(true);
        }

        private void Rebuild(ProfileType type)
        {
            _type = type;
            Message = type.Name;
            var old = Params.Input.ToList();
            var inputs = CreateInputs(type).Select(fresh => old.FirstOrDefault(p => p.Name == fresh.Name && p.GetType() == fresh.GetType()) is IGH_Param kept
                ? Updated(kept, fresh) : fresh).ToList();
            foreach (var parameter in old.Where(p => !inputs.Contains(p))) Params.UnregisterInputParameter(parameter, true);
            foreach (var parameter in old.Where(inputs.Contains)) Params.Input.Remove(parameter);
            foreach (var parameter in inputs)
                if (!Params.Input.Contains(parameter)) Params.RegisterInputParam(parameter);
            Params.OnParametersChanged();
        }

        /// <summary>The kept parameter with the description and optionality of the new type's input of that name.</summary>
        private static IGH_Param Updated(IGH_Param kept, IGH_Param fresh)
        {
            kept.NickName = fresh.NickName;
            kept.Description = fresh.Description;
            kept.Optional = fresh.Optional;
            return kept;
        }

        public override bool Write(GH_IWriter writer)
        {
            writer.SetString(TypeKey, _type.IfcClass);
            return base.Write(writer);
        }

        public override bool Read(GH_IReader reader)
        {
            // The inputs must match the saved type before the parameters are read.
            var saved = reader.ItemExists(TypeKey) ? ProfileType.Find(reader.GetString(TypeKey)) : DefaultType;
            if (saved == null)
            {
                reader.AddMessage($"Unknown profile type '{reader.GetString(TypeKey)}'; Profile uses {DefaultType.Name}.", GH_Message_Type.warning);
                saved = DefaultType;
            }
            if (saved != _type) Rebuild(saved);
            return base.Read(reader);
        }

        protected override void SolveInstance(IGH_DataAccess DA)
        {
            var units = DocumentUnits.For(this);
            var values = new double?[_type.Dimensions.Count];
            for (int i = 0; i < values.Length; i++)
            {
                double value = 0;
                if (!DA.GetData(i, ref value))
                {
                    if (!_type.Dimensions[i].IsOptional) return;
                    continue;
                }
                values[i] = _type.Dimensions[i].Kind == ProfileDimensionKind.Length ? units.ToMetres(value) : value;
            }

            Affine position = null;
            var plane = Plane.Unset;
            if (DA.GetData(values.Length, ref plane))
            {
                position = ToPosition(plane, units, out var error);
                if (error != null)
                {
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Error, error);
                    return;
                }
            }
            string name = null;
            DA.GetData(values.Length + 1, ref name);

            try
            {
                DA.SetData(0, new ProfileGoo(_type.Create(values, position, string.IsNullOrWhiteSpace(name) ? null : name.Trim())));
                if (_type.OnlyIfc2x3)
                    AddRuntimeMessage(GH_RuntimeMessageLevel.Remark, $"{_type.Name} profiles exist only in IFC2X3; IFC4 and IFC4X3 files get their outline as an arbitrary profile.");
            }
            catch (ArgumentException e)
            {
                AddRuntimeMessage(GH_RuntimeMessageLevel.Error, MessageOf(e));
            }
        }

        /// <summary>A 2D profile position from a plane parallel to world XY and facing up; null with an error otherwise.</summary>
        internal static Affine ToPosition(Plane plane, DocumentUnits units, out string error)
        {
            error = null;
            if (!plane.IsValid || plane.ZAxis.Z < 1 - 1e-9 || Math.Abs(plane.OriginZ) > 1e-9 * Math.Max(1, plane.Origin.DistanceTo(Point3d.Origin)))
            {
                error = "Position must be a plane in world XY, facing up (Z axis +Z): a profile lies in the XY plane of the solid that uses it.";
                return null;
            }
            var x = plane.XAxis;
            x.Z = 0;
            x.Unitize();
            return new Affine(new[] { units.ToMetres(plane.OriginX), units.ToMetres(plane.OriginY), 0 }, new[] { x.X, x.Y, 0 }, new[] { -x.Y, x.X, 0 }, new[] { 0, 0, 1.0 });
        }

        public bool CanInsertParameter(GH_ParameterSide side, int index) => false;

        public bool CanRemoveParameter(GH_ParameterSide side, int index) => false;

        public IGH_Param CreateParameter(GH_ParameterSide side, int index) => null;

        public bool DestroyParameter(GH_ParameterSide side, int index) => false;

        public void VariableParameterMaintenance() { }

        protected override Bitmap Icon => Properties.Resources.Profile;

        public override Guid ComponentGuid => new Guid("a5828a2e-a0e7-4cbb-a11e-e7ec885a6bae");
    }
}
