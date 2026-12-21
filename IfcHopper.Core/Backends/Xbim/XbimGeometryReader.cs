using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc.Extensions;
using Xbim.Ifc4.Interfaces;
using static IfcHopper.Core.Geometry.Vector3;
using static IfcHopper.Core.Geometry.ProfileOutlines;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <summary>
    /// Facets the Body representation of a product into world meshes (metres): face sets, faceted Breps and surface models,
    /// extruded area solids, half space clippings and mapped items. Other items are listed as skipped, by IFC class.
    /// </summary>
    internal partial class XbimGeometryReader
    {
        private const string BodyIdentifier = "Body";

        /// <summary>Representation types of 3D bodies, used when a file does not label its representations.</summary>
        private static readonly HashSet<string> SolidTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Tessellation", "Brep", "SweptSolid", "AdvancedSweptSolid", "SurfaceModel", "MappedRepresentation", "AdvancedBrep", "CSG", "Clipping", "SolidModel",
        };

        /// <summary>Largest distance between sampled alignment curves and the true curve, in metres.</summary>
        private const double ChordTolerance = 0.005;

        private readonly double _toMetres;
        private readonly XbimAlignments _alignments;
        private readonly ICollection<string> _skipped;
        private readonly FacetCache _mappedFacets;
        private readonly StyleIndex _styles;
        private readonly XbimRawEntities _raw;
        private readonly HashSet<IIfcMappedItem> _mapping = new HashSet<IIfcMappedItem>();

        /// <param name="raw">The point lists the model was parsed without (<see cref="XbimDocumentCache.RawEntitiesOf"/>); null for a full model.</param>
        /// <remarks>
        /// With <paramref name="raw"/>, reading face sets and indexed poly curves reads the file; a changed source file then throws
        /// <see cref="XbimSourceChangedException"/> from <see cref="Read(IIfcProduct)"/> and <see cref="Read(IIfcTypeProduct)"/>.
        /// </remarks>
        public XbimGeometryReader(double toMetres, XbimAlignments alignments, ICollection<string> skipped, FacetCache mappedFacets, StyleIndex styles, XbimRawEntities raw = null)
        {
            _toMetres = toMetres;
            _alignments = alignments;
            _skipped = skipped;
            _mappedFacets = mappedFacets ?? throw new ArgumentNullException(nameof(mappedFacets));
            _styles = styles ?? throw new ArgumentNullException(nameof(styles));
            _raw = raw;
        }

        public List<MeshGeometry> Read(IIfcProduct product)
        {
            var meshes = new List<MeshGeometry>();
            var items = BodyRepresentations(product).SelectMany(r => r.Items).ToList();
            if (items.Count == 0) return meshes;

            Affine world;
            try
            {
                world = _alignments.Resolve(product.ObjectPlacement);
            }
            catch (NotSupportedException e)
            {
                _skipped.Add($"{product.ObjectPlacement.ExpressType.Name} ({e.Message})");
                return meshes;
            }
            catch (Exception e)
            {
                _skipped.Add($"{product.ExpressType.Name} #{product.EntityLabel} placement ({e.GetType().Name})");
                return meshes;
            }

            foreach (var item in items) AddItem(item, world, null, meshes);
            return meshes;
        }

        /// <summary>Meshes of the Body representation maps of a type, in type coordinates (metres).</summary>
        public List<MeshGeometry> Read(IIfcTypeProduct type)
        {
            var meshes = new List<MeshGeometry>();
            foreach (var map in BodyMaps(type))
            {
                Affine origin;
                try { origin = Axis(map.MappingOrigin); }
                catch (Exception e)
                {
                    _skipped.Add($"{map.ExpressType.Name} #{map.EntityLabel} mapping origin ({e.GetType().Name})");
                    continue;
                }

                foreach (var item in map.MappedRepresentation.Items)
                    AddItem(item, origin, null, meshes, isMappedSource: true);
            }
            return meshes;
        }

        /// <summary>
        /// Transform from the coordinates of <paramref name="type"/> to world (metres) when the Body of <paramref name="product"/> maps each
        /// Body map of the type once, with the same target and without a style of its own; otherwise null.
        /// </summary>
        public Affine InstanceTransform(IIfcProduct product, IIfcTypeProduct type)
        {
            var maps = BodyMaps(type).ToList();
            var items = BodyRepresentations(product).SelectMany(r => r.Items).ToList();
            var mapped = items.OfType<IIfcMappedItem>().ToList();
            if (maps.Count == 0 || mapped.Count != items.Count || mapped.Count != maps.Count || mapped.Any(m => _styles.Of(m).Count > 0)
                || maps.Any(map => !mapped.Any(m => m.MappingSource == map)))
                return null;

            try
            {
                var targets = mapped.Select(m => Operator(m.MappingTarget)).ToList();
                if (targets.Any(t => !Close(t, targets[0]))) return null;
                var world = _alignments.Resolve(product.ObjectPlacement).Compose(targets[0]);
                return new Affine(Scale(world.Origin, _toMetres), world.X, world.Y, world.Z);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool Close(Affine a, Affine b) =>
            new[] { (a.Origin, b.Origin), (a.X, b.X), (a.Y, b.Y), (a.Z, b.Z) }.All(p => Distance(p.Item1, p.Item2) <= 1e-9 * (1 + Math.Sqrt(Dot(p.Item1, p.Item1))));

        /// <summary>Representation maps of a type that hold its Body.</summary>
        internal static IEnumerable<IIfcRepresentationMap> BodyMaps(IIfcTypeProduct type)
        {
            var maps = type.RepresentationMaps.Where(m => m.MappedRepresentation is IIfcShapeRepresentation).ToList();
            var body = BodyOf(maps.Select(m => (IIfcShapeRepresentation)m.MappedRepresentation)).ToList();
            return maps.Where(m => body.Contains((IIfcShapeRepresentation)m.MappedRepresentation));
        }

        private Colour StyleColour(IIfcRepresentationItem item) => SurfaceColour(_styles.Of(item));

        /// <summary>Colour of the first surface style of styled items (IFC4 styles or IFC2X3 style assignments), or null.</summary>
        internal static Colour SurfaceColour(IEnumerable<IIfcStyledItem> styledItems)
        {
            var styles = styledItems.SelectMany(s => s.Styles)
                .SelectMany(s => s is IIfcPresentationStyleAssignment assignment ? assignment.Styles.Cast<object>() : new object[] { s });
            var shading = styles.OfType<IIfcSurfaceStyle>().SelectMany(s => s.Styles).OfType<IIfcSurfaceStyleShading>().FirstOrDefault(s => s.SurfaceColour != null);
            if (shading == null) return null;

            var rgb = shading.SurfaceColour;
            return new Colour(Double(rgb.Red), Double(rgb.Green), Double(rgb.Blue), shading.Transparency.HasValue ? Double(shading.Transparency.Value) : 0);
        }

        internal static IEnumerable<IIfcShapeRepresentation> BodyRepresentations(IIfcProduct product) =>
            BodyOf(product.Representation?.Representations.OfType<IIfcShapeRepresentation>() ?? Enumerable.Empty<IIfcShapeRepresentation>());

        /// <summary>The Body representations, or when none is labelled, the unlabelled ones of a solid representation type.</summary>
        private static IEnumerable<IIfcShapeRepresentation> BodyOf(IEnumerable<IIfcShapeRepresentation> representations)
        {
            var shapes = representations.ToList();
            var body = shapes.Where(IsBody).ToList();
            return body.Count > 0 ? body : shapes.Where(s => s.RepresentationIdentifier == null && SolidTypes.Contains(s.RepresentationType?.ToString() ?? ""));
        }

        private static bool IsBody(IIfcShapeRepresentation shape)
        {
            var identifier = shape.RepresentationIdentifier?.ToString();
            if (!string.IsNullOrEmpty(identifier)) return identifier.Equals(BodyIdentifier, StringComparison.OrdinalIgnoreCase);
            return shape.ContextOfItems is IIfcGeometricRepresentationSubContext sub && BodyIdentifier.Equals(sub.ContextIdentifier?.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Adds the meshes of an item; its own style wins over <paramref name="inherited"/> (the style of an enclosing mapped item).</summary>
        private void AddItem(IIfcRepresentationItem item, Affine transform, Colour inherited, List<MeshGeometry> meshes, bool isMappedSource = false)
        {
            try
            {
                var colour = StyleColour(item) ?? inherited;
                if (item is IIfcMappedItem mapped)
                {
                    if (!_mapping.Add(mapped)) throw new InvalidDataException("Cyclic representation map.");
                    try
                    {
                        var source = mapped.MappingSource;
                        var mappedTransform = transform.Compose(Operator(mapped.MappingTarget)).Compose(Axis(source.MappingOrigin));
                        foreach (var inner in source.MappedRepresentation.Items) AddItem(inner, mappedTransform, colour, meshes, isMappedSource: true);
                    }
                    finally { _mapping.Remove(mapped); }
                    return;
                }

                var mesh = isMappedSource ? _mappedFacets.Get(item, Facet) : Facet(item);
                if (mesh.Faces.Count > 0) meshes.Add(ToWorld(mesh, transform).WithColour(colour));
            }
            catch (NotSupportedException e)
            {
                _skipped.Add(e.Message == item.ExpressType.Name ? e.Message : $"{item.ExpressType.Name} ({e.Message})");
            }
            // Failing to read the source file (changed since it was read, locked) is not a problem of this item: let the caller report it.
            catch (Exception e) when (!(e is IOException) && !(e is UnauthorizedAccessException))
            {
                _skipped.Add($"{item.ExpressType.Name} #{item.EntityLabel} ({e.GetType().Name})");
            }
        }

        /// <summary>
        /// Facets shared by mapped occurrences and type geometry within one read object graph, keyed by source item label.
        /// Only mapped source items are retained. The loader owns this cache, and uses it on the model's owning thread.
        /// Local meshes are immutable to readers. Occurrence transforms and inherited styles apply to independent world meshes.
        /// </summary>
        internal sealed class FacetCache
        {
            private readonly Dictionary<int, LocalMesh> _facets = new Dictionary<int, LocalMesh>();
            internal int Computations { get; private set; }

            internal LocalMesh Get(IIfcRepresentationItem item, Func<IIfcRepresentationItem, LocalMesh> facet)
            {
                if (_facets.TryGetValue(item.EntityLabel, out var cached)) return cached;
                Computations++;
                return _facets[item.EntityLabel] = facet(item);
            }
        }

        /// <summary>
        /// The styled items (IfcStyledItem) of each representation item of one model, indexed once on first use.
        /// </summary>
        /// <remarks>
        /// xBIM's in-memory model evaluates the inverse <c>IfcRepresentationItem.StyledByItem</c> by scanning every IfcStyledItem of the
        /// model (Xbim.Essentials 6.1.605). Reading every body then costs styled items × items: city models with one style per mesh
        /// (250,000 of each) spent about 13 ms per element, close to an hour for the model. The index makes each lookup constant time.
        /// It holds the model's entities, so it must not outlive the model; the loader owns it, like <see cref="FacetCache"/>.
        /// The index is valid while the model is unchanged: read models are never edited, because writes reopen the source file.
        /// Thread-safe: built once under a lock, then only read.
        /// </remarks>
        internal sealed class StyleIndex
        {
            private static readonly IReadOnlyList<IIfcStyledItem> None = Array.Empty<IIfcStyledItem>();
            private readonly Lazy<Dictionary<IIfcRepresentationItem, List<IIfcStyledItem>>> _byItem;

            /// <param name="model">The model whose styled items are indexed on the first lookup.</param>
            public StyleIndex(IModel model)
            {
                if (model == null) throw new ArgumentNullException(nameof(model));
                _byItem = new Lazy<Dictionary<IIfcRepresentationItem, List<IIfcStyledItem>>>(() =>
                {
                    var index = new Dictionary<IIfcRepresentationItem, List<IIfcStyledItem>>();
                    foreach (var styled in model.Instances.OfType<IIfcStyledItem>())
                    {
                        if (styled.Item == null) continue;
                        if (!index.TryGetValue(styled.Item, out var list)) index[styled.Item] = list = new List<IIfcStyledItem>(1);
                        list.Add(styled);
                    }
                    return index;
                }, System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            }

            /// <summary>The styled items of <paramref name="item"/> in file order; empty when it has none. Do not change the result.</summary>
            public IReadOnlyList<IIfcStyledItem> Of(IIfcRepresentationItem item) =>
                _byItem.Value.TryGetValue(item, out var styles) ? styles : None;
        }

        private LocalMesh Facet(IIfcRepresentationItem item)
        {
            switch (item)
            {
                case IIfcTriangulatedFaceSet faceSet: return TriangulatedFaceSet(faceSet);
                case IIfcPolygonalFaceSet faceSet: return PolygonalFaceSet(faceSet);
                case IIfcFacetedBrep brep: return Faces(brep.Outer.CfsFaces, true);
                case IIfcShellBasedSurfaceModel model: return Faces(model.SbsmBoundary.OfType<IIfcConnectedFaceSet>().SelectMany(s => s.CfsFaces), false);
                case IIfcFaceBasedSurfaceModel model: return Faces(model.FbsmFaces.SelectMany(s => s.CfsFaces), false);
                case IIfcExtrudedAreaSolid solid: return Extrusion(solid);
                case global::Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal solid: return SectionedSolid(solid);
                case IIfcBooleanResult boolean: return Clipping(boolean);
                default: throw Unsupported(item);
            }
        }

        /// <summary>A solid minus a plain half space (IfcBooleanClippingResult, or an IfcBooleanResult of that form).</summary>
        private LocalMesh Clipping(IIfcBooleanResult boolean)
        {
            if (boolean.Operator != IfcBooleanOperator.DIFFERENCE) throw new NotSupportedException(boolean.Operator.ToString());
            if (!(boolean.SecondOperand is IIfcHalfSpaceSolid halfSpace) || halfSpace is IIfcPolygonalBoundedHalfSpace)
                throw Unsupported(boolean.SecondOperand as IPersistEntity);
            if (!(halfSpace.BaseSurface is IIfcPlane plane)) throw Unsupported(halfSpace.BaseSurface);
            if (!(boolean.FirstOperand is IIfcRepresentationItem first)) throw Unsupported(boolean.FirstOperand as IPersistEntity);

            var solid = Facet(first);
            if (solid.Closed && new MeshGeometry(solid.Vertices, solid.Faces, true).SignedVolume() < 0) solid.Faces.ForEach(Array.Reverse);
            var position = Axis(plane.Position);
            return MeshClipper.Clip(solid, position.Origin, halfSpace.AgreementFlag ? position.Z : Scale(position.Z, -1));
        }

        /// <summary>World mesh in metres; closed meshes are turned outwards, also when the file has them inside out.</summary>
        private MeshGeometry ToWorld(LocalMesh mesh, Affine transform)
        {
            var mirrored = transform.IsMirrored;
            var world = new MeshGeometry(
                mesh.Vertices.Select(v => transform.Apply(v).Select(c => c * _toMetres).ToArray()),
                mesh.Faces.Select(f => mirrored ? f.Reverse().ToArray() : f),
                mesh.Closed);
            return world.IsClosed && world.SignedVolume() < 0 ? world.Flip() : world;
        }

        /// <summary>
        /// Points of the point list of <paramref name="owner"/> (padded to three coordinates, file units): from the model, or from the
        /// file when the model was parsed without 3D point lists (then <paramref name="points"/> is null).
        /// </summary>
        private List<double[]> PointsOf(IPersistEntity owner, IIfcCartesianPointList points)
        {
            switch (points)
            {
                case IIfcCartesianPointList3D list: return list.CoordList.Select(Coordinates).ToList();
                case IIfcCartesianPointList2D list: return list.CoordList.Select(Coordinates).ToList();
                case null: return _raw?.CoordinatesOf(owner.EntityLabel) ?? throw new InvalidDataException("Missing point list.");
                default: throw Unsupported(points);
            }
        }

        private LocalMesh TriangulatedFaceSet(IIfcTriangulatedFaceSet faceSet)
        {
            var mesh = new LocalMesh { Closed = faceSet.Closed == true };
            mesh.Vertices.AddRange(PointsOf(faceSet, faceSet.Coordinates));
            var map = PointIndexMap(faceSet.PnIndex);
            foreach (var triangle in faceSet.CoordIndex) mesh.AddFace(triangle.Select(i => map(Int(i))).ToList());
            return mesh;
        }

        private LocalMesh PolygonalFaceSet(IIfcPolygonalFaceSet faceSet)
        {
            var mesh = new LocalMesh { Closed = faceSet.Closed == true };
            mesh.Vertices.AddRange(PointsOf(faceSet, faceSet.Coordinates));
            var map = PointIndexMap(faceSet.PnIndex);
            foreach (var face in faceSet.Faces)
            {
                var holes = (face as IIfcIndexedPolygonalFaceWithVoids)?.InnerCoordIndices.Select(h => h.Select(i => map(Int(i))).ToList()).ToList();
                mesh.AddFace(face.CoordIndex.Select(i => map(Int(i))).ToList(), holes);
            }
            return mesh;
        }

        /// <summary>Maps 1-based face indices to 0-based vertex indices, through PnIndex when present.</summary>
        private static Func<int, int> PointIndexMap(IEnumerable pnIndex)
        {
            var pn = pnIndex?.Cast<object>().Select(Int).ToList();
            return pn != null && pn.Count > 0 ? i => pn[i - 1] - 1 : (Func<int, int>)(i => i - 1);
        }

        private static LocalMesh Faces(IEnumerable<IIfcFace> faces, bool closed)
        {
            var mesh = new LocalMesh { Closed = closed };
            foreach (var face in faces)
            {
                var bounds = face.Bounds.ToList();
                var outer = bounds.FirstOrDefault(b => b is IIfcFaceOuterBound) ?? bounds.FirstOrDefault();
                if (outer == null) continue;
                var holes = bounds.Where(b => b != outer).Select(b => mesh.AddLoop(Loop(b))).ToList();
                mesh.AddFace(mesh.AddLoop(Loop(outer)), holes);
            }
            return mesh;
        }

        private static IEnumerable<double[]> Loop(IIfcFaceBound bound)
        {
            if (!(bound.Bound is IIfcPolyLoop loop)) throw Unsupported(bound.Bound);
            var points = loop.Polygon.Select(Point).ToList();
            if (!bound.Orientation) points.Reverse();
            return points;
        }

        /// <summary>Profile extruded along its direction: caps keep the profile holes, side faces point outwards.</summary>
        private LocalMesh Extrusion(IIfcExtrudedAreaSolid solid)
        {
            var offset = Scale(Normalize(Direction(solid.ExtrudedDirection)), Double(solid.Depth));
            var mesh = new LocalMesh { Closed = true };
            foreach (var region in Profile(solid.SweptArea))
            {
                var loops = new[] { Oriented(region.Outer, true) }.Concat(region.Holes.Select(h => Oriented(h, false))).ToList();
                var bottom = loops.Select(l => mesh.AddLoop(l)).ToList();
                var top = loops.Select(l => mesh.AddLoop(l.Select(p => Add(p, offset)))).ToList();

                mesh.AddFace(top[0], top.Skip(1).ToList());
                mesh.AddFace(Enumerable.Reverse(bottom[0]).ToList(), bottom.Skip(1).ToList());
                for (int k = 0; k < loops.Count; k++)
                    for (int i = 0, n = bottom[k].Count; i < n; i++)
                        mesh.Faces.Add(new[] { bottom[k][i], bottom[k][(i + 1) % n], top[k][(i + 1) % n], top[k][i] });
            }

            if (offset[2] < 0) mesh.Faces.ForEach(Array.Reverse);
            if (solid.Position != null)
            {
                var position = Axis(solid.Position);
                for (int i = 0; i < mesh.Vertices.Count; i++) mesh.Vertices[i] = position.Apply(mesh.Vertices[i]);
            }
            return mesh;
        }

        /// <summary>
        /// Cross sections swept along the directrix: each profile lies in the vertical plane across the horizontal tangent
        /// (profile X to the left, Y up, tilted by cant), and consecutive profiles with the same structure are interpolated linearly.
        /// </summary>
        private LocalMesh SectionedSolid(global::Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal solid)
        {
            var curve = _alignments.Curve(solid.Directrix);
            // A longitudinal offset moves a cross section along the directrix; vertical offsets are perpendicular to it, as IFC 4.3 measures them.
            var positions = solid.CrossSectionPositions.Select(_alignments.Expression).Select(e => (Distance: e.Distance + e.Longitudinal, e.Lateral, e.Vertical)).ToList();
            var sections = solid.CrossSections.Select(p => Profile(p).ToList()).ToList();
            if (positions.Count < 2 || positions.Count != sections.Count) throw new NotSupportedException("cross sections and positions do not match");
            if (sections.Any(s => !SameStructure(s, sections[0]))) throw new NotSupportedException("cross sections with different point counts");

            // Orient every section like the first one, so interpolated loops keep their correspondence.
            var reverse = sections[0].Select(r => (Outer: Area(r.Outer) < 0, Holes: r.Holes.Select(h => Area(h) > 0).ToList())).ToList();
            sections = sections.Select(s => s.Select((r, i) => new Region
            {
                Outer = reverse[i].Outer ? Enumerable.Reverse(r.Outer).ToList() : r.Outer,
                Holes = r.Holes.Select((h, j) => reverse[i].Holes[j] ? Enumerable.Reverse(h).ToList() : h).ToList(),
            }).ToList()).ToList();

            var mesh = new LocalMesh { Closed = true };
            var rings = new List<List<(List<int> Outer, List<List<int>> Holes)>>();
            var reach = sections.SelectMany(s => s).SelectMany(r => r.Outer).Max(p => Math.Sqrt(p[0] * p[0] + p[1] * p[1]));
            foreach (var s in curve.Stations(positions[0].Distance, positions[positions.Count - 1].Distance, ChordTolerance / _toMetres, reach))
            {
                var span = 0;
                while (span < positions.Count - 2 && positions[span + 1].Distance <= s) span++;
                var (a, b) = (positions[span], positions[span + 1]);
                var f = b.Distance > a.Distance ? Math.Max(0, Math.Min(1, (s - a.Distance) / (b.Distance - a.Distance))) : 0;
                var frame = XbimAlignments.CurveFrame(curve, s, a.Lateral + f * (b.Lateral - a.Lateral), a.Vertical + f * (b.Vertical - a.Vertical));

                List<int> Ring(List<double[]> from, List<double[]> to) =>
                    mesh.AddLoop(from.Select((p, i) => frame.Apply(new[] { 0, p[0] + f * (to[i][0] - p[0]), p[1] + f * (to[i][1] - p[1]) })));
                rings.Add(sections[span].Select((r, i) => (Ring(r.Outer, sections[span + 1][i].Outer),
                    r.Holes.Select((h, j) => Ring(h, sections[span + 1][i].Holes[j])).ToList())).ToList());
            }

            var first = rings[0];
            var last = rings[rings.Count - 1];
            for (int r = 0; r < first.Count; r++)
            {
                mesh.AddFace(Enumerable.Reverse(first[r].Outer).ToList(), first[r].Holes);
                mesh.AddFace(last[r].Outer, last[r].Holes);
            }
            for (int k = 0; k + 1 < rings.Count; k++)
                for (int r = 0; r < rings[k].Count; r++)
                    foreach (var (loop, next) in new[] { (rings[k][r].Outer, rings[k + 1][r].Outer) }.Concat(rings[k][r].Holes.Zip(rings[k + 1][r].Holes, (h, n) => (h, n))))
                        for (int i = 0, n = loop.Count; i < n; i++)
                            mesh.Faces.Add(new[] { loop[i], loop[(i + 1) % n], next[(i + 1) % n], next[i] });
            return mesh;
        }

        private static bool SameStructure(List<Region> a, List<Region> b) =>
            a.Count == b.Count && a.Zip(b, (x, y) => x.Outer.Count == y.Outer.Count && x.Holes.Count == y.Holes.Count &&
                x.Holes.Zip(y.Holes, (h, k) => h.Count == k.Count).All(same => same)).All(same => same);

        internal static Affine FromMatrix(global::Xbim.Common.Geometry.XbimMatrix3D m) =>
            new Affine(new[] { m.OffsetX, m.OffsetY, m.OffsetZ }, new[] { m.M11, m.M12, m.M13 }, new[] { m.M21, m.M22, m.M23 }, new[] { m.M31, m.M32, m.M33 });

        internal static Affine Axis(IIfcAxis2Placement placement)
        {
            switch (placement)
            {
                case IIfcAxis2Placement3D axis:
                    {
                        var z = axis.Axis != null ? Normalize(Direction(axis.Axis)) : new[] { 0.0, 0, 1 };
                        var x = FirstProjectedAxis(z, axis.RefDirection);
                        return new Affine(Point(axis.Location), x, Cross(z, x), z);
                    }
                case IIfcAxis2Placement2D axis:
                    {
                        var z = new[] { 0.0, 0, 1 };
                        var x = FirstProjectedAxis(z, axis.RefDirection);
                        return new Affine(Point(axis.Location), x, Cross(z, x), z);
                    }
                default:
                    return Affine.Identity;
            }
        }

        /// <summary>IfcCartesianTransformationOperator per the IFC BaseAxis function; may scale non-uniformly and mirror.</summary>
        private static Affine Operator(IIfcCartesianTransformationOperator op)
        {
            var z = op is IIfcCartesianTransformationOperator3D op3D && op3D.Axis3 != null ? Normalize(Direction(op3D.Axis3)) : new[] { 0.0, 0, 1 };
            var x = FirstProjectedAxis(z, op.Axis1);
            var y = op.Axis2 != null ? Direction(op.Axis2) : Cross(z, x);
            y = Normalize(Subtract(Subtract(y, Scale(x, Dot(y, x))), Scale(z, Dot(y, z))));

            var scale = Double(op.Scl);
            var scaleY = op is IIfcCartesianTransformationOperator3DnonUniform n3 ? Double(n3.Scl2)
                : op is IIfcCartesianTransformationOperator2DnonUniform n2 ? Double(n2.Scl2) : scale;
            var scaleZ = op is IIfcCartesianTransformationOperator3DnonUniform n3z ? Double(n3z.Scl3) : scale;
            return new Affine(op.LocalOrigin != null ? Point(op.LocalOrigin) : new[] { 0.0, 0, 0 }, Scale(x, scale), Scale(y, scaleY), Scale(z, scaleZ));
        }

        private static double[] FirstProjectedAxis(double[] z, IIfcDirection reference)
        {
            var v = reference != null ? Direction(reference) : Math.Abs(z[0] - 1) > 1e-9 ? new[] { 1.0, 0, 0 } : new[] { 0.0, 1, 0 };
            return Normalize(Subtract(v, Scale(z, Dot(v, z))));
        }

        internal static NotSupportedException Unsupported(IPersistEntity entity) => new NotSupportedException(entity?.ExpressType.Name ?? "missing entity");

        internal static double[] Point(IIfcCartesianPoint point) =>
            point == null ? throw new InvalidDataException("Missing Cartesian point.") : Coordinates(point.Coordinates);
        internal static double[] Direction(IIfcDirection direction) => Coordinates(direction.DirectionRatios);
        private static double[] Coordinates(IEnumerable values) => Pad(values.Cast<object>().Select(Double).ToList());
        private static double[] Pad(List<double> values) => new[] { values[0], values[1], values.Count > 2 ? values[2] : 0.0 };
        internal static double Double(object value) => Convert.ToDouble(value is IExpressValueType v ? v.Value : value);
        private static int Int(object value) => Convert.ToInt32(value is IExpressValueType v ? v.Value : value);

    }
}
