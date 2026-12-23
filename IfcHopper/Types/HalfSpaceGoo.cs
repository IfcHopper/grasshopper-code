using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GH_IO.Serialization;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Types;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino.Geometry;

namespace IfcHopper.Types
{
    /// <summary>
    /// Half space wrapper (IfcHalfSpaceSolid and its subtypes): previews its plane as a square with an arrow into the half space, its
    /// boundary or enclosure, casts to its plane, and can be internalised.
    /// </summary>
    /// <remarks>
    /// Saved as text in metres: a first line "IfcHopperHalfSpace 1", then the kind, the agreement flag, the plane (origin and X, Y, Z axes),
    /// and the enclosure (corner and sizes) or the boundary's position and points. Previews use the units of the active Rhino document.
    /// </remarks>
    public class HalfSpaceGoo : IfcHopperGoo<HalfSpace>, IGH_PreviewData
    {
        private const string TextKey = "IfcHopperHalfSpace";
        private const string Keyword = "IfcHopperHalfSpace 1";

        public HalfSpaceGoo() { }

        public HalfSpaceGoo(HalfSpace value) : base(value) { }

        public override string TypeName => "IFC Half Space";

        public override string TypeDescription => "IfcHopper half space (IfcHalfSpaceSolid): the side of a plane that Clip cuts away from a solid.";

        protected override string Label =>
            Value is PolygonalBoundedHalfSpace b ? $"Polygonal Bounded Half Space ({b.Boundary.Count} points)" : Value is BoxedHalfSpace ? "Boxed Half Space" : "Half Space";

        public override IGH_Goo Duplicate() => new HalfSpaceGoo(Value);

        /// <summary>A Rhino plane as a rigid placement in metres.</summary>
        internal static Affine ToAffine(Plane plane, DocumentUnits units)
        {
            Vector3d x = plane.XAxis, y = plane.YAxis, z = plane.ZAxis;
            return new Affine(new[] { units.ToMetres(plane.OriginX), units.ToMetres(plane.OriginY), units.ToMetres(plane.OriginZ) },
                new[] { x.X, x.Y, x.Z }, new[] { y.X, y.Y, y.Z }, new[] { z.X, z.Y, z.Z });
        }

        /// <summary>A rigid placement in metres as a Rhino plane in document units.</summary>
        internal static Plane ToPlane(Affine a, DocumentUnits units)
        {
            double[] o = a.Origin, x = a.X, y = a.Y;
            return new Plane(new Point3d(units.FromMetres(o[0]), units.FromMetres(o[1]), units.FromMetres(o[2])), new Vector3d(x[0], x[1], x[2]), new Vector3d(y[0], y[1], y[2]));
        }

        public override bool CastFrom(object source)
        {
            if (source is HalfSpaceGoo goo) source = goo.Value;
            return base.CastFrom(source);
        }

        /// <summary>Casts to its plane, in document units.</summary>
        public override bool CastTo<Q>(ref Q target)
        {
            if (Value != null && (typeof(Q) == typeof(GH_Plane) || typeof(Q) == typeof(Plane)))
            {
                var plane = ToPlane(Value.Plane, DocumentUnits.Fallback);
                target = typeof(Q) == typeof(Plane) ? (Q)(object)plane : (Q)(object)new GH_Plane(plane);
                return true;
            }
            return base.CastTo(ref target);
        }

        public override bool Write(GH_IWriter writer)
        {
            if (Value == null) return true;
            // The saved text holds a polygon: a boundary read with arcs or B-splines is saved as its faceted polygon.
            if (Value is PolygonalBoundedHalfSpace bounded && bounded.BoundaryCurve != null)
                writer.AddMessage("Internalised half space: its curved boundary is saved as a polygon of " + bounded.Boundary.Count + " points.", GH_Message_Type.warning);
            writer.SetString(TextKey, ToText(Value));
            return true;
        }

        public override bool Read(GH_IReader reader)
        {
            Value = null;
            if (!reader.ItemExists(TextKey)) return true;
            try
            {
                Value = FromText(reader.GetString(TextKey));
                return true;
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException || e is IndexOutOfRangeException)
            {
                reader.AddMessage($"An internalised half space cannot be read: {e.Message}", GH_Message_Type.warning);
                return false;
            }
        }

        /// <summary>The saved text of a half space, in metres.</summary>
        internal static string ToText(HalfSpace value)
        {
            string N(IEnumerable<double> v) => string.Join(" ", v.Select(d => d.ToString("R", CultureInfo.InvariantCulture)));
            string A(Affine a) => N(a.Origin.Concat(a.X).Concat(a.Y).Concat(a.Z));
            var lines = new List<string> { Keyword, value.Kind, value.AgreementFlag ? "T" : "F", A(value.Plane) };
            if (value is BoxedHalfSpace boxed) lines.Add(N(boxed.Corner.Concat(boxed.Size)));
            if (value is PolygonalBoundedHalfSpace bounded)
            {
                lines.Add(A(bounded.Position));
                lines.Add(N(bounded.Boundary.SelectMany(p => p)));
            }
            return string.Join("\n", lines);
        }

        /// <summary>A half space from its saved text.</summary>
        /// <exception cref="FormatException">The text is not a saved half space, or of a later version.</exception>
        internal static HalfSpace FromText(string text)
        {
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            if (lines.Length < 4 || lines[0] != Keyword)
                throw new FormatException(lines[0].StartsWith("IfcHopperHalfSpace", StringComparison.Ordinal) ? "it was saved by a later IfcHopper" : "it is not a half space");
            double[] N(string line) => line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
            Affine A(string line)
            {
                var v = N(line);
                if (v.Length != 12) throw new FormatException("a placement needs 12 numbers");
                return new Affine(v.Take(3).ToArray(), v.Skip(3).Take(3).ToArray(), v.Skip(6).Take(3).ToArray(), v.Skip(9).Take(3).ToArray());
            }
            var flag = lines[2] == "T";
            var plane = A(lines[3]);
            switch (lines[1])
            {
                case "IfcBoxedHalfSpace":
                    var box = N(lines[4]);
                    return new BoxedHalfSpace(plane, flag, box.Take(3).ToArray(), box.Skip(3).Take(3).ToArray());
                case "IfcPolygonalBoundedHalfSpace":
                    var points = N(lines[5]);
                    return new PolygonalBoundedHalfSpace(plane, flag, A(lines[4]), Enumerable.Range(0, points.Length / 2).Select(i => new[] { points[2 * i], points[2 * i + 1] }));
                case "IfcHalfSpaceSolid":
                    return new HalfSpace(plane, flag);
                default:
                    throw new FormatException($"unknown kind {lines[1]}");
            }
        }

        /// <summary>The preview curves in document units: a square of the plane (1 m), an arrow into the half space, and the boundary or enclosure.</summary>
        private List<Curve> Curves()
        {
            var curves = new List<Curve>();
            if (Value == null) return curves;
            var units = DocumentUnits.Fallback;
            var plane = ToPlane(Value.Plane, units);
            var half = units.FromMetres(0.5);
            curves.Add(new Rectangle3d(plane, new Interval(-half, half), new Interval(-half, half)).ToNurbsCurve());
            var inwards = plane.ZAxis * (Value.AgreementFlag ? -half : half);
            curves.Add(new LineCurve(plane.Origin, plane.Origin + inwards));
            var tip = plane.Origin + inwards;
            curves.Add(new LineCurve(tip, tip - inwards * 0.25 + plane.XAxis * half * 0.15));
            curves.Add(new LineCurve(tip, tip - inwards * 0.25 - plane.XAxis * half * 0.15));
            if (Value is PolygonalBoundedHalfSpace bounded)
            {
                var position = ToPlane(bounded.Position, units);
                if (bounded.BoundaryCurve != null)
                {
                    var exact = ProfileCurves.ToRhino(bounded.BoundaryCurve, units);
                    exact.Transform(Transform.PlaneToPlane(Plane.WorldXY, position));
                    curves.Add(exact);
                }
                else
                {
                    var points = bounded.Boundary.Select(p => position.PointAt(units.FromMetres(p[0]), units.FromMetres(p[1]))).ToList();
                    points.Add(points[0]);
                    curves.Add(new PolylineCurve(points));
                }
            }
            if (Value is BoxedHalfSpace boxed)
            {
                var min = new Point3d(units.FromMetres(boxed.Corner[0]), units.FromMetres(boxed.Corner[1]), units.FromMetres(boxed.Corner[2]));
                var max = min + new Vector3d(units.FromMetres(boxed.Size[0]), units.FromMetres(boxed.Size[1]), units.FromMetres(boxed.Size[2]));
                var box = new BoundingBox(min, max);
                curves.AddRange(box.GetEdges().Select(e => (Curve)new LineCurve(e)));
            }
            return curves;
        }

        public BoundingBox ClippingBox
        {
            get
            {
                var box = BoundingBox.Empty;
                foreach (var curve in Curves()) box.Union(curve.GetBoundingBox(false));
                return box;
            }
        }

        public void DrawViewportWires(GH_PreviewWireArgs args)
        {
            foreach (var curve in Curves()) args.Pipeline.DrawCurve(curve, args.Color, args.Thickness);
        }

        public void DrawViewportMeshes(GH_PreviewMeshArgs args) { }
    }
}
