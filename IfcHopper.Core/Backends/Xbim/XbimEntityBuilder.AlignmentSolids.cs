using System;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.ProfileResource;
using IfcLengthMeasure = Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>Solids along an alignment: IfcSectionedSolidHorizontal and IfcDirectrixDerivedReferenceSweptAreaSolid (IFC4X3).</summary>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>
        /// Whether a solid along an alignment can be written as such in a body placed at <paramref name="placement"/>; otherwise it is faceted, with
        /// the warning given here. IFC4X3 places the curve of an alignment in the coordinates of the alignment's placement, but a representation
        /// item in those of its element, so the element must be placed where the alignment is (as IfcOpenShell reads them).
        /// </summary>
        private bool Writable(AlignmentSolid solid, Placement placement)
        {
            var name = solid.Alignment?.Name;
            if (_schema != IfcSchema.Ifc4x3)
            {
                Warn($"Solids along an alignment are written faceted: {SchemaName} has no alignments.");
                return false;
            }
            if (!solid.Capped)
            {
                Warn("Uncapped solids along an alignment are written as open faceted meshes: IFC has no such surfaces.");
                return false;
            }
            var frame = solid.Alignment?.Placement ?? Placement.World;
            if (!SameFrame(frame, placement))
            {
                Warn($"A solid along alignment '{name}' is written faceted, because its element is not placed where the alignment is: give the element the placement of the alignment.");
                return false;
            }
            return true;
        }

        private static bool SameFrame(Placement a, Placement b)
        {
            var relative = a.RelativeTo(b);
            return relative.HasDefaultAxes && relative.Origin.All(c => Math.Abs(c) < 1e-6);
        }

        /// <summary>The solid along the curve of its alignment in the file, or null, with a warning, when the file has no usable curve for it.</summary>
        /// <exception cref="ArgumentException">The model does not have the alignment.</exception>
        private IfcSolidModel NewAlignmentSolid(AlignmentSolid solid)
        {
            var id = solid.AlignmentId;
            if (id != null && _omittedAlignments.Contains(id))
            {
                Warn($"A solid along alignment '{solid.Alignment?.Name}' is written faceted, because the alignment is not written.");
                return null;
            }
            var alignment = id == null ? null : _newAlignments.TryGetValue(id, out var added) ? added : Existing?.Invoke(id) as IfcAlignment;
            if (alignment == null)
                throw new ArgumentException($"Alignment '{solid.Alignment?.Name}' ({id}) is not in the model. Sweep solids along an alignment of the model they are in; connect a new one to the Alignments input of the project.");

            var basis = XbimAlignmentReader.BasisCurve(alignment, solid.FollowsCant);
            AlignmentCurve curve;
            try
            {
                // IfcSectionedSolid.DirectrixIs3D: the curve with heights, or with cant.
                if (!(basis is IfcGradientCurve || basis is IfcSegmentedReferenceCurve)) throw new NotSupportedException("It has no curve with heights.");
                curve = _curves.Curve(basis);
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                Warn($"A solid along alignment '{alignment.Name}' is written faceted, because the file has no usable curve for the alignment. {error.Message}");
                return null;
            }

            IfcAxis2PlacementLinear Position(double distance, double lateral, double vertical, bool verticalSection, AlignmentCrossSection section = null) =>
                _ifc.Instances.New<IfcAxis2PlacementLinear>(a =>
            {
                // Without Axis and RefDirection the section lies across the tangent of the curve in 3D, tilted by its cant (IFC 4.3's defaults,
                // as IfcOpenShell 0.9 draws it). A vertical section gives them: RefDirection the horizontal tangent, Axis up (tilted by the
                // cant), as directions in the coordinates of the element, which IfcOpenShell 0.9 reads them as, as for linear placements.
                // Axes of a section, given in the frame of the line, are written the same way; a section without them among sections with
                // them is left without, which IfcOpenShell 0.9 and the reader take as a vertical section.
                a.Location = _ifc.Instances.New<IfcPointByDistanceExpression>(p =>
                {
                    p.DistanceAlong = new IfcLengthMeasure(distance * _fromMetres);
                    if (lateral != 0) p.OffsetLateral = lateral * _fromMetres;
                    if (vertical != 0) p.OffsetVertical = vertical * _fromMetres;
                    p.BasisCurve = basis;
                });
                if (section != null)
                {
                    var frame = curve.Frame(distance * _fromMetres);
                    if (section.Axis is double[] axis) a.Axis = (IfcDirection)NewDirection(frame.ApplyVector(axis));
                    if (section.RefDirection is double[] reference) a.RefDirection = (IfcDirection)NewDirection(frame.ApplyVector(reference));
                }
                else if (verticalSection)
                {
                    var frame = curve.Frame(distance * _fromMetres);
                    a.Axis = (IfcDirection)NewDirection(frame.Z);
                    a.RefDirection = (IfcDirection)NewDirection(frame.X);
                }
            });

            switch (solid)
            {
                case SectionedSolidHorizontal sectioned:
                    return _ifc.Instances.New<IfcSectionedSolidHorizontal>(s =>
                    {
                        s.Directrix = basis;
                        s.CrossSections.AddRange(sectioned.CrossSections.Select(c => (IfcProfileDef)NewProfile(c.Profile)));
                        s.CrossSectionPositions.AddRange(sectioned.CrossSections.Select(c => Position(c.DistanceAlong, c.OffsetLateral, c.OffsetVertical, sectioned.VerticalSections,
                            sectioned.HasAxes ? c : null)));
                    });
                case AlignmentSweptAreaSolid sweep:
                    {
                        // FixedReference is required but IfcOpenShell 0.9 ignores it here, taking the frame of the curve. The horizontal to the left
                        // at the start is the X axis of that frame there, so a reader that projects FixedReference starts with the same section.
                        var left = curve.Frame((sweep.StartDistance ?? 0) * _fromMetres).Y;
                        var reference = Vector3.Normalize(new[] { left[0], left[1], 0.0 });
                        return _ifc.Instances.New<IfcDirectrixDerivedReferenceSweptAreaSolid>(s =>
                        {
                            s.SweptArea = (IfcProfileDef)NewProfile(sweep.SweptArea);
                            s.Directrix = basis;
                            // Lengths along the curve: IFC 4.3 allows a length measure for the parameters of a directrix.
                            if (sweep.StartDistance is double start) s.StartParam = new IfcLengthMeasure(start * _fromMetres);
                            if (sweep.EndDistance is double end) s.EndParam = new IfcLengthMeasure(end * _fromMetres);
                            s.FixedReference = (IfcDirection)NewDirection(reference);
                        });
                    }
                default:
                    return null;
            }
        }
    }
}
