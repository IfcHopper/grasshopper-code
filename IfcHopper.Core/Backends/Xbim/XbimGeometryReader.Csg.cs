using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Reads CSG primitives, unions and intersections, and clippings by half spaces as parametric items (step 8 of the 1.2 design,
    /// docs/PARAMETRIC_GEOMETRY.md). Differences of solids are cut bodies (XbimGeometryReader.cs).
    /// </summary>
    internal sealed partial class XbimGeometryReader
    {
        /// <summary>A CSG primitive (also alone in an IfcCsgSolid) in file units, or null when the item is not one.</summary>
        internal CsgPrimitive Primitive(IIfcRepresentationItem item)
        {
            if (item is IIfcCsgSolid csg) item = csg.TreeRootExpression as IIfcCsgPrimitive3D;
            if (!(item is IIfcCsgPrimitive3D primitive)) return null;
            var position = Axis(primitive.Position);
            switch (primitive)
            {
                case IIfcBlock b: return new Block(position, Double(b.XLength), Double(b.YLength), Double(b.ZLength));
                case IIfcRectangularPyramid p: return new RectangularPyramid(position, Double(p.XLength), Double(p.YLength), Double(p.Height));
                case IIfcRightCircularCone c: return new RightCircularCone(position, Double(c.Height), Double(c.BottomRadius));
                case IIfcRightCircularCylinder c: return new RightCircularCylinder(position, Double(c.Height), Double(c.Radius));
                case IIfcSphere s: return new CsgSphere(position, Double(s.Radius));
                default: throw Unsupported(item);
            }
        }

        /// <summary>
        /// A union, intersection or clipping by half spaces (also inside an IfcCsgSolid) in metres, moved by <paramref name="transform"/>; null
        /// when the item is none of these, or a half space cannot be kept (not on a plane, a boundary with arcs, a transform that is not a
        /// similarity), so that it is faceted instead.
        /// </summary>
        internal BodyItem Combined(IIfcRepresentationItem item, Affine transform)
        {
            var boolean = item is IIfcCsgSolid csg ? csg.TreeRootExpression as IIfcBooleanResult : item as IIfcBooleanResult;
            if (boolean == null) return null;
            if (boolean.Operator == IfcBooleanOperator.UNION || boolean.Operator == IfcBooleanOperator.INTERSECTION)
            {
                if (boolean.FirstOperand is IIfcHalfSpaceSolid || boolean.SecondOperand is IIfcHalfSpaceSolid) return null;
                var operation = boolean.Operator == IfcBooleanOperator.UNION ? BooleanOperation.Union : BooleanOperation.Intersection;
                return new BooleanResult(operation, Operand(boolean.FirstOperand, transform), Operand(boolean.SecondOperand, transform));
            }
            if (boolean.Operator != IfcBooleanOperator.DIFFERENCE || !(boolean.SecondOperand is IIfcHalfSpaceSolid)) return null;

            // Nested clippings of the first operand become half spaces of one clipped solid, in order.
            var halfSpaces = new List<HalfSpace>();
            IIfcBooleanOperand first = boolean;
            while (first is IIfcBooleanResult nested && nested.Operator == IfcBooleanOperator.DIFFERENCE && nested.SecondOperand is IIfcHalfSpaceSolid solid)
            {
                var halfSpace = HalfSpace(solid)?.Transform(transform)?.Transform(Affine.Scaling(_toMetres));
                if (halfSpace == null) return null;
                halfSpaces.Insert(0, halfSpace);
                first = nested.FirstOperand;
            }
            return new ClippedSolid(Operand(first, transform), halfSpaces);
        }

        /// <summary>A saved CSG item (XbimSolidText), already in metres: a primitive, cut body, union, intersection or clipping.</summary>
        internal BodyItem Saved(IIfcRepresentationItem item) =>
            item is IIfcBooleanOperand operand ? Operand(operand, Affine.Identity) : Primitive(item);

        /// <summary>
        /// A half space in file units, or null when IfcHopper cannot keep it (a base surface other than a plane). A polygonal boundary with
        /// arcs or B-splines is kept exact (<see cref="PolygonalBoundedHalfSpace.BoundaryCurve"/>).
        /// </summary>
        private HalfSpace HalfSpace(IIfcHalfSpaceSolid solid)
        {
            if (!(solid.BaseSurface is IIfcPlane plane)) return null;
            var position = Axis(plane.Position);
            switch (solid)
            {
                case IIfcBoxedHalfSpace boxed:
                    var box = boxed.Enclosure;
                    return new BoxedHalfSpace(position, solid.AgreementFlag, Point(box.Corner), new[] { Double(box.XDim), Double(box.YDim), Double(box.ZDim) });
                case IIfcPolygonalBoundedHalfSpace bounded:
                    var segments = Segments(bounded.PolygonalBoundary);
                    if (segments.Any(s => !(s is PolylineSegment)))
                        return new PolygonalBoundedHalfSpace(position, solid.AgreementFlag, Axis(bounded.Position), new CompositeCurve(segments));
                    var points = new List<double[]>();
                    foreach (var vertex in segments.SelectMany(s => ((PolylineSegment)s).Vertices))
                        if (points.Count == 0 || Math.Abs(vertex[0] - points[points.Count - 1][0]) + Math.Abs(vertex[1] - points[points.Count - 1][1]) > 0) points.Add(vertex);
                    return new PolygonalBoundedHalfSpace(position, solid.AgreementFlag, Axis(bounded.Position), points);
                default:
                    return new HalfSpace(position, solid.AgreementFlag);
            }
        }
    }
}
