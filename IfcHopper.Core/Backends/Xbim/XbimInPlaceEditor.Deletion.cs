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
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Builder = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder;
using Frame = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder.Frame;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimInPlaceEditor
    {
        /// <summary>Styles, axis placements and alignment curves whose user this edit deleted or replaced; deleted at the end of the edit if nothing else uses them.</summary>
        /// <remarks>Keyed by entity label: all are entities of this file, and xBIM's entity equality can throw for some entities.</remarks>
        private readonly Dictionary<int, IPersistEntity> _released = new Dictionary<int, IPersistEntity>();

        /// <summary>Notes an entity a deleted or replaced entity referred to, to delete it at the end of the edit if nothing refers to it any more.</summary>
        private void Release(IPersistEntity entity)
        {
            if (entity != null) _released[entity.EntityLabel] = entity;
        }

        /// <summary>
        /// Deletes the released entities nothing refers to any more, then in turn the parts of them (shadings, colours, points, directions)
        /// nothing else uses. Done once at the end, as later edits may reuse an entity (e.g. a style for a colour). Shared ones stay: a style
        /// or axis placement may be used elsewhere, especially in files written by other tools.
        /// </summary>
        /// <remarks>
        /// Deleted in rounds, the entities that refer to others first: xBIM 6.1.605 clears the references to each deleted entity by reading
        /// every attribute that could hold it, including derived ones such as EdgeStart of an IfcOrientedEdge, which throws once the edge it
        /// derives from has been cleared. So oriented edges go before their edge curves, and edge curves before their vertices.
        /// </remarks>
        private void DeleteReleased()
        {
            var candidates = new Dictionary<int, IPersistEntity>();
            // The candidates that refer to each candidate, as parts.
            var holders = new Dictionary<int, HashSet<int>>();
            var pending = new Stack<(IPersistEntity Entity, int Holder)>(_released.Values.Select(e => (e, -1)));
            _released.Clear();
            while (pending.Count > 0)
            {
                var (entity, holder) = pending.Pop();
                if (holder >= 0)
                {
                    if (!holders.TryGetValue(entity.EntityLabel, out var of)) holders[entity.EntityLabel] = of = new HashSet<int>();
                    of.Add(holder);
                }
                // Entities deleted meanwhile (e.g. with their item) are no longer in the file.
                if (candidates.ContainsKey(entity.EntityLabel) || !ReferenceEquals(_ifc.Instances[entity.EntityLabel], entity)) continue;
                candidates.Add(entity.EntityLabel, entity);
                foreach (var part in Parts(entity)) pending.Push((part, entity.EntityLabel));
            }
            if (candidates.Count == 0) return;
            var unused = new HashSet<int>(candidates.Keys.Except(Referenced(candidates)));
            while (unused.Count > 0)
            {
                var round = unused.Where(label => !holders.TryGetValue(label, out var of) || !of.Overlaps(unused)).ToList();
                // A cycle of parts cannot happen in valid IFC; delete what is left together rather than loop.
                if (round.Count == 0) round = unused.ToList();
                lock (DeleteLock) _ifc.Delete(round.Select(label => candidates[label]).ToArray(), noTransaction: false);
                unused.ExceptWith(round);
            }
        }

        /// <summary>
        /// The parts of a released entity that may be released in turn: styles, geometry (points, directions, placements, curves, surfaces,
        /// solids and other geometric items), topology (vertices, edges, loops, faces, shells) and profiles. Released parts are deleted only
        /// when nothing else refers to them, so shared profiles and the curves of alignments stay.
        /// </summary>
        private static IEnumerable<IPersistEntity> Parts(IPersistEntity entity)
        {
            foreach (var attribute in Explicit(entity.ExpressType))
            {
                var value = attribute.PropertyInfo.GetValue(entity);
                var values = value is System.Collections.IEnumerable list && !(value is string) ? list.Cast<object>() : new[] { value };
                foreach (var part in values.OfType<IPersistEntity>())
                    if (part is IIfcPresentationStyle || part is IIfcPresentationStyleAssignment || part is IIfcSurfaceStyleShading ||
                        part is IIfcColourRgb || part is IIfcAxis2Placement || part is IIfcCartesianPoint || part is IIfcDirection ||
                        part is IfcAxis2PlacementLinear || part is IfcPointByDistanceExpression || part is IfcSegment || part is IfcVector ||
                        part is IIfcTopologicalRepresentationItem || part is IIfcProfileDef ||
                        // Objects placed along an alignment do not own its curve.
                        (part is IIfcGeometricRepresentationItem || part is IfcCurve) && !(part is IfcCurve && entity is IfcPointByDistanceExpression))
                        yield return part;
            }
        }

        /// <summary>
        /// The labels of the <paramref name="candidates"/> (by label) that other entities of the file refer to, directly or through candidates
        /// that are in use themselves. One pass over the file that reads only the attributes able to hold one of them.
        /// </summary>
        private HashSet<int> Referenced(Dictionary<int, IPersistEntity> candidates)
        {
            var kinds = candidates.Values.Select(c => c.GetType()).Distinct().ToList();
            var attributes = new Dictionary<ExpressType, List<ExpressMetaProperty>>();
            var used = new HashSet<int>();
            var byCandidate = new Dictionary<int, HashSet<int>>();
            void Visit(object value, HashSet<int> found)
            {
                if (value is IPersistEntity entity) { if (candidates.ContainsKey(entity.EntityLabel)) found.Add(entity.EntityLabel); }
                else if (value is System.Collections.IEnumerable list && !(value is string)) foreach (var item in list) Visit(item, found);
            }
            foreach (var entity in _ifc.Instances)
            {
                if (!attributes.TryGetValue(entity.ExpressType, out var holding))
                    attributes[entity.ExpressType] = holding = ReferenceAttributes(entity.ExpressType, kinds);
                if (holding.Count == 0) continue;
                var found = used;
                if (candidates.ContainsKey(entity.EntityLabel)) byCandidate[entity.EntityLabel] = found = new HashSet<int>();
                foreach (var attribute in holding) Visit(attribute.PropertyInfo.GetValue(entity), found);
            }
            var pending = new Stack<int>(used);
            while (pending.Count > 0)
                if (byCandidate.TryGetValue(pending.Pop(), out var references))
                    foreach (var label in references)
                        if (used.Add(label)) pending.Push(label);
            return used;
        }

        private static List<ExpressMetaProperty> ReferenceAttributes(ExpressType entity, IReadOnlyList<Type> kinds)
        {
            bool CanHold(Type type)
            {
                // Lists (including nested lists) are generic enumerables of their member type.
                while (type.IsGenericType && type.GetGenericArguments().Length == 1 && typeof(System.Collections.IEnumerable).IsAssignableFrom(type))
                    type = type.GetGenericArguments()[0];
                return kinds.Any(type.IsAssignableFrom);
            }
            return Explicit(entity).Where(p => CanHold(p.PropertyInfo.PropertyType)).ToList();
        }

        /// <summary>
        /// The attributes an entity stores. Attributes a subtype derives instead (`*` in EXPRESS, e.g. EdgeStart of an IfcOrientedEdge) hold
        /// nothing, and xBIM throws when they are read.
        /// </summary>
        private static IEnumerable<ExpressMetaProperty> Explicit(ExpressType entity) => entity.Properties.Values.Where(p => p.EntityAttribute.State != EntityAttributeState.DerivedOverride);

        /// <summary>
        /// Deletes objects with their subtrees (aggregated, nested and contained objects and openings) and what only they used: placements,
        /// shape representations, and property and quantity sets no other object or type uses. Shared data stays: types, materials,
        /// classifications, representation maps, and sets, shapes and placements other objects use. Relationships that referred to a deleted
        /// object lose it; those it leaves invalid (a mandatory end missing, or fewer related objects than the schema requires) are deleted, as
        /// are the space boundaries of deleted elements. Relationships this deletion did not touch are left alone, even when already empty.
        /// Elements that filled a deleted opening but are not deleted themselves are kept, with a warning.
        /// </summary>
        /// <remarks>
        /// Styles, the axis placements of deleted placements and the geometry below deleted representation items (e.g. Brep topology and the
        /// profiles and positions of swept solids) are released (see <see cref="DeleteReleased"/>), as when geometry is replaced. Curves in
        /// IFC4X3 files are released as well, since placements, solids and other alignments can refer to the curve of an alignment.
        /// </remarks>
        /// <param name="rewritten">
        /// True for parts of an alignment that are written anew: gives no remark, and makes their GlobalIds and those of their relationships available.
        /// </param>
        private void DeleteSubtrees(IReadOnlyCollection<IIfcObjectDefinition> roots, bool rewritten = false)
        {
            if (roots.Count == 0) return;
            var doomed = new HashSet<IIfcObjectDefinition>();
            var alignments = new List<IfcAlignment>();
            foreach (var root in roots)
            {
                if (root is IfcAlignment) CollectAlignment(root, doomed);
                else Collect(root, doomed, alignments);
            }

            // Found before deleting, while the relationships still refer to the doomed objects.
            var kinds = doomed.Select(entity => entity.GetType()).Distinct().ToList();
            var attributesByType = new Dictionary<ExpressType, List<ExpressMetaProperty>>();
            var touched = new List<(IIfcRelationship rel, List<ExpressMetaProperty> attributes)>();
            foreach (var relation in _ifc.Instances.OfType<IIfcRelationship>())
            {
                if (!attributesByType.TryGetValue(relation.ExpressType, out var references))
                    attributesByType[relation.ExpressType] = references = ReferenceAttributes(relation.ExpressType, kinds);
                var matching = AttributesReferring(relation, references, doomed);
                if (matching.Count > 0) touched.Add((relation, matching));
            }
            var boundaries = touched.Select(t => t.rel).OfType<IIfcRelSpaceBoundary>().Where(b => b.RelatedBuildingElement != null && doomed.Contains(b.RelatedBuildingElement)).ToList();
            var keptFills = touched.Select(t => t.rel).OfType<IIfcRelFillsElement>()
                .Where(f => doomed.Contains(f.RelatingOpeningElement) && f.RelatedBuildingElement != null && !doomed.Contains(f.RelatedBuildingElement))
                .Select(f => f.RelatedBuildingElement).Distinct().ToList();
            var sets = touched.Select(t => t.rel).OfType<IIfcRelDefinesByProperties>().SelectMany(r => XbimPropertySets.Definitions(r.RelatingPropertyDefinition)).Distinct().ToList();

            var placements = doomed.OfType<IIfcProduct>().Select(p => p.ObjectPlacement).Where(p => p != null).Distinct().ToList();
            var shapes = doomed.OfType<IIfcProduct>().Select(p => p.Representation).OfType<IIfcProductDefinitionShape>().Distinct().ToList();
            var summary = doomed.GroupBy(o => o.ExpressType.Name).OrderBy(g => g.Key).Select(g => $"{g.Count()} {g.Key}").ToList();

            foreach (var shape in shapes.Where(s => s.ShapeOfProduct.All(p => doomed.Contains(p))))
            {
                foreach (var representation in shape.Representations.ToList())
                    if (!(representation is IIfcShapeRepresentation shaped && shaped.RepresentationMap.Any())) DeleteRepresentation(representation);
                Delete(shape);
            }
            var deletedPlacements = placements.Where(p => p.PlacesObject.All(doomed.Contains) &&
                p.ReferencedByPlacements.All(l => l.PlacesObject.Any() && l.PlacesObject.All(doomed.Contains))).ToList();
            foreach (var placement in deletedPlacements)
            {
                if (placement is IIfcLocalPlacement local) Release(local.RelativePlacement as IPersistEntity);
                if (!(placement is IfcLinearPlacement linear)) continue;
                Release(linear.RelativePlacement);
                Release(linear.CartesianPosition);
            }

            foreach (var segment in doomed.OfType<IfcAlignmentSegment>()) Release(segment.DesignParameters);

            foreach (var entity in doomed) Forget(entity);
            // xBIM can remove references to all products and placements in a single transaction-aware pass.
            lock (DeleteLock)
                _ifc.Delete(doomed.Cast<IPersistEntity>().Concat(deletedPlacements).ToArray(), noTransaction: false);

            foreach (var boundary in boundaries) Delete(boundary);
            foreach (var (rel, attributes) in touched.Where(t => !boundaries.Contains(t.rel)))
            {
                if (rel is IIfcRelAssociatesMaterial material && !material.RelatedObjects.Any()) DeleteMaterialRelation(material);
                else if (IsBroken(rel, attributes))
                {
                    if (rewritten) Forget(rel);
                    Delete(rel);
                }
            }
            foreach (var set in sets.Where(s => !s.DefinesOccurrence.Any() && !s.DefinesType.Any()))
            {
                var items = Items(set).ToList();
                Delete(set);
                _detachedSetItems.UnionWith(items);
            }

            // Alignments stored in a deleted spatial object are read as children of the project, so they stay, now where IFC 4.3 wants them.
            alignments.RemoveAll(a => !XbimModelLoader.IsMisplaced(a));
            if (alignments.Count > 0)
            {
                AttachAggregated(_ifc.Instances.FirstOrDefault<IIfcProject>(), alignments.Cast<IIfcObjectDefinition>().ToList());
                _remarks.Add($"{alignments.Count} alignment(s) stored in deleted spatial objects are kept, now directly under the project.");
            }

            if (!rewritten) _remarks.Add($"Deleted {string.Join(", ", summary)}, with what only they used.");
            if (keptFills.Count > 0)
                _warnings.Add($"{keptFills.Count} element(s) filled openings of deleted elements and are kept, now filling no opening: " +
                    string.Join(", ", keptFills.Take(5).Select(e => $"{e.ExpressType.Name} '{e.Name}'")) + (keptFills.Count > 5 ? ", …" : "") +
                    ". Delete them from their spatial object too if they should go.");

            void Forget(IIfcRoot entity)
            {
                _byGlobalId.Remove(entity.GlobalId);
                if (rewritten) Builder.Free(entity.GlobalId);
            }
        }

        /// <summary>The explicit attributes of <paramref name="rel"/> holding one of <paramref name="doomed"/>, directly or in a list.</summary>
        private static List<ExpressMetaProperty> AttributesReferring(IPersistEntity rel, IEnumerable<ExpressMetaProperty> references,
            HashSet<IIfcObjectDefinition> doomed)
        {
            var found = new List<ExpressMetaProperty>();
            foreach (var attribute in references)
            {
                switch (attribute.PropertyInfo.GetValue(rel))
                {
                    case IIfcObjectDefinition single when doomed.Contains(single):
                        found.Add(attribute);
                        break;
                    case System.Collections.IEnumerable list when !(list is string) && list.OfType<IIfcObjectDefinition>().Any(doomed.Contains):
                        found.Add(attribute);
                        break;
                }
            }
            return found;
        }

        /// <summary>
        /// True when one of <paramref name="attributes"/> (those that referred to deleted objects) is now invalid for the file's schema: a
        /// mandatory reference that is missing, or a list shorter than its minimum. Other attributes are not checked, so data already invalid
        /// in the file does not make IfcHopper delete it.
        /// </summary>
        private static bool IsBroken(IPersistEntity rel, List<ExpressMetaProperty> attributes)
        {
            foreach (var attribute in attributes)
            {
                var value = attribute.PropertyInfo.GetValue(rel);
                if (value is System.Collections.IEnumerable list && !(list is string))
                {
                    if (attribute.EntityAttribute.State != EntityAttributeState.Mandatory) continue;
                    // Without cardinality metadata a mandatory list is taken to need one member, like the relationships' SET [1:?].
                    var minimum = attribute.EntityAttribute.MinCardinality is int[] min && min.Length > 0 ? min[0] : 1;
                    if (list.Cast<object>().Count() < minimum) return true;
                }
                else if (value == null && attribute.EntityAttribute.State == EntityAttributeState.Mandatory) return true;
            }
            return false;
        }

        /// <summary>xBIM's delete uses a static cache of referencing types that is not thread-safe, so deletes are serialised.</summary>
        private static readonly object DeleteLock = new object();

        private void Delete(IPersistEntity entity)
        {
            lock (DeleteLock) _ifc.Delete(entity);
        }

        /// <summary>An alignment to delete, with its layouts, referents and child alignments. Elements nested in them are not part of it.</summary>
        private static void CollectAlignment(IIfcObjectDefinition entity, HashSet<IIfcObjectDefinition> doomed)
        {
            if (entity is IIfcElement || !doomed.Add(entity)) return;
            foreach (var child in XbimModelLoader.Children(entity).Concat(entity.IsNestedBy.SelectMany(r => r.RelatedObjects)).ToList()) CollectAlignment(child, doomed);
        }

        /// <summary>
        /// The object and its subtree: aggregated and nested objects (e.g. ports), contained elements and openings. Alignments in it are not
        /// part of it (<see cref="XbimModelLoader.MisplacedAlignments"/>) and go to <paramref name="alignments"/>.
        /// </summary>
        private static void Collect(IIfcObjectDefinition entity, HashSet<IIfcObjectDefinition> doomed, List<IfcAlignment> alignments)
        {
            if (entity is IfcAlignment alignment)
            {
                alignments.Add(alignment);
                return;
            }
            if (!doomed.Add(entity)) return;
            foreach (var child in XbimModelLoader.Children(entity)) Collect(child, doomed, alignments);
            foreach (var nested in entity.IsNestedBy.SelectMany(r => r.RelatedObjects).ToList()) Collect(nested, doomed, alignments);
            if (entity is IIfcElement host)
                foreach (var opening in host.HasOpenings.Select(r => r.RelatedOpeningElement).Where(o => o != null).ToList()) Collect(opening, doomed, alignments);
            if (entity is IIfcSpatialElement spatial)
                foreach (var element in spatial.ContainsElements.SelectMany(r => r.RelatedElements)) Collect(element, doomed, alignments);
        }
    }
}
