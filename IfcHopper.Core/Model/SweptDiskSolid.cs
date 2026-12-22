using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using static IfcHopper.Core.Geometry.Vector3;

namespace IfcHopper.Core.Model
{
    /// <summary>
    /// A circular disk swept along a directrix (IfcSweptDiskSolid): a pipe or bar, hollow when it has an <see cref="InnerRadius"/>. The
    /// disk's centre follows the directrix and its normal the tangent; at a corner of the directrix the pipe is mitred.
    /// </summary>
    /// <remarks>
    /// In a body, lengths are in metres and the directrix is in the coordinates of the body (world for elements and openings, type
    /// coordinates for element types). The whole directrix is swept (IFC's StartParam and EndParam are not used). Solids are immutable; see
    /// <see cref="BodyItem"/>.
    /// </remarks>
    public class SweptDiskSolid : BodyItem
    {
        /// <summary>Creates a swept disk.</summary>
        /// <param name="directrix">The curve the disk's centre follows, in metres.</param>
        /// <param name="radius">Radius of the disk; positive.</param>
        /// <param name="innerRadius">Radius of the hole in the middle of the disk, positive and smaller than <paramref name="radius"/>; null for a solid disk.</param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range: the directrix has no length or turns back on itself, or a radius does not fit.</exception>
        public SweptDiskSolid(CompositeCurve directrix, double radius, double? innerRadius = null, Colour colour = null) : base(colour)
        {
            Directrix = directrix ?? throw new ArgumentNullException(nameof(directrix));
            Radius = radius > 0 && !double.IsInfinity(radius) ? radius : throw new ArgumentException("The radius must be positive and finite.", nameof(radius));
            // IFC 4.3 IfcSweptDiskSolid.InnerRadiusSize: the inner radius is smaller than the radius; IfcPositiveLengthMeasure makes it positive.
            if (innerRadius.HasValue && !(innerRadius > 0 && innerRadius < radius))
                throw new ArgumentException("The inner radius must be positive and smaller than the radius.", nameof(innerRadius));
            InnerRadius = innerRadius;
            // A polygonal swept disk checks its rounded path once it has made it.
            if (!(this is SweptDiskSolidPolygonal)) Check();
        }

        /// <summary>A moved copy that facets by moving <paramref name="source"/>'s mesh.</summary>
        private protected SweptDiskSolid(SweptDiskSolid source, Affine transform, Colour colour) : base(colour, source, transform)
        {
            Directrix = source.Directrix.Transform(transform);
            Radius = source.Radius;
            InnerRadius = source.InnerRadius;
        }

        /// <summary>The curve the disk's centre follows (for a polygonal swept disk, its polyline, not rounded), in the coordinates of the body.</summary>
        public CompositeCurve Directrix { get; }

        /// <summary>Radius of the disk.</summary>
        public double Radius { get; }

        /// <summary>Radius of the hole in the middle of the disk; null when the disk is solid.</summary>
        public double? InnerRadius { get; }

        /// <summary>The curve the disk's centre actually follows: <see cref="Directrix"/>, or for a polygonal swept disk its polyline with rounded corners.</summary>
        public virtual CompositeCurve Path => Directrix;

        /// <summary>Stations along <see cref="Path"/>, checked: at least two, no corner turning back.</summary>
        private protected static List<SweepFaceting.Station> CheckedStations(CompositeCurve path, out bool closed)
        {
            var stations = SweepFaceting.Stations(path, out closed);
            if (stations.Count < 2) throw new ArgumentException("The directrix has no length.", "directrix");
            if (stations.Any(s => Dot(s.In, s.Out) < SweepFaceting.SharpestTurn))
                throw new ArgumentException("The directrix turns back on itself: a disk cannot be swept round such a corner.", "directrix");
            return stations;
        }

        /// <summary>Faces in the coordinates of the body, not yet turned outwards.</summary>
        internal LocalMesh FacetLocal()
        {
            var stations = CheckedStations(Path, out var closed);
            var region = new ProfileOutlines.Region { Outer = SweepFaceting.Circle(Radius) };
            if (InnerRadius is double inner) region.Holes.Add(SweepFaceting.Circle(inner));
            return SweepFaceting.Sweep(new List<ProfileOutlines.Region> { region }, new List<List<double[]>>(), stations,
                SweepFaceting.TransportedAxes(stations, closed), closed, true, Affine.Identity);
        }

        private protected override MeshGeometry Facet() => SolidFaceting.ToMesh(FacetLocal(), Colour);

        internal override BodyItem Scaled(double factor) =>
            new SweptDiskSolid(Directrix.Transform(Affine.Scaling(factor)), Radius * factor, InnerRadius * factor, Colour) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) => new SweptDiskSolid(this, Affine.Identity, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new SweptDiskSolid(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);

        /// <summary>Checks the directrix once, so that an invalid one fails in the constructor rather than when faceting.</summary>
        private protected void Check() => CheckedStations(Path, out _);
    }

    /// <summary>
    /// A circular disk swept along a polyline whose corners may be rounded by arcs of <see cref="FilletRadius"/>
    /// (IfcSweptDiskSolidPolygonal, IFC4 and later).
    /// </summary>
    public sealed class SweptDiskSolidPolygonal : SweptDiskSolid
    {
        private readonly CompositeCurve _path;

        /// <summary>Creates a polygonal swept disk.</summary>
        /// <param name="points">The vertices of the polyline the disk follows, in metres; at least two distinct points.</param>
        /// <param name="radius">Radius of the disk; positive.</param>
        /// <param name="innerRadius">Radius of the hole, positive and smaller than <paramref name="radius"/>; null for a solid disk.</param>
        /// <param name="filletRadius">
        /// Radius of the arcs rounding the corners, at least <paramref name="radius"/> (IfcSweptDiskSolidPolygonal.CorrectRadii); null for
        /// sharp corners. The arcs of the two ends of a segment must fit on it.
        /// </param>
        /// <param name="colour">Surface colour, or null.</param>
        /// <exception cref="ArgumentException">A value is out of range, or the fillets do not fit.</exception>
        public SweptDiskSolidPolygonal(IEnumerable<double[]> points, double radius, double? innerRadius = null, double? filletRadius = null, Colour colour = null)
            : base(new CompositeCurve(new[] { new PolylineSegment(points ?? throw new ArgumentNullException(nameof(points))) }), radius, innerRadius, colour)
        {
            if (filletRadius.HasValue && !(filletRadius >= radius && !double.IsInfinity(filletRadius.Value)))
                throw new ArgumentException("The fillet radius must be finite and at least the radius of the disk.", nameof(filletRadius));
            FilletRadius = filletRadius;
            _path = filletRadius is double r ? Filleted(((PolylineSegment)Directrix.Segments[0]).Vertices, r) : Directrix;
            Check();
        }

        private SweptDiskSolidPolygonal(SweptDiskSolidPolygonal source, Affine transform, Colour colour) : base(source, transform, colour)
        {
            FilletRadius = source.FilletRadius;
            _path = source._path.Transform(transform);
        }

        /// <summary>Radius of the arcs rounding the corners of the polyline; null for sharp corners.</summary>
        public double? FilletRadius { get; }

        /// <summary>The vertices of the polyline, in the coordinates of the body.</summary>
        public IReadOnlyList<double[]> Points => ((PolylineSegment)Directrix.Segments[0]).Vertices;

        /// <inheritdoc />
        public override CompositeCurve Path => _path;

        /// <summary>
        /// The polyline with each corner rounded by an arc of <paramref name="radius"/> tangent to both of its segments, in the plane of the
        /// two segments; straight corners stay as they are.
        /// </summary>
        /// <exception cref="ArgumentException">The arcs of the two ends of a segment would overlap.</exception>
        private static CompositeCurve Filleted(IReadOnlyList<double[]> vertices, double radius)
        {
            var points = new List<double[]>();
            foreach (var v in vertices)
                if (points.Count == 0 || !SweepFaceting.Near(points[points.Count - 1], v)) points.Add(v);
            var n = points.Count;
            var closed = n > 3 && SweepFaceting.Near(points[0], points[n - 1]);
            if (closed) points.RemoveAt(--n);
            if (n < 2) return new CompositeCurve(new[] { new PolylineSegment(vertices) });

            var arcs = new ArcSegment[n];
            var setbacks = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (!closed && (i == 0 || i == n - 1)) continue;
                var corner = points[i];
                var u = Normalize(Subtract(points[(i + n - 1) % n], corner));
                var w = Normalize(Subtract(points[(i + 1) % n], corner));
                var angle = Math.Acos(Math.Max(-1, Math.Min(1, Dot(u, w))));
                // A straight corner needs no arc; a corner that folds back is refused with the stations.
                if (Math.PI - angle < 1e-9 || angle < 1e-9) continue;
                setbacks[i] = radius / Math.Tan(angle / 2);
                var start = Add(corner, Scale(u, setbacks[i]));
                var end = Add(corner, Scale(w, setbacks[i]));
                var centre = Add(corner, Scale(Normalize(Add(u, w)), radius / Math.Sin(angle / 2)));
                var x = Normalize(Subtract(start, centre));
                var normal = Normalize(Cross(Subtract(start, centre), Subtract(end, centre)));
                arcs[i] = new ArcSegment(new Affine(centre, x, Cross(normal, x), normal), radius, radius, 0, Math.PI - angle, start, end);
            }

            var segments = new List<CurveSegment>();
            var count = closed ? n : n - 1;
            for (int i = 0; i < count; i++)
            {
                var j = (i + 1) % n;
                if (setbacks[i] + setbacks[j] > Vector3.Distance(points[i], points[j]) * (1 + 1e-9))
                    throw new ArgumentException("The fillet radius is too large: the arcs of two corners overlap on the segment between them.", "filletRadius");
                if (arcs[i] != null) segments.Add(arcs[i]);
                var from = arcs[i]?.EndPoint ?? points[i];
                var to = arcs[j]?.StartPoint ?? points[j];
                if (!SweepFaceting.Near(from, to)) segments.Add(new PolylineSegment(new[] { from, to }));
            }
            return new CompositeCurve(segments);
        }

        internal override BodyItem Scaled(double factor) =>
            new SweptDiskSolidPolygonal(Points.Select(p => Scale(p, factor)), Radius * factor, InnerRadius * factor, FilletRadius * factor, Colour) { Source = Source };

        private protected override BodyItem Recoloured(Colour colour) => new SweptDiskSolidPolygonal(this, Affine.Identity, colour) { Source = Source };

        private protected override BodyItem Transformed(Affine transform) =>
            ArcSegment.IsRigid(transform) ? new SweptDiskSolidPolygonal(this, transform, Colour) : (BodyItem)ToMesh().Transform(transform);
    }
}
