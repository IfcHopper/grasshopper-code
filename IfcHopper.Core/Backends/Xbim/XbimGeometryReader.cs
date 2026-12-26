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
        private readonly Func<global::Xbim.Ifc4x3.GeometryResource.IfcCurve, AlignmentLink> _alignmentOf;
        private readonly HashSet<IIfcMappedItem> _mapping = new HashSet<IIfcMappedItem>();

        /// <param name="raw">The point lists the model was parsed without (<see cref="XbimDocumentCache.RawEntitiesOf"/>); null for a full model.</param>
        /// <param name="alignmentOf">The alignment a directrix belongs to, so that solids along it are read as such; null to facet them.</param>
        /// <remarks>
        /// With <paramref name="raw"/>, reading face sets and indexed poly curves reads the file; a changed source file then throws
        /// <see cref="XbimSourceChangedException"/> from <see cref="Read(IIfcProduct)"/> and <see cref="Read(IIfcTypeProduct)"/>.
        /// </remarks>
        public XbimGeometryReader(double toMetres, XbimAlignments alignments, ICollection<string> skipped, FacetCache mappedFacets, StyleIndex styles, XbimRawEntities raw = null,
            Func<global::Xbim.Ifc4x3.GeometryResource.IfcCurve, AlignmentLink> alignmentOf = null)
        {
            _alignmentOf = alignmentOf;
            _toMetres = toMetres;
            _alignments = alignments;
            _skipped = skipped;
            _mappedFacets = mappedFacets ?? throw new ArgumentNullException(nameof(mappedFacets));
            _styles = styles ?? throw new ArgumentNullException(nameof(styles));
            _raw = raw;
        }

        /// <summary>
        /// Items of the Body of a product in world coordinates (metres): extruded and revolved solids (plain and tapered) as solids, other
        /// items faceted. Items that cannot be read are listed in the skipped collection.
        /// </summary>
        public List<BodyItem> Read(IIfcProduct product)
        {
            var meshes = new List<BodyItem>();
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

        /// <summary>Items of the Body representation maps of a type, in type coordinates (metres), as for products.</summary>
        public List<BodyItem> Read(IIfcTypeProduct type)
        {
            var meshes = new List<BodyItem>();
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

        /// <summary>The colour of the item's own style, or null.</summary>
        internal Colour StyleColourOf(IIfcRepresentationItem item) => StyleColour(item);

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
        private void AddItem(IIfcRepresentationItem item, Affine transform, Colour inherited, List<BodyItem> meshes, bool isMappedSource = false)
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

                // Differences of solids (what IfcHopper writes for cut bodies) are cut bodies; differences with half spaces stay clipped meshes.
                if (CutRoot(item) is IIfcBooleanResult difference)
                {
                    var cut = Cut(difference, transform).WithColour(colour);
                    if (!isMappedSource) cut.Source = item;
                    meshes.Add(cut);
                    return;
                }

                // Unions, intersections and clippings by half spaces stay parametric, built in world metres like cut bodies.
                if (Combined(item, transform) is BodyItem combined)
                {
                    var placedCombined = combined.WithColour(colour);
                    if (!isMappedSource) placedCombined.Source = item;
                    meshes.Add(placedCombined);
                    return;
                }

                // Solids along an alignment are built in world metres, tied to the alignment, when the product is placed where the alignment is.
                if (!isMappedSource && AlongAlignment(item, transform) is BodyItem along)
                {
                    var placedAlong = along.WithColour(colour);
                    placedAlong.Source = item;
                    meshes.Add(placedAlong);
                    return;
                }

                // Solids and Breps stay parametric: built in file units, moved, then scaled to metres. One of a type's map is built once and shared.
                var solid = isMappedSource ? _mappedFacets.GetSolid(item, Parametric) : Parametric(item);
                if (solid != null)
                {
                    var placed = Placed(solid, transform).WithColour(colour);
                    // The entity is kept for in-place edits only for the product's own items, not for those of a type's map.
                    if (!isMappedSource) placed.Source = item;
                    meshes.Add(placed);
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
            private readonly Dictionary<int, BodyItem> _solids = new Dictionary<int, BodyItem>();

            /// <summary>Facets and solids built for mapped source items.</summary>
            internal int Computations { get; private set; }

            /// <summary>The solid or Brep of a mapped source item, built once (null when the item is not one IfcHopper keeps).</summary>
            internal BodyItem GetSolid(IIfcRepresentationItem item, Func<IIfcRepresentationItem, BodyItem> build)
            {
                if (_solids.TryGetValue(item.EntityLabel, out var cached)) return cached;
                var solid = build(item);
                if (solid != null) Computations++;
                return _solids[item.EntityLabel] = solid;
            }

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
                case IIfcExtrudedAreaSolid _:
                case IIfcRevolvedAreaSolid _:
                case IIfcSurfaceOfLinearExtrusion _:
                case IIfcSurfaceOfRevolution _:
                    return Solid(item).FacetLocal();
                case global::Xbim.Ifc4x3.GeometricModelResource.IfcDirectrixDerivedReferenceSweptAreaSolid derived: return DerivedSweep(derived);
                case IIfcFixedReferenceSweptAreaSolid _:
                case IIfcSurfaceCurveSweptAreaSolid _:
                case IIfcSweptDiskSolid _:
                    switch (Sweep(item))
                    {
                        case SweptAreaSolid sweep: return sweep.FacetLocal();
                        case SweptDiskSolid disk: return disk.FacetLocal();
                        default: throw Unsupported(item);
                    }
                case global::Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal solid: return SectionedSolid(solid);
                case IIfcCsgPrimitive3D _: return Primitive(item).FacetLocal();
                case IIfcCsgSolid csg when csg.TreeRootExpression is IIfcCsgPrimitive3D: return Primitive(item).FacetLocal();
                case IIfcBooleanResult boolean: return Clipping(boolean);
                case IIfcCsgSolid csg when csg.TreeRootExpression is IIfcBooleanResult boolean: return Clipping(boolean);
                default: throw Unsupported(item);
            }
        }

        /// <summary>The boolean of an item when it is a difference of solids (not a half space clipping), also inside an IfcCsgSolid; else null.</summary>
        private static IIfcBooleanResult CutRoot(IIfcRepresentationItem item)
        {
            var boolean = item is IIfcCsgSolid csg ? csg.TreeRootExpression as IIfcBooleanResult : item as IIfcBooleanResult;
            return boolean != null && boolean.Operator == IfcBooleanOperator.DIFFERENCE && !(boolean.SecondOperand is IIfcHalfSpaceSolid) ? boolean : null;
        }

        /// <summary>A difference as a cut body in metres; nested differences of its first operand become cuts of one body.</summary>
        private CutBody Cut(IIfcBooleanResult difference, Affine transform)
        {
            var cuts = new List<BodyItem>();
            var first = difference.FirstOperand;
            cuts.Add(Operand(difference.SecondOperand, transform));
            while (first is IIfcBooleanResult nested && CutRoot(nested) != null)
            {
                cuts.Insert(0, Operand(nested.SecondOperand, transform));
                first = nested.FirstOperand;
            }
            return new CutBody(Operand(first, transform), cuts);
        }

        /// <summary>An operand of a boolean as a body item in metres: a solid, a cut body, or a mesh (clippings by half spaces included).</summary>
        private BodyItem Operand(IIfcBooleanOperand operand, Affine transform)
        {
            if (!(operand is IIfcRepresentationItem item)) throw Unsupported(operand as IPersistEntity);
            if (CutRoot(item) is IIfcBooleanResult difference) return Cut(difference, transform).WithColour(StyleColour(item));
            if (Combined(item, transform) is BodyItem combined) return combined.WithColour(StyleColour(item));
            var solid = Parametric(item);
            if (solid != null) return Placed(solid, transform).WithColour(StyleColour(item));
            return ToWorld(Facet(item), transform).WithColour(StyleColour(item));
        }

        /// <summary>
        /// A solid minus a plain half space (IfcBooleanClippingResult, or an IfcBooleanResult of that form), faceted: for clippings that
        /// <see cref="Combined"/> does not keep. IFC 4.3 IfcHalfSpaceSolid: with AgreementFlag true the half space is the side the plane's
        /// normal points away from, so the solid keeps the side it points into.
        /// </summary>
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
            return MeshClipper.Clip(solid, position.Origin, halfSpace.AgreementFlag ? Scale(position.Z, -1) : position.Z);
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

        /// <summary>
        /// The Core extrusion of an IFC one, in file units (converted to metres with the rest of the mesh by <see cref="ToWorld"/>).
        /// </summary>
        /// <exception cref="NotSupportedException">The profile is not supported.</exception>
        /// <exception cref="ArgumentException">The extrusion is invalid, e.g. a direction in the profile plane.</exception>
        internal ExtrudedAreaSolid Extrusion(IIfcExtrudedAreaSolid solid) => (ExtrudedAreaSolid)Solid(solid);

        /// <summary>
        /// The Core solid of an extruded or revolved area solid, plain or tapered, in file units and the coordinates of its representation;
        /// null for other items. Angles are converted to radians with the file's angle unit. Surfaces of linear extrusion and of revolution
        /// are read as uncapped sweeps (a surface of revolution turns all the way round), their axis in the coordinates of Position as
        /// IfcHopper writes them.
        /// </summary>
        /// <exception cref="NotSupportedException">A profile is not supported.</exception>
        /// <exception cref="ArgumentException">The solid is invalid, e.g. a direction in the profile plane or an axis across the profile.</exception>
        internal SweptAreaSolid Solid(IIfcRepresentationItem item)
        {
            if (item is IIfcSweptSurface sweptSurface && (item is IIfcSurfaceOfLinearExtrusion || item is IIfcSurfaceOfRevolution))
            {
                var at = sweptSurface.Position != null ? Axis(sweptSurface.Position) : Affine.Identity;
                var curve = ProfileOf(sweptSurface.SweptCurve);
                if (item is IIfcSurfaceOfLinearExtrusion linear)
                    return new ExtrudedAreaSolid(curve, at, Direction(linear.ExtrudedDirection), Double(linear.Depth), capped: false);
                var revolution = (IIfcSurfaceOfRevolution)item;
                var axis = revolution.AxisPosition ?? throw new InvalidDataException("A surface of revolution has no axis.");
                return new RevolvedAreaSolid(curve, at, Point(axis.Location), axis.Axis != null ? Direction(axis.Axis) : new[] { 0.0, 0, 1 }, 2 * Math.PI, capped: false);
            }
            if (!(item is IIfcSweptAreaSolid swept) || !(item is IIfcExtrudedAreaSolid || item is IIfcRevolvedAreaSolid)) return null;
            var position = swept.Position != null ? Axis(swept.Position) : Affine.Identity;
            var area = ProfileOf(swept.SweptArea);
            switch (item)
            {
                case IIfcExtrudedAreaSolidTapered tapered:
                    return new ExtrudedAreaSolidTapered(area, ProfileOf(tapered.EndSweptArea), position, Direction(tapered.ExtrudedDirection), Double(tapered.Depth));
                case IIfcExtrudedAreaSolid extruded:
                    return new ExtrudedAreaSolid(area, position, Direction(extruded.ExtrudedDirection), Double(extruded.Depth));
                case IIfcRevolvedAreaSolid revolved:
                    {
                        var axis = revolved.Axis ?? throw new InvalidDataException("A revolved solid has no axis.");
                        var origin = Point(axis.Location);
                        // IfcAxis1Placement.Axis defaults to Z, which IfcRevolvedAreaSolid.AxisDirectionInXY refuses.
                        var direction = axis.Axis != null ? Direction(axis.Axis) : new[] { 0.0, 0, 1 };
                        var angle = Double(revolved.Angle) * item.Model.ModelFactors.AngleToRadiansConversionFactor;
                        return revolved is IIfcRevolvedAreaSolidTapered tapered
                            ? new RevolvedAreaSolidTapered(area, ProfileOf(tapered.EndSweptArea), position, origin, direction, angle)
                            : new RevolvedAreaSolid(area, position, origin, direction, angle);
                    }
                default:
                    return null;
            }
        }

        /// <summary>
        /// Cross sections swept along the directrix: each profile lies across the tangent of the directrix in 3D, or in the vertical plane across
        /// its horizontal tangent when the positions have the axes of vertical sections (profile X to the left, Y up, tilted by cant), or as other
        /// axes turn it (<see cref="SectionAxes"/>). Consecutive profiles with the same structure are interpolated linearly.
        /// </summary>
        private LocalMesh SectionedSolid(global::Xbim.Ifc4x3.GeometricModelResource.IfcSectionedSolidHorizontal solid)
        {
            var curve = _alignments.Curve(solid.Directrix);
            // A longitudinal offset moves a cross section along the directrix; vertical offsets are perpendicular to it, as IFC 4.3 measures them.
            var positions = solid.CrossSectionPositions.Select(_alignments.Expression).Select(e => (Distance: e.Distance + e.Longitudinal, e.Lateral, e.Vertical)).ToList();
            var sections = solid.CrossSections.Select(p => ProfileOf(p).Regions()).ToList();
            var vertical = VerticalSections(solid);
            var axes = vertical == null ? SectionAxes(solid.Directrix, solid.CrossSectionPositions) : null;
            return SolidFaceting.Sectioned(curve, positions, sections, ChordTolerance / _toMetres, perpendicular: vertical != true, axes: axes);
        }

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

            // Scl2 = NVL(Scale2, Scl) and Scl3 = NVL(Scale3, Scl), computed here: xBIM 6.1.605 derives Scl2 as 1 for IFC4X3
            // IfcCartesianTransformationOperator2DnonUniform even when Scale2 is set (ProfileWriteTests). Keep this while that release is used.
            var scale = Double(op.Scl);
            var scaleY = op is IIfcCartesianTransformationOperator3DnonUniform n3 ? Optional(n3.Scale2) ?? scale
                : op is IIfcCartesianTransformationOperator2DnonUniform n2 ? Optional(n2.Scale2) ?? scale : scale;
            var scaleZ = op is IIfcCartesianTransformationOperator3DnonUniform n3z ? Optional(n3z.Scale3) ?? scale : scale;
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
