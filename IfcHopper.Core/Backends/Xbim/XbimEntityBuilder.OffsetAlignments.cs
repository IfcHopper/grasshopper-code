using System;
using System.IO;
using System.Linq;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.RepresentationResource;
using IfcLengthMeasure = Xbim.Ifc4x3.MeasureResource.IfcLengthMeasure;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// An offset alignment is a child of the alignment it follows (IfcRelAggregates), without layouts, whose Axis is an IfcOffsetCurveByDistances
    /// on the line of its parent without cant: its IfcGradientCurve, or its horizontal IfcCompositeCurve when it has no heights. IfcOffsetCurveByDistances
    /// belongs to no implementation level, so objects and referents placed along an offset alignment are written along the curve of the parent, with
    /// the offsets added to theirs: other software then places them right, and they read back as placed along the parent.
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Writes an offset alignment; null, with a warning, when it cannot be written.</summary>
        private IfcAlignment AddOffsetAlignment(ModelObject parent, Alignment source, Frame frame)
        {
            string problem = "an offset alignment follows another alignment: connect it to the Alignments input of that alignment.";
            var basis = parent is Alignment parentAlignment ? OffsetBasis(parentAlignment, source, out problem) : null;
            if (problem != null)
            {
                Warn($"Alignment '{source.Name}' is not written: {problem}");
                return null;
            }
            if (source.Alignments.Count > 0) Warn($"The child alignments of offset alignment '{source.Name}' are not written: an offset alignment has no layouts for them to use.");

            var entity = _ifc.Instances.New<IfcAlignment>(a => SetRoot(a, source));
            _newAlignments[entity.GlobalId] = entity;
            // In the coordinate system of the parent, whose curve the offsets are measured from.
            entity.ObjectPlacement = (IfcObjectPlacement)NewLocalPlacement(frame, frame.World);
            SetPredefinedType(entity, source, Alignment.IfcClass);
            var curve = NewOffsetCurve(basis, source.Offsets);
            entity.Representation = _ifc.Instances.New<IfcProductDefinitionShape>(s =>
                s.Representations.Add(NewCurveRepresentation("Axis", basis is IfcGradientCurve ? "Curve3D" : "Curve2D", curve)));
            AddReferents(entity, source.Referents);
            AddPropertySets(source, entity);
            Classify(entity, source.Classifications);
            return entity;
        }

        /// <summary>The curve of the parent in the file that the offsets are measured from, or null with the reason.</summary>
        private IfcCurve OffsetBasis(Alignment parent, Alignment source, out string problem)
        {
            problem = null;
            var entity = parent.GlobalId == null ? null
                : _newAlignments.TryGetValue(parent.GlobalId, out var added) ? added
                : _ifc.Instances.OfType<IfcAlignment>().FirstOrDefault(a => a.GlobalId == parent.GlobalId);
            if (entity == null)
            {
                problem = $"its parent '{parent.Name}' is not in the file.";
                return null;
            }
            if (XbimAlignmentReader.Curve(entity) is IfcOffsetCurveByDistances)
            {
                problem = $"its parent '{parent.Name}' is an offset alignment too.";
                return null;
            }
            var basis = XbimAlignmentReader.BasisCurve(entity, false);
            if (basis == null)
            {
                problem = $"its parent '{parent.Name}' has no curve in the file.";
                return null;
            }
            if (!(basis is IfcGradientCurve) && source.Offsets.Points.Any(p => p.Vertical != 0))
            {
                problem = $"it has vertical offsets, but its parent '{parent.Name}' has no heights.";
                return null;
            }
            try
            {
                _curves.Curve(basis).Offset(new Geometry.OffsetProfile(source.Offsets.Points.Select(p => (p.Distance * _fromMetres, p.Lateral * _fromMetres, p.Vertical * _fromMetres)).ToList()));
            }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                problem = $"its offsets do not fit the line of '{parent.Name}' in the file. {error.Message}";
                return null;
            }
            return basis;
        }

        /// <summary>An offset curve on a basis curve, with offsets in metres.</summary>
        private IfcOffsetCurveByDistances NewOffsetCurve(IfcCurve basis, AlignmentOffsets offsets) =>
            _ifc.Instances.New<IfcOffsetCurveByDistances>(c =>
            {
                c.BasisCurve = basis;
                c.OffsetValues.AddRange(offsets.Points.Select(p => NewDistanceExpression(basis, p)));
            });

        /// <summary>An offset of an offset curve. The lateral offset is always written, so that the point says where the curve is.</summary>
        internal IfcPointByDistanceExpression NewDistanceExpression(IfcCurve basis, OffsetPoint point) =>
            _ifc.Instances.New<IfcPointByDistanceExpression>(p =>
            {
                p.DistanceAlong = new IfcLengthMeasure(point.Distance * _fromMetres);
                p.OffsetLateral = point.Lateral * _fromMetres;
                if (point.Vertical != 0) p.OffsetVertical = point.Vertical * _fromMetres;
                p.BasisCurve = basis;
            });

        /// <summary>
        /// For a placement along an offset curve: the basis of the curve, with the offsets at the distance added to the given ones (metres).
        /// Other curves are returned as they are.
        /// </summary>
        private IfcCurve AlongBasis(IfcCurve curve, double distance, ref double lateral, ref double vertical)
        {
            if (!(curve is IfcOffsetCurveByDistances offset)) return curve;
            var (l, v, _, _) = XbimAlignments.Profile(offset).At(distance * _fromMetres);
            lateral += l / _fromMetres;
            vertical += v / _fromMetres;
            return offset.BasisCurve;
        }
    }
}
