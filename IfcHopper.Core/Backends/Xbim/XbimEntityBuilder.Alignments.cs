using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using IfcLengthMeasure = Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Difference in metres between the wanted and the written position of an object on an alignment that is not reported.</summary>
        private const double LinearTolerance = 0.001;

        /// <summary>Curves of the file, evaluated once. Placements are resolved anew each time, since edits can move them.</summary>
        private XbimAlignments _curves = new XbimAlignments();

        /// <summary>Call after changing a curve of the file.</summary>
        internal void CurvesChanged() => _curves = new XbimAlignments();

        /// <summary>Makes the GlobalId of a deleted entity available again, so that the one replacing it can get the same derived id.</summary>
        internal void Free(string globalId) => _globalIds.Remove(globalId);

        /// <summary>Alignments of the linear placements written here, by the label of the placement.</summary>
        private readonly Dictionary<int, IfcAlignment> _linearPlacements = new Dictionary<int, IfcAlignment>();

        /// <summary>
        /// Linear placement on the alignment with the same GlobalId, in the file or written before. Null, with a warning, when the file cannot have one; the object then gets a local placement at the same position.
        /// </summary>
        /// <exception cref="ArgumentException">The file can have alignments but does not have this one.</exception>
        private IfcLinearPlacement NewLinearPlacement(Placement world)
        {
            var linear = world.Linear;
            if (_schema != IfcSchema.Ifc4x3)
            {
                Warn($"An object placed along an alignment is written at a fixed position: {SchemaName} has no alignments.");
                return null;
            }
            if (linear.AlignmentId != null && _omittedAlignments.Contains(linear.AlignmentId))
            {
                Warn($"An object placed along alignment '{linear.Alignment?.Name}' is written at a fixed position, because the alignment is not written.");
                return null;
            }
            var alignment = linear.AlignmentId == null ? null
                : _newAlignments.TryGetValue(linear.AlignmentId, out var added) ? added : Existing?.Invoke(linear.AlignmentId) as IfcAlignment;
            if (alignment == null)
                throw new ArgumentException($"Alignment '{linear.Alignment?.Name}' ({linear.AlignmentId}) is not in the model. Place objects on an alignment of the model they are in; connect a new one to the Alignments input of the project.");

            var basis = XbimAlignmentReader.BasisCurve(alignment, linear.FollowsCant);
            try
            {
                if (basis == null) throw new NotSupportedException("It has layouts but no curve.");
                _curves.Curve(basis);
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                Warn($"An object placed along alignment '{alignment.Name}' is written at a fixed position, because the file has no usable curve for the alignment. {error.Message}");
                return null;
            }

            var placement = NewPlacementAlong(alignment, basis, linear.DistanceAlong, linear.OffsetLateral, linear.OffsetVertical, linear.Axes, linear.VerticalDirection);
            _linearPlacements[placement.EntityLabel] = alignment;

            var actual = WorldOf(placement);
            if (Math.Sqrt(actual.Origin.Zip(world.Origin, (a, b) => (a - b) * (a - b)).Sum()) > LinearTolerance)
                Warn($"An object placed along alignment '{alignment.Name}' gets another position than shown, because the alignment in the file differs from the one it was placed on.");
            return placement;
        }

        /// <summary>Linear placement on a curve of an alignment, with its Cartesian fallback position. Distance and offsets are in metres.</summary>
        /// <remarks>Along an offset curve, the placement is written along its basis with the offsets added; see <see cref="PointAlong"/>.</remarks>
        private IfcLinearPlacement NewPlacementAlong(IfcAlignment alignment, IfcCurve basis, double distance, double lateral = 0, double vertical = 0, Placement axes = null,
            VerticalOffsetDirection direction = VerticalOffsetDirection.Perpendicular)
        {
            var along = distance * _fromMetres;
            var (curve, offsetLateral, offsetVertical, offsetLongitudinal) = PointAlong(basis, along, lateral * _fromMetres, vertical * _fromMetres, direction);
            var axis = _ifc.Instances.New<IfcAxis2PlacementLinear>(a =>
            {
                a.Location = _ifc.Instances.New<IfcPointByDistanceExpression>(p =>
                {
                    p.DistanceAlong = new IfcLengthMeasure(along);
                    if (offsetLateral != 0) p.OffsetLateral = offsetLateral;
                    if (offsetVertical != 0) p.OffsetVertical = offsetVertical;
                    if (offsetLongitudinal != 0) p.OffsetLongitudinal = offsetLongitudinal;
                    p.BasisCurve = curve;
                });
            });
            // Axis and RefDirection are always written, as directions in the coordinate system of PlacementRelTo (as IfcOpenShell reads them; see
            // XbimAlignments.RelativeAxes): without them, readers differ on whether objects tilt with the gradient of the curve.
            var frame = _curves.Frame(axis, axes);
            SetDirections(axis, frame);
            return _ifc.Instances.New<IfcLinearPlacement>(p =>
            {
                p.PlacementRelTo = alignment.ObjectPlacement;
                p.RelativePlacement = axis;
                // Like RelativePlacement, in the coordinate system of PlacementRelTo.
                p.CartesianPosition = (IfcAxis2Placement3D)NewAxis(InMetres(frame));
            });
        }

        /// <summary>
        /// Gives a linear placement new Axis and RefDirection for axes relative to the curve frame (null: the curve frame). The caller deletes the
        /// old directions if nothing else uses them.
        /// </summary>
        internal void SetAxes(IfcLinearPlacement placement, Placement relativeAxes)
        {
            var axis = placement.RelativePlacement;
            SetDirections(axis, _curves.Frame(axis, relativeAxes));
        }

        private void SetDirections(IfcAxis2PlacementLinear axis, Geometry.Affine frame)
        {
            // Adding 0 turns -0 into 0, so an upright object reads (0.,0.,1.) rather than (-0.,0.,1.).
            double[] Plain(double[] v) => v.Select(c => c + 0.0).ToArray();
            axis.Axis = (IfcDirection)NewDirection(Plain(frame.Z));
            axis.RefDirection = (IfcDirection)NewDirection(Plain(frame.X));
        }

        /// <summary>World placement that a linear placement has now, in metres.</summary>
        internal Placement WorldOf(IfcLinearPlacement placement) =>
            InMetres(new XbimAlignments().Resolve(placement.PlacementRelTo)).Compose(InMetres(_curves.Frame(placement)));

        /// <summary>World placement of a placement of the file, in metres.</summary>
        internal Placement WorldOf(IIfcObjectPlacement placement) => InMetres(new XbimAlignments().Resolve(placement));

        /// <summary>Position of a linear placement relative to its PlacementRelTo, in metres.</summary>
        internal Placement PositionOnCurve(IfcLinearPlacement placement) => InMetres(_curves.Frame(placement));

        /// <summary>Position of a linear placement relative to its PlacementRelTo, in metres, with the given axes relative to the curve frame.</summary>
        internal Placement PositionOnCurve(IfcLinearPlacement placement, Placement relativeAxes) =>
            InMetres(_curves.Frame(placement.RelativePlacement, relativeAxes));

        /// <summary>Axes of a linear placement relative to the curve frame at its point; null for the curve frame. See <see cref="XbimAlignments.RelativeAxes"/>.</summary>
        internal Placement RelativeAxes(IfcLinearPlacement placement) => _curves.RelativeAxes(placement);

        /// <summary>Distance in metres by which a linear placement lies beyond the ends of its curve; 0 when it does not.</summary>
        internal double BeyondEnds(IfcLinearPlacement placement)
        {
            var (curve, distance, _, _, _) = _curves.Expression(placement.RelativePlacement);
            return Math.Max(0, Math.Max(-distance, distance - curve.Length)) / _fromMetres;
        }

        private Placement InMetres(Geometry.Affine frame) => new Placement(frame.Origin.Select(v => v / _fromMetres).ToArray(), frame.X, frame.Z);

        /// <summary>
        /// Relates the products with a linear placement written here to their alignment (IfcRelPositions), unless it or one of its referents
        /// already positions them, and removes them and <paramref name="unlinked"/> from the relationships of other alignments.
        /// </summary>
        /// <param name="unlinked">Labels of products that no longer have a linear placement.</param>
        /// <param name="delete">Deletes a relationship left without products.</param>
        internal void FinishPositions(ICollection<int> unlinked, Action<IPersistEntity> delete)
        {
            if (_linearPlacements.Count == 0 && unlinked.Count == 0) return;
            // One pass each over products and relationships: xBIM searches its inverse attributes anew for every object.
            var placed = new Dictionary<int, (IfcProduct Product, IfcAlignment Alignment)>();
            foreach (var product in _ifc.Instances.OfType<IfcProduct>())
                if (product.ObjectPlacement != null && _linearPlacements.TryGetValue(product.ObjectPlacement.EntityLabel, out var alignment))
                    placed[product.EntityLabel] = (product, alignment);

            var byAlignment = new Dictionary<int, IfcRelPositions>();
            foreach (var relation in _ifc.Instances.OfType<IfcRelPositions>().ToList())
            {
                var element = relation.RelatingPositioningElement;
                var owner = element as IfcAlignment ?? (element as IfcReferent)?.Nests.Select(r => r.RelatingObject).OfType<IfcAlignment>().FirstOrDefault();
                if (owner == null) continue;
                var removed = false;
                foreach (var product in relation.RelatedProducts.ToList())
                {
                    var label = product.EntityLabel;
                    if (placed.TryGetValue(label, out var target) && target.Alignment.EntityLabel == owner.EntityLabel) placed.Remove(label);
                    else if (target.Alignment != null || unlinked.Contains(label)) removed |= relation.RelatedProducts.Remove(product);
                }
                if (removed && relation.RelatedProducts.Count == 0) delete(relation);
                else if (element is IfcAlignment) byAlignment[owner.EntityLabel] = relation;
            }

            foreach (var group in placed.Values.GroupBy(p => p.Alignment.EntityLabel))
            {
                var products = group.Select(p => p.Product).ToList();
                if (byAlignment.TryGetValue(group.Key, out var relation)) relation.RelatedProducts.AddRange(products);
                else _ifc.Instances.New<IfcRelPositions>(r =>
                {
                    var alignment = group.First().Alignment;
                    SetRelation(r, alignment, "positions");
                    r.RelatingPositioningElement = alignment;
                    r.RelatedProducts.AddRange(products);
                });
            }
        }
    }
}
