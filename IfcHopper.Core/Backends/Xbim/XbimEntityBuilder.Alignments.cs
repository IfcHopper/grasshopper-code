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
        private readonly XbimAlignments _curves = new XbimAlignments();

        /// <summary>Alignments of the linear placements written here, by the label of the placement.</summary>
        private readonly Dictionary<int, IfcAlignment> _linearPlacements = new Dictionary<int, IfcAlignment>();

        /// <summary>
        /// Linear placement on the alignment of the file with the same GlobalId, with a Cartesian fallback position. Null, with a warning,
        /// when the file cannot have one; the object then gets a local placement at the same position.
        /// </summary>
        /// <exception cref="ArgumentException">The file can have alignments but not this one.</exception>
        private IfcLinearPlacement NewLinearPlacement(Placement world)
        {
            var linear = world.Linear;
            if (Existing == null || _schema != IfcSchema.Ifc4x3)
            {
                Warn("An object placed along an alignment is written at a fixed position: alignments cannot be written to this file.");
                return null;
            }
            if (!(Existing(linear.AlignmentId) is IfcAlignment alignment))
                throw new ArgumentException($"Alignment '{linear.Alignment?.Name}' ({linear.AlignmentId}) is not in the file. Place objects on an alignment of the model they are in.");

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

            var axis = _ifc.Instances.New<IfcAxis2PlacementLinear>(a =>
            {
                a.Location = _ifc.Instances.New<IfcPointByDistanceExpression>(p =>
                {
                    p.DistanceAlong = new IfcLengthMeasure(linear.DistanceAlong * _fromMetres);
                    if (linear.OffsetLateral != 0) p.OffsetLateral = linear.OffsetLateral * _fromMetres;
                    if (linear.OffsetVertical != 0) p.OffsetVertical = linear.OffsetVertical * _fromMetres;
                    p.BasisCurve = basis;
                });
                if (linear.Axes == null) return;
                a.Axis = (IfcDirection)NewDirection(linear.Axes.ZAxis);
                a.RefDirection = (IfcDirection)NewDirection(linear.Axes.XAxis);
            });
            var placement = _ifc.Instances.New<IfcLinearPlacement>(p =>
            {
                p.PlacementRelTo = alignment.ObjectPlacement;
                p.RelativePlacement = axis;
                // Like RelativePlacement, in the coordinate system of PlacementRelTo.
                p.CartesianPosition = (IfcAxis2Placement3D)NewAxis(InMetres(_curves.Frame(axis)));
            });
            _linearPlacements[placement.EntityLabel] = alignment;

            var actual = WorldOf(placement);
            if (Math.Sqrt(actual.Origin.Zip(world.Origin, (a, b) => (a - b) * (a - b)).Sum()) > LinearTolerance)
                Warn($"An object placed along alignment '{alignment.Name}' gets another position than shown, because the alignment in the file differs from the one it was placed on.");
            return placement;
        }

        /// <summary>World placement that a linear placement has now, in metres.</summary>
        internal Placement WorldOf(IfcLinearPlacement placement) =>
            InMetres(new XbimAlignments().Resolve(placement.PlacementRelTo)).Compose(InMetres(_curves.Frame(placement.RelativePlacement)));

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
