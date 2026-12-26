using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Metadata;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using Xbim.IO.Memory;
using Builder = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder;
using Ifc4x3Curve = Xbim.Ifc4x3.GeometryResource.IfcCurve;
using Ifc4x3Segment = Xbim.Ifc4x3.GeometryResource.IfcSegment;
using Frame = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder.Frame;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimInPlaceEditor
    {
        private static IEnumerable<ModelObject> LoadedDescendants(ModelObject parent) =>
            parent.ChildrenLoaded ? parent.Children.SelectMany(c => new[] { c }.Concat(LoadedDescendants(c))) : Enumerable.Empty<ModelObject>();

        /// <summary>
        /// Writes edited types read from this file onto the file's types (the first edit of each GlobalId): name, description, predefined
        /// type, own property sets and, when changed, the Body representation map, which changes every instance of the type.
        /// </summary>
        private void ApplyTypes(IEnumerable<ElementType> types)
        {
            foreach (var type in types.Where(t => t.Source is IIfcTypeProduct && t.GlobalId != null).GroupBy(t => t.GlobalId).Select(g => g.First()))
            {
                if (!(Find(type) is IIfcTypeProduct entity))
                {
                    _warnings.Add($"Type '{type.Name}' ({type.GlobalId}) was not found in the file and is not edited.");
                    continue;
                }
                if (!string.Equals(type.IfcClass, entity.ExpressType.Name, StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException($"Type '{type.Name}' changes class ({entity.ExpressType.Name} to {type.IfcClass}); this is not supported in place.");

                var source = (IIfcTypeProduct)type.Source;
                var baseline = Loader(source).LoadType(source);
                ApplyRoot(type, entity, baseline);
                if (type.PropertySetsLoaded) ApplyPropertySets(type, entity, baseline);
                if (type.ClassificationsLoaded) ApplyClassifications(type, entity, baseline);
                if (type.MaterialLoaded) ApplyMaterial(type.Material, entity, baseline.Material);
                ApplyAttributes(entity, type.Tag, baseline.Tag, type.AttributesLoaded ? type.Attributes : null, baseline.Attributes);
                if (type.GeometryLoaded && !SameBody(type.Body, Placement.World, baseline.Body, Placement.World)) ReplaceTypeGeometry(type, entity);
            }
        }

        /// <summary>
        /// Puts the type's geometry in its first Body map (keeping the map, which its instances refer to); further Body maps are deleted
        /// with the mapped items using them. A type without geometry loses its Body maps; a type without maps gets one.
        /// </summary>
        private void ReplaceTypeGeometry(ElementType type, IIfcTypeProduct entity)
        {
            var maps = XbimGeometryReader.BodyMaps(entity).ToList();
            if (maps.Count == 0)
            {
                if (type.Body.Count > 0) entity.RepresentationMaps.Add(Builder.NewRepresentationMap(type.Body));
                return;
            }

            foreach (var map in maps.Skip(type.Body.Count > 0 ? 1 : 0)) DeleteMap(map);
            if (type.Body.Count == 0) return;

            var first = maps[0];
            var axis = XbimGeometryReader.Axis(first.MappingOrigin);
            var origin = new Placement(axis.Origin.Select(v => v * _toMetres).ToArray(), axis.X, axis.Z);
            var old = first.MappedRepresentation;
            first.MappedRepresentation = Builder.NewBodyRepresentation(type.Body, origin);
            if (!old.RepresentationMap.Any()) DeleteRepresentation(old);
        }

        /// <summary>Deletes a representation map, its representation and the mapped items using it.</summary>
        private void DeleteMap(IIfcRepresentationMap map)
        {
            foreach (var item in map.MapUsage.ToList())
            {
                foreach (var style in item.StyledByItem.ToList()) DeleteStyledItem(style);
                Delete(item);
            }
            var representation = map.MappedRepresentation;
            Delete(map);
            if (!representation.RepresentationMap.Any()) DeleteRepresentation(representation);
        }

        /// <summary>
        /// Matches the element's openings with those voiding it in the file by GlobalId: matches are applied like objects (placed relative to the
        /// element), missing ones are deleted and new ones written.
        /// </summary>
        private void ApplyOpenings(Element element, IIfcElement entity, Scope scope) =>
            Diff(entity.HasOpenings.Select(r => (IIfcObjectDefinition)r.RelatedOpeningElement).Where(o => o != null), element.Openings,
                (opening, e) =>
                {
                    PlaceOnHost(opening, (IIfcProduct)e, entity, scope);
                    ApplyObject(opening, e, scope);
                },
                opening => Builder.AddOpening(element, entity, opening, scope.Frame),
                created => { });

        /// <summary>
        /// When the host moves, an opening the file places relative to something else (e.g. the storey) is placed relative to the host at its
        /// old world position, so it moves with the host like openings placed relative to it.
        /// </summary>
        private void PlaceOnHost(Opening opening, IIfcProduct entity, IIfcProduct host, Scope scope)
        {
            if (!(entity.ObjectPlacement is IIfcLocalPlacement local) || host.ObjectPlacement == null || local.PlacementRelTo == host.ObjectPlacement ||
                SamePlacement(scope.OldWorld, scope.NewWorld))
                return;
            var source = opening.Source as IIfcObjectDefinition ?? entity;
            var oldWorld = Loader(source).LoadObject(source).Placement;
            if (oldWorld == null) return;
            local.PlacementRelTo = host.ObjectPlacement;
            Release(local.RelativePlacement as IPersistEntity);
            local.RelativePlacement = Builder.NewAxis(oldWorld.RelativeTo(scope.OldWorld));
        }

        /// <summary>Matches the opening's fills with the file's by GlobalId: relationships to elements no longer filling it are deleted, new fills related.</summary>
        private void ApplyFills(Opening opening, IIfcOpeningElement entity)
        {
            var added = opening.Fills.ToList();
            foreach (var rel in entity.HasFillings.ToList())
            {
                var kept = added.FindIndex(f => f.GlobalId != null && f.GlobalId == rel.RelatedBuildingElement?.GlobalId);
                if (kept >= 0) added.RemoveAt(kept);
                else Delete(rel);
            }
            foreach (var fill in added) Builder.Fill(entity, opening, fill);
        }

        /// <summary>Relates the element to its new type (the file's type with its GlobalId, or a new one), removing it from the old one.</summary>
        private void ApplyElementType(Element element, IIfcElement entity, Element baseline)
        {
            var type = element.Type;
            if (type?.GlobalId != null && type.GlobalId == baseline.Type?.GlobalId || type == null && baseline.Type == null) return;

            foreach (var rel in entity.IsTypedBy.ToList())
            {
                RemoveRelated(rel, rel.RelatedObjects, entity, Delete);
            }
            Builder.RelateToType(entity, type);
        }

        /// <summary>
        /// Replaces the representations that differ from the file's, compared relative to the element placement (geometry moved with its
        /// element is unchanged): the Body and the Box around it when the body differs, the Axis and the FootPrint when their curves do.
        /// Unchanged geometry keeps the original items, including skipped ones; so does an instance still placing the same type in the same
        /// way, also when the type's geometry is edited. Instances of a type get mapped items. Other representations are kept.
        /// </summary>
        private void ApplyGeometry(Element element, IIfcElement entity, Element baseline)
        {
            var placement = element.Placement ?? baseline.Placement ?? Placement.World;
            var baselinePlacement = baseline.Placement ?? Placement.World;
            var sameInstance = element.TypeTransform != null && baseline.TypeTransform != null && element.Type?.GlobalId != null && element.Type.GlobalId == baseline.Type?.GlobalId &&
                SameTransform(element.TypeTransform, placement, baseline.TypeTransform, baselinePlacement);
            var bodyChanged = element.GeometryLoaded && !sameInstance && !SameBody(element.Body, placement, baseline.Body, baselinePlacement);
            var axisChanged = element.AxisLoaded && !SameCurves(element.Axis, placement, baseline.Axis, baselinePlacement);
            var footprintChanged = element.FootprintLoaded && !SameCurves(element.Footprint, placement, baseline.Footprint, baselinePlacement);
            if (!bodyChanged && !axisChanged && !footprintChanged) return;

            var product = (IIfcProduct)entity;
            var oldShape = product.Representation;
            // A shape shared with other products is left to them and this element gets its own shape, written anew,
            // since a representation belongs to one product shape.
            var ownShape = oldShape != null && !(oldShape is IIfcProductDefinitionShape shared && shared.ShapeOfProduct.Count() > 1);
            if (oldShape != null && !ownShape) bodyChanged = axisChanged = footprintChanged = true;

            var all = oldShape?.Representations.ToList() ?? new List<IIfcRepresentation>();
            var bodies = bodyChanged ? XbimGeometryReader.BodyRepresentations(entity).Cast<IIfcRepresentation>().ToList() : new List<IIfcRepresentation>();
            bool Is(IIfcRepresentation r, string identifier) => string.Equals(r.RepresentationIdentifier?.ToString(), identifier, StringComparison.OrdinalIgnoreCase);
            var replaced = all.Where(r => bodies.Contains(r) || bodyChanged && Is(r, Builder.BoxIdentifier) || axisChanged && Is(r, Builder.AxisIdentifier)
                || footprintChanged && Is(r, Builder.FootprintIdentifier)).ToList();

            // Solids and cut bodies unchanged relative to the element keep their entities, moved into the new Body; the rest is written anew.
            var oldItems = new HashSet<IIfcRepresentationItem>(bodies.SelectMany(b => b.Items));
            var reused = new HashSet<IIfcRepresentationItem>();
            IIfcRepresentationItem Reuse(BodyItem item)
            {
                if (!ownShape || item is MeshGeometry || !(item.Source is IPersistEntity source)) return null;
                var match = baseline.Body.FirstOrDefault(b => SameItem(item, placement, b, baselinePlacement));
                if (match == null || !(product.Model.Instances[source.EntityLabel] is IIfcRepresentationItem entityItem) || !oldItems.Contains(entityItem)) return null;
                return reused.Add(entityItem) ? entityItem : null;
            }
            var added = new List<IIfcRepresentation>();
            if (bodyChanged)
            {
                added.Add(Builder.NewInstanceBody(element, placement) ?? (element.Body.Count > 0 ? Builder.NewBodyRepresentation(element.Body, placement, Reuse) : null));
                added.Add(Builder.NewBoxRepresentation(element.Body, placement));
            }
            if (axisChanged) added.Add(Builder.NewAxisRepresentation(element.Axis, placement));
            if (footprintChanged) added.Add(Builder.NewFootprintRepresentation(element.Footprint, placement, element.Name));

            var kept = new List<IIfcRepresentation>();
            if (ownShape)
            {
                kept.AddRange(all.Where(r => !replaced.Contains(r)));
                foreach (var representation in replaced) DeleteRepresentation(representation, reused);
                Delete(oldShape);
            }
            kept.AddRange(added.Where(r => r != null));
            product.Representation = kept.Count == 0 ? null : Builder.NewShape(kept);
        }

        /// <summary>True when two lists of curves are the same relative to their placements, segment by segment.</summary>
        private static bool SameCurves(List<CompositeCurve> curves, Placement placement, List<CompositeCurve> baseline, Placement baselinePlacement)
        {
            if (curves.Count != baseline.Count) return false;
            for (int i = 0; i < curves.Count; i++)
            {
                var a = curves[i].Segments;
                var b = baseline[i].Segments;
                if (a.Count != b.Count) return false;
                for (int j = 0; j < a.Count; j++)
                    if (a[j].GetType() != b[j].GetType() || !SameVertices(a[j].Points(), placement, b[j].Points(), baselinePlacement)) return false;
            }
            return true;
        }

        /// <summary>True when two type transforms are the same relative to their element placements.</summary>
        private static bool SameTransform(Affine a, Placement placement, Affine b, Placement baselinePlacement)
        {
            double[] Local(Affine t, Placement p, double[] axis) => p.PointToLocal(t.Origin.Zip(axis, (o, v) => o + v).ToArray());
            return Close(placement.PointToLocal(a.Origin), baselinePlacement.PointToLocal(b.Origin), LengthTolerance) &&
                new[] { (a.X, b.X), (a.Y, b.Y), (a.Z, b.Z) }.All(axes => Close(Local(a, placement, axes.Item1), Local(b, baselinePlacement, axes.Item2), LengthTolerance));
        }

        /// <summary>
        /// Deletes a representation with its items, their styled items, the point lists and faces of face sets and the corners of bounding boxes.
        /// The styles, the curves and segments of IFC4X3 files, and the geometry below the other items (Brep topology, profiles, positions,
        /// directrices, boolean operands) are released: deleted at the end of the edit if nothing else uses them.
        /// </summary>
        /// <param name="representation">The representation to delete.</param>
        /// <param name="keep">Items that live on in another representation (reused solids); they and their styles stay.</param>
        private void DeleteRepresentation(IIfcRepresentation representation, ICollection<IIfcRepresentationItem> keep = null)
        {
            foreach (var item in representation.Items.ToList())
            {
                if (keep != null && keep.Contains(item))
                {
                    representation.Items.Remove(item);
                    continue;
                }
                foreach (var style in item.StyledByItem.ToList()) DeleteStyledItem(style);
                if (item is Ifc4x3Curve || item is Ifc4x3Segment)
                {
                    Release(item);
                    continue;
                }
                if (item is IIfcTessellatedFaceSet faceSet) Delete(faceSet.Coordinates);
                if (item is IIfcBoundingBox box) Delete(box.Corner);
                if (item is IIfcPolygonalFaceSet polygonal) foreach (var face in polygonal.Faces.ToList()) Delete(face);
                foreach (var part in Parts(item)) Release(part);
                Delete(item);
            }
            Delete(representation);
        }

        /// <summary>Deletes a styled item, releasing its styles.</summary>
        private void DeleteStyledItem(IIfcStyledItem styled)
        {
            foreach (var style in styled.Styles.OfType<IPersistEntity>()) Release(style);
            Delete(styled);
        }

        /// <summary>
        /// True when two bodies are the same relative to their placements, item by item (<see cref="SameItem"/>).
        /// </summary>
        private static bool SameBody(List<BodyItem> body, Placement placement, List<BodyItem> baseline, Placement baselinePlacement)
        {
            if (body.Count != baseline.Count) return false;
            for (int i = 0; i < body.Count; i++)
            {
                if (!SameItem(body[i], placement, baseline[i], baselinePlacement)) return false;
            }
            return true;
        }

        /// <summary>
        /// True when an item is the same as a baseline item relative to their placements: meshes vertex by vertex; solids and cut bodies when
        /// read from the same file entity, with the same colour and not moved relative to the placement. Items are immutable and copies keep
        /// their source only when moved, scaled or recoloured, so the same source means the same values; an item made in Grasshopper has no
        /// source and always counts as changed.
        /// </summary>
        private static bool SameItem(BodyItem item, Placement placement, BodyItem baseline, Placement baselinePlacement)
        {
            if (item is MeshGeometry m) return baseline is MeshGeometry n && SameMesh(m, placement, n, baselinePlacement);
            if (!(item.Source is IPersistEntity a) || !(baseline.Source is IPersistEntity b) || a.EntityLabel != b.EntityLabel || !Equals(item.Colour, baseline.Colour))
                return false;
            return Unmoved(item, placement, baseline, baselinePlacement);
        }

        /// <summary>Whether an item copied from a baseline item has not moved relative to the placements (operands of cut bodies have no source).</summary>
        private static bool Unmoved(BodyItem item, Placement placement, BodyItem baseline, Placement baselinePlacement)
        {
            switch (item)
            {
                case SweptAreaSolid solid: return baseline is SweptAreaSolid b && SamePosition(solid, placement, b, baselinePlacement);
                case SweptDiskSolid disk: return baseline is SweptDiskSolid d && SameVertices(disk.Path.Points(), placement, d.Path.Points(), baselinePlacement);
                // In world coordinates on the alignment, written as such only for an element placed where the alignment is: unmoved with the placement.
                case AlignmentSolid along:
                    return baseline is AlignmentSolid a && along.Capped == a.Capped && along.FollowsCant == a.FollowsCant && along.VerticalSections == a.VerticalSections && along.AlignmentId == a.AlignmentId
                        && SameVertices(new[] { placement.Origin, placement.XAxis, placement.ZAxis }, Placement.World, new[] { baselinePlacement.Origin, baselinePlacement.XAxis, baselinePlacement.ZAxis }, Placement.World);
                case CutBody cut: return baseline is CutBody c && Unmoved(cut.Body, placement, c.Body, baselinePlacement);
                case CsgPrimitive primitive: return baseline is CsgPrimitive p && SameAffine(primitive.Position, placement, p.Position, baselinePlacement);
                case BooleanResult boolean:
                    return baseline is BooleanResult r && Unmoved(boolean.First, placement, r.First, baselinePlacement) && Unmoved(boolean.Second, placement, r.Second, baselinePlacement);
                case ClippedSolid clipped:
                    return baseline is ClippedSolid c2 && c2.HalfSpaces.Count == clipped.HalfSpaces.Count && Unmoved(clipped.Body, placement, c2.Body, baselinePlacement)
                        && clipped.HalfSpaces.Zip(c2.HalfSpaces, (h, k) => SameAffine(h.Plane, placement, k.Plane, baselinePlacement)).All(same => same);
                case BrepGeometry brep: return baseline is BrepGeometry other && SameVertices(brep.Vertices, placement, other.Vertices, baselinePlacement);
                case MeshGeometry mesh: return baseline is MeshGeometry n && SameMesh(mesh.WithColour(n.Colour), placement, n, baselinePlacement);
                default: return false;
            }
        }

        private static bool SamePosition(SweptAreaSolid solid, Placement placement, SweptAreaSolid baseline, Placement baselinePlacement) =>
            SameAffine(solid.Position, placement, baseline.Position, baselinePlacement);

        private static bool SameAffine(Affine p, Placement placement, Affine q, Placement baselinePlacement)
        {
            double[] Local(Placement frame, double[] origin, double[] axis) => frame.PointToLocal(origin.Zip(axis, (o, v) => o + v).ToArray());
            return Close(placement.PointToLocal(p.Origin), baselinePlacement.PointToLocal(q.Origin), LengthTolerance) &&
                new[] { (p.X, q.X), (p.Z, q.Z) }.All(axes => Close(Local(placement, p.Origin, axes.Item1), Local(baselinePlacement, q.Origin, axes.Item2), LengthTolerance));
        }

        private static bool SameVertices(IReadOnlyList<double[]> a, Placement placement, IReadOnlyList<double[]> b, Placement baselinePlacement) =>
            a.Count == b.Count && a.Zip(b, (p, q) => Close(placement.PointToLocal(p), baselinePlacement.PointToLocal(q), LengthTolerance)).All(same => same);

        private static bool SameMesh(MeshGeometry a, Placement placement, MeshGeometry b, Placement baselinePlacement)
        {
            if (a.IsClosed != b.IsClosed || !Equals(a.Colour, b.Colour) || a.Vertices.Count != b.Vertices.Count || a.Faces.Count != b.Faces.Count) return false;
            if (!a.Faces.Zip(b.Faces, (f, g) => f.SequenceEqual(g)).All(same => same)) return false;
            for (int v = 0; v < a.Vertices.Count; v++)
                if (!Close(placement.PointToLocal(a.Vertices[v]), baselinePlacement.PointToLocal(b.Vertices[v]), LengthTolerance)) return false;
            return true;
        }
    }
}
