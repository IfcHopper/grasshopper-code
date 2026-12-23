using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.MeasureResource;
using Region = IfcHopper.Core.Geometry.ProfileOutlines.Region;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>Solids along an alignment: IfcSectionedSolidHorizontal and IfcDirectrixDerivedReferenceSweptAreaSolid (IFC4X3).</summary>
    internal partial class XbimGeometryReader
    {
        /// <summary>
        /// The item as a solid along its alignment, in world metres, or null when it is not one, or cannot be tied to the alignment: its directrix is
        /// not the line of an alignment in 3D, the product is not placed where the alignment is, the sections have a longitudinal offset, or the
        /// values break a rule of Core. Those are faceted instead. Positions with the axes of vertical sections (<see cref="VerticalSections"/>)
        /// give a solid with vertical sections; other axes are kept on each section (<see cref="SectionAxes"/>).
        /// </summary>
        /// <param name="transform">Placement of the product, in file units.</param>
        private BodyItem AlongAlignment(IIfcRepresentationItem item, Affine transform)
        {
            if (_alignmentOf == null) return null;
            var directrix = item is IfcSectionedSolidHorizontal s ? s.Directrix : item is IfcDirectrixDerivedReferenceSweptAreaSolid d && d.Position == null ? d.Directrix : null;
            var link = directrix == null ? null : _alignmentOf(directrix);
            if (link == null || !Close(transform, _alignments.Resolve(link.Placement))) return null;
            try
            {
                switch (item)
                {
                    case IfcSectionedSolidHorizontal sectioned:
                        {
                            var vertical = VerticalSections(sectioned);
                            var axes = vertical == null ? SectionAxes(sectioned.Directrix, sectioned.CrossSectionPositions) : null;
                            if (vertical == null && axes == null) return null;
                            var sections = new List<AlignmentCrossSection>();
                            foreach (var (profile, position) in sectioned.CrossSections.Zip(sectioned.CrossSectionPositions, (p, q) => (p, q)))
                            {
                                if (!(position.Location is IfcPointByDistanceExpression point) || point.BasisCurve != directrix
                                    || point.OffsetLongitudinal.HasValue || !(point.DistanceAlong is IfcLengthMeasure along))
                                    return null;
                                var i = sections.Count;
                                sections.Add(new AlignmentCrossSection(ProfileOf(profile).Scaled(_toMetres), Double(along) * _toMetres,
                                    (point.OffsetLateral.HasValue ? Double(point.OffsetLateral.Value) : 0) * _toMetres,
                                    (point.OffsetVertical.HasValue ? Double(point.OffsetVertical.Value) : 0) * _toMetres, axes?[i].Axis, axes?[i].RefDirection));
                            }
                            if (sections.Count != sectioned.CrossSectionPositions.Count) return null;
                            return SectionedSolidHorizontal.Read(link.Id, link.Load, sections, link.Cant, null, vertical ?? false);
                        }
                    case IfcDirectrixDerivedReferenceSweptAreaSolid sweep:
                        {
                            var start = Length(sweep.StartParam);
                            var end = Length(sweep.EndParam);
                            return AlignmentSweptAreaSolid.Read(ProfileOf(sweep.SweptArea).Scaled(_toMetres), link.Id, link.Load, start * _toMetres, end * _toMetres, link.Cant, null);
                        }
                    default:
                        return null;
                }
            }
            catch (ArgumentException)
            {
                // Values Core refuses (e.g. sections it cannot interpolate) are faceted as before, or reported there.
                return null;
            }
            catch (NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>
        /// False when no section position has axes: the sections lie across the tangent of the directrix in 3D. True when every position has
        /// axes, and those it has are the horizontal tangent (RefDirection) and up, tilted by the cant of the directrix (Axis), as directions in the
        /// coordinates of the element: vertical sections, as IfcHopper writes them. Null for other axes.
        /// </summary>
        private bool? VerticalSections(IfcSectionedSolidHorizontal solid) => VerticalSections(solid.Directrix, solid.CrossSectionPositions);

        /// <inheritdoc cref="VerticalSections(IfcSectionedSolidHorizontal)"/>
        private bool? VerticalSections(IfcCurve directrix, IEnumerable<IfcAxis2PlacementLinear> sectionPositions)
        {
            var positions = sectionPositions.ToList();
            if (positions.All(p => p.Axis == null && p.RefDirection == null)) return false;
            AlignmentCurve curve;
            try
            {
                curve = _alignments.Curve(directrix);
            }
            catch (Exception error) when (error is NotSupportedException || error is ArgumentException || error is System.IO.InvalidDataException)
            {
                return null;
            }
            foreach (var position in positions)
            {
                if (position.Axis == null && position.RefDirection == null) return null;
                var frame = curve.Frame(_alignments.Expression(position).Distance);
                bool Along(IfcDirection direction, double[] expected) =>
                    direction == null || Vector3.Distance(Vector3.Normalize(direction.DirectionRatios.Select(r => (double)r).ToArray()), expected) < 1e-6;
                if (!Along(position.Axis, frame.Z) || !Along(position.RefDirection, frame.X)) return null;
            }
            return true;
        }

        /// <summary>
        /// The Axis and RefDirection of each position in the frame of the directrix at its distance along (X along the horizontal tangent, Y to the
        /// left, Z up, tilted by cant; <see cref="AlignmentCrossSection.Axis"/>), either null where the position has none. The file gives them as
        /// directions in the coordinates of the element, as IfcOpenShell 0.9 reads them and IfcHopper writes them; IFC 4.3 calls them relative to
        /// the curve but says no more. Null when the directrix cannot be evaluated.
        /// </summary>
        private List<(double[] Axis, double[] RefDirection)> SectionAxes(IfcCurve directrix, IEnumerable<IfcAxis2PlacementLinear> positions)
        {
            AlignmentCurve curve;
            try
            {
                curve = _alignments.Curve(directrix);
            }
            catch (Exception error) when (error is NotSupportedException || error is ArgumentException || error is System.IO.InvalidDataException)
            {
                return null;
            }
            var axes = new List<(double[] Axis, double[] RefDirection)>();
            foreach (var position in positions)
            {
                var expression = _alignments.Expression(position);
                var frame = curve.Frame(expression.Distance + expression.Longitudinal);
                double[] InFrame(IfcDirection direction)
                {
                    if (direction == null) return null;
                    var v = Vector3.Normalize(Direction(direction));
                    return new[] { Vector3.Dot(v, frame.X), Vector3.Dot(v, frame.Y), Vector3.Dot(v, frame.Z) };
                }
                axes.Add((InFrame(position.Axis), InFrame(position.RefDirection)));
            }
            return axes;
        }

        /// <summary>
        /// A StartParam or EndParam given as a length along the directrix, in file units; null when absent.
        /// </summary>
        /// <exception cref="NotSupportedException">The parameter is a parameter value: the parameterisation of alignment curves is not read.</exception>
        private static double? Length(IfcCurveMeasureSelect value)
        {
            switch (value)
            {
                case null: return null;
                case IfcLengthMeasure length: return Double(length);
                default: throw new NotSupportedException("StartParam and EndParam as parameter values of an alignment curve");
            }
        }

        /// <summary>
        /// A directrix derived reference sweep faceted as two equal sections at its ends along the alignment curve (the curve's frame orients the
        /// profile, as IfcOpenShell 0.9 draws it), then moved by its Position; in file units.
        /// </summary>
        private LocalMesh DerivedSweep(IfcDirectrixDerivedReferenceSweptAreaSolid sweep)
        {
            var curve = _alignments.Curve(sweep.Directrix);
            var start = Length(sweep.StartParam) ?? 0;
            var end = Length(sweep.EndParam) ?? curve.Length;
            var regions = ProfileOf(sweep.SweptArea).Regions();
            var mesh = SolidFaceting.Sectioned(curve, new List<(double, double, double)> { (start, 0, 0), (end, 0, 0) }, new List<List<Region>> { regions, regions },
                ChordTolerance / _toMetres);
            if (sweep.Position == null) return mesh;
            var position = Axis(sweep.Position);
            for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            return mesh;
        }
    }
}
