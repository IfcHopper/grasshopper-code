using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes extruded and revolved solids, plain and tapered (step 3 of the 1.2 design, docs/PARAMETRIC_GEOMETRY.md). In the coordinates
    /// of the element placement, lengths in the file's length unit and angles in its plane angle unit.
    /// </summary>
    /// <remarks>
    /// Downgrades, each with a warning: IFC2X3 has no tapered solids, so they are faceted; a tapered solid whose end profile cannot be
    /// written as IfcTaperedSweptAreaProfiles asks (a crane rail start in IFC4 and later, a sheared derived end) is faceted too.
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>
        /// The solid as an IFC item, or null when it is to be faceted (with a warning). <paramref name="solid"/> is in the coordinates of the
        /// representation, in metres.
        /// </summary>
        private IIfcRepresentationItem NewSolid(SweptAreaSolid solid)
        {
            if (solid is DirectrixSweptAreaSolid sweep) return NewDirectrixSweep(sweep);
            if (!solid.Capped)
            {
                Warn(SurfaceWritable(solid)
                    ? "Uncapped sweeps are written as IFC surfaces only in IFC4 and later and in bodies of nothing but such surfaces; others are written as open faceted meshes."
                    : "Uncapped sweeps IFC has no surface for (tapered ones, revolutions short of a whole turn, profiles with holes) are written as open faceted meshes.");
                return null;
            }
            var tapered = solid is ExtrudedAreaSolidTapered || solid is RevolvedAreaSolidTapered;
            if (tapered && _schema == IfcSchema.Ifc2x3)
            {
                Warn("Tapered extruded and revolved solids are written faceted in IFC2X3, which has no tapered solids.");
                return null;
            }
            if (tapered && !TaperWritable(solid))
            {
                Warn("Tapered solids whose end profile IFC cannot pair with the start profile (a crane rail start, a sheared derived end) are written faceted.");
                return null;
            }

            var area = NewProfile(solid.SweptArea);
            var position = NewAxis(solid.Position);
            switch (solid)
            {
                case ExtrudedAreaSolidTapered t:
                    return New<IIfcExtrudedAreaSolidTapered>(s => Extruded(s, t, area, position, NewProfile(t.EndSweptArea)));
                case ExtrudedAreaSolid e:
                    return New<IIfcExtrudedAreaSolid>(s => Extruded(s, e, area, position, null));
                case RevolvedAreaSolidTapered t:
                    return New<IIfcRevolvedAreaSolidTapered>(s => Revolved(s, t, area, position, NewProfile(t.EndSweptArea)));
                case RevolvedAreaSolid r:
                    return New<IIfcRevolvedAreaSolid>(s => Revolved(s, r, area, position, null));
                default:
                    return null;
            }
        }

        /// <summary>
        /// Whether an uncapped sweep has an IFC surface: a plain extrusion (IfcSurfaceOfLinearExtrusion) or a whole turn of a plain revolution
        /// (IfcSurfaceOfRevolution, which has no angle), of a profile that can be written as a curve (IfcSweptSurface.SweptCurveType).
        /// </summary>
        internal static bool SurfaceWritable(SweptAreaSolid solid) =>
            !solid.Capped && CurveWritable(solid.SweptArea) &&
            (solid is ExtrudedAreaSolid && !(solid is ExtrudedAreaSolidTapered) ||
             solid is RevolvedAreaSolid r && !(solid is RevolvedAreaSolidTapered) && r.IsWholeTurn);

        /// <summary>An uncapped sweep as an IFC surface (check <see cref="SurfaceWritable"/>), its profile written as a curve.</summary>
        private IIfcRepresentationItem NewSurface(SweptAreaSolid solid)
        {
            var curve = NewCurveProfile(solid.SweptArea);
            var position = NewAxis(solid.Position);
            switch (solid)
            {
                case ExtrudedAreaSolid e:
                    return New<IIfcSurfaceOfLinearExtrusion>(s =>
                    {
                        s.SweptCurve = curve;
                        s.Position = position;
                        s.ExtrudedDirection = NewDirection(e.Direction);
                        s.Depth = new IfcLengthMeasure(e.Depth * _fromMetres);
                    });
                case RevolvedAreaSolid r:
                    return New<IIfcSurfaceOfRevolution>(s =>
                    {
                        s.SweptCurve = curve;
                        s.Position = position;
                        s.AxisPosition = New<IIfcAxis1Placement>(a =>
                        {
                            a.Location = NewPoint(r.AxisOrigin.Select(v => v * _fromMetres));
                            a.Axis = NewDirection(r.AxisDirection);
                        });
                    });
                default:
                    throw new ArgumentException("Only plain extrusions and revolutions have IFC surfaces.", nameof(solid));
            }
        }

        /// <summary>An uncapped sweep as its IFC surface with its colour (check <see cref="SurfaceWritable"/>); for saved solids.</summary>
        internal IIfcRepresentationItem NewStyledSurface(SweptAreaSolid solid) => Styled(NewSurface(solid), solid.Colour);

        /// <summary>The solid (a swept area solid, a swept disk, a CSG primitive, a boolean or a clipping) with its colour as an IfcStyledItem, or null when it would be faceted (with a warning); for saved solids.</summary>
        internal IIfcRepresentationItem NewStyledSolid(BodyItem solid)
        {
            var item = solid is SweptAreaSolid swept ? NewSolid(swept) : solid is SweptDiskSolid disk ? NewSweptDisk(disk)
                : solid is CsgPrimitive || solid is BooleanResult || solid is ClippedSolid || solid is CutBody ? NewOperand(solid) : null;
            return item == null ? null : Styled(item, solid.Colour);
        }

        private void Extruded(IIfcExtrudedAreaSolid s, ExtrudedAreaSolid solid, IIfcProfileDef area, IIfcAxis2Placement3D position, IIfcProfileDef end)
        {
            s.SweptArea = area;
            s.Position = position;
            s.ExtrudedDirection = NewDirection(solid.Direction);
            s.Depth = new IfcPositiveLengthMeasure(solid.Depth * _fromMetres);
            if (s is IIfcExtrudedAreaSolidTapered tapered) tapered.EndSweptArea = end;
        }

        private void Revolved(IIfcRevolvedAreaSolid s, RevolvedAreaSolid solid, IIfcProfileDef area, IIfcAxis2Placement3D position, IIfcProfileDef end)
        {
            s.SweptArea = area;
            s.Position = position;
            s.Axis = New<IIfcAxis1Placement>(a =>
            {
                a.Location = NewPoint(solid.AxisOrigin.Select(v => v * _fromMetres));
                a.Axis = NewDirection(solid.AxisDirection);
            });
            s.Angle = new IfcPlaneAngleMeasure(solid.Angle / _units.Angle.ToSi);
            if (s is IIfcRevolvedAreaSolidTapered tapered) tapered.EndSweptArea = end;
        }

        /// <summary>
        /// Whether the written start and end profiles keep IfcTaperedSweptAreaProfiles: a crane rail start becomes an arbitrary profile after
        /// IFC2X3, and a sheared derived end a faceted arbitrary one, so neither pairs with the other profile any more.
        /// </summary>
        private bool TaperWritable(SweptAreaSolid solid)
        {
            var end = solid is ExtrudedAreaSolidTapered e ? e.EndSweptArea : ((RevolvedAreaSolidTapered)solid).EndSweptArea;
            if (end is DerivedProfile derived) return !IsShear(derived.Operator);
            return !(solid.SweptArea is CraneRailAShapeProfile || solid.SweptArea is CraneRailFShapeProfile);
        }

        /// <summary>A rigid placement in metres as an IfcAxis2Placement3D in file units; the default axes are left out.</summary>
        private IIfcAxis2Placement3D NewAxis(Affine placement) => NewAxis(new Placement(placement.Origin, placement.X, placement.Z));

        /// <summary>Representation type for items, by the IFC 4.3 IfcShapeRepresentationTypes function.</summary>
        private static string SolidRepresentationType(IReadOnlyCollection<IIfcRepresentationItem> solids, int others)
        {
            if (others > 0) return "SurfaceOrSolidModel";
            // Open Breps are surface models: alone they are a SurfaceModel, with solids a SurfaceOrSolidModel.
            var surfaces = solids.Count(s => s is IIfcShellBasedSurfaceModel);
            if (surfaces > 0) return surfaces == solids.Count ? "SurfaceModel" : "SurfaceOrSolidModel";
            if (solids.All(s => s is IIfcAdvancedBrep)) return "AdvancedBrep";
            // IfcShapeRepresentationTypes: AdvancedSweptSolid takes swept area solids, swept disks and IfcSectionedSolidHorizontal (IFC4X3).
            if (solids.Any(s => !(s is IIfcSweptAreaSolid || s is IIfcSweptDiskSolid || s is global::Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal))) return "SolidModel";
            return solids.All(IsPlainSweep) ? "SweptSolid" : "AdvancedSweptSolid";
        }

        /// <summary>An item of the SweptSolid representation type: an extruded or revolved solid, not tapered.</summary>
        private static bool IsPlainSweep(IIfcRepresentationItem item) =>
            (item is IIfcExtrudedAreaSolid || item is IIfcRevolvedAreaSolid) && !(item is IIfcExtrudedAreaSolidTapered || item is IIfcRevolvedAreaSolidTapered);

        /// <summary>
        /// Representation type for solids in IFC2X3, by its IfcShapeRepresentation rules: SweptSolid (extruded and revolved solids),
        /// AdvancedSweptSolid (surface curve sweeps and swept disks), else SolidModel.
        /// </summary>
        private static string SolidRepresentationType2x3(IReadOnlyCollection<IIfcRepresentationItem> solids)
        {
            if (solids.All(IsPlainSweep)) return "SweptSolid";
            return solids.All(s => s is IIfcSurfaceCurveSweptAreaSolid || s is IIfcSweptDiskSolid) ? "AdvancedSweptSolid" : "SolidModel";
        }
    }
}
