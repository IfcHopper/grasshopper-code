using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Writes CSG primitives, unions and intersections, and clippings by half spaces (step 8 of the 1.2 design, docs/PARAMETRIC_GEOMETRY.md),
    /// relative to the element placement, lengths in the file's length unit. All three schemas have these entities.
    /// </summary>
    internal sealed partial class XbimEntityBuilder
    {
        private IIfcCsgPrimitive3D NewPrimitive(CsgPrimitive primitive)
        {
            var position = NewAxis(primitive.Position);
            IfcPositiveLengthMeasure L(double metres) => new IfcPositiveLengthMeasure(metres * _fromMetres);
            switch (primitive)
            {
                case Block b: return New<IIfcBlock>(e => { e.Position = position; e.XLength = L(b.XLength); e.YLength = L(b.YLength); e.ZLength = L(b.ZLength); });
                case RectangularPyramid p: return New<IIfcRectangularPyramid>(e => { e.Position = position; e.XLength = L(p.XLength); e.YLength = L(p.YLength); e.Height = L(p.Height); });
                case RightCircularCone c: return New<IIfcRightCircularCone>(e => { e.Position = position; e.Height = L(c.Height); e.BottomRadius = L(c.BottomRadius); });
                case RightCircularCylinder c: return New<IIfcRightCircularCylinder>(e => { e.Position = position; e.Height = L(c.Height); e.Radius = L(c.Radius); });
                case CsgSphere s: return New<IIfcSphere>(e => { e.Position = position; e.Radius = L(s.Radius); });
                default: return null;
            }
        }

        /// <summary>A union or intersection as an IfcBooleanResult, or null when an operand cannot be one (an open mesh).</summary>
        private IIfcBooleanResult NewBoolean(BooleanResult boolean)
        {
            var first = NewOperand(boolean.First);
            var second = first == null ? null : NewOperand(boolean.Second);
            if (second == null) return null;
            return New<IIfcBooleanResult>(b =>
            {
                b.Operator = boolean.Operation == BooleanOperation.Union ? IfcBooleanOperator.UNION : IfcBooleanOperator.INTERSECTION;
                b.FirstOperand = (IIfcBooleanOperand)first;
                b.SecondOperand = (IIfcBooleanOperand)second;
            });
        }

        /// <summary>
        /// A clipped solid as nested differences with its half spaces: IfcBooleanClippingResults where the first operand allows it (a swept
        /// area solid, a swept disk after IFC2X3, or another clipping result), else IfcBooleanResults. Null when the body cannot be an operand.
        /// </summary>
        private IIfcBooleanResult NewClipping(ClippedSolid clipped)
        {
            var result = NewOperand(clipped.Body);
            if (result == null) return null;
            foreach (var halfSpace in clipped.HalfSpaces)
            {
                var first = result;
                var second = NewHalfSpace(halfSpace);
                var clipping = first is IIfcSweptAreaSolid || first is IIfcSweptDiskSolid && _schema != IfcSchema.Ifc2x3 || first is IIfcBooleanClippingResult;
                void Init(IIfcBooleanResult b)
                {
                    b.Operator = IfcBooleanOperator.DIFFERENCE;
                    b.FirstOperand = (IIfcBooleanOperand)first;
                    b.SecondOperand = second;
                }
                result = clipping ? New<IIfcBooleanClippingResult>(Init) : New<IIfcBooleanResult>(Init);
            }
            return (IIfcBooleanResult)result;
        }

        private IIfcHalfSpaceSolid NewHalfSpace(HalfSpace halfSpace)
        {
            var plane = New<IIfcPlane>(p => p.Position = NewAxis(halfSpace.Plane));
            switch (halfSpace)
            {
                case BoxedHalfSpace boxed:
                    return New<IIfcBoxedHalfSpace>(h =>
                    {
                        h.BaseSurface = plane;
                        h.AgreementFlag = boxed.AgreementFlag;
                        h.Enclosure = New<IIfcBoundingBox>(b =>
                        {
                            b.Corner = NewPoint(boxed.Corner.Select(v => v * _fromMetres));
                            b.XDim = new IfcPositiveLengthMeasure(boxed.Size[0] * _fromMetres);
                            b.YDim = new IfcPositiveLengthMeasure(boxed.Size[1] * _fromMetres);
                            b.ZDim = new IfcPositiveLengthMeasure(boxed.Size[2] * _fromMetres);
                        });
                    });
                case PolygonalBoundedHalfSpace bounded:
                    return New<IIfcPolygonalBoundedHalfSpace>(h =>
                    {
                        h.BaseSurface = plane;
                        h.AgreementFlag = bounded.AgreementFlag;
                        h.Position = NewAxis(bounded.Position);
                        // A boundary with arcs or B-splines is written exact, as a closed bounded curve in the XY plane of Position (IFC requires
                        // two dimensions).
                        if (bounded.BoundaryCurve != null)
                        {
                            // IFC4's rule on PolygonalBoundary takes an IfcPolyline or an IfcCompositeCurve only; IFC 4.3 adds the IfcIndexedPolyCurve.
                            h.PolygonalBoundary = NewCurve(bounded.BoundaryCurve, true, _schema != IfcSchema.Ifc4);
                            return;
                        }
                        // A closed IfcPolyline repeats its first point (informal proposition of IfcPolygonalBoundedHalfSpace).
                        var points = bounded.Boundary.Select(p => NewPoint(p.Select(v => v * _fromMetres))).ToList();
                        h.PolygonalBoundary = New<IIfcPolyline>(l => l.Points.AddRange(points.Concat(new[] { points[0] })));
                    });
                default:
                    return New<IIfcHalfSpaceSolid>("IfcHalfSpaceSolid", h =>
                    {
                        h.BaseSurface = plane;
                        h.AgreementFlag = halfSpace.AgreementFlag;
                    });
            }
        }
    }
}
