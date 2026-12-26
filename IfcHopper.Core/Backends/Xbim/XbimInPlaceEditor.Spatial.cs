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
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.IO.Memory;
using Builder = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder;
using Frame = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder.Frame;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimInPlaceEditor
    {
        /// <summary>Applies an object onto its entity in the file, then its children.</summary>
        private void ApplyObject(ModelObject obj, IIfcObjectDefinition entity, Scope parent)
        {
            var ifcClass = SpatialRules.IfcClassOf(obj);
            if (!string.Equals(ifcClass, entity.ExpressType.Name, StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"'{obj.Name}' changes class ({entity.ExpressType.Name} to {ifcClass}); this is not supported in place.");
            var source = obj.Source as IIfcObjectDefinition ?? entity;
            var baseline = Loader(source).LoadObject(source);
            ApplyRoot(obj, entity, baseline);
            if (obj.PropertySetsLoaded) ApplyPropertySets(obj, entity, baseline);
            if (obj.ClassificationsLoaded) ApplyClassifications(obj, entity, baseline);

            var product = (IIfcProduct)entity;
            Scope scope;
            switch (obj)
            {
                case Alignment _:
                    // A new alignment that replaces one of the file is in world coordinates unless it has a placement.
                    var target = obj.Source == null && obj.Placement == null && Moved(Placement.World, baseline.Placement) ? Placement.World : null;
                    var parts = PartPlacements((IfcAlignment)entity);
                    scope = ApplyPlacement(obj, product, baseline, parent, target);
                    if (SamePlacement(scope.OldWorld, scope.NewWorld)) break;
                    _alignmentsEdited = true;
                    MoveParts((IfcAlignment)entity, parts, scope);
                    break;
                case Storey storey:
                    scope = ApplyStorey(storey, (IIfcBuildingStorey)entity, (Storey)baseline, parent);
                    break;
                case FacilityPart part:
                    if (part.Usage != ((FacilityPart)baseline).Usage) Builder.SetEnum(entity, "UsageType", part.Usage.ToString());
                    scope = ApplyPlacement(obj, product, baseline, parent, null);
                    break;
                default:
                    scope = ApplyPlacement(obj, product, baseline, parent, null);
                    break;
            }
            if (obj is Element element)
            {
                ApplyElementType(element, (IIfcElement)entity, (Element)baseline);
                if (element.MaterialLoaded) ApplyMaterial(element.OwnMaterial, entity, ((Element)baseline).OwnMaterial);
                ApplyAttributes(entity, element.Tag, ((Element)baseline).Tag, element.AttributesLoaded ? element.Attributes : null, ((Element)baseline).Attributes);
                if (element.GeometryLoaded || element.AxisLoaded || element.FootprintLoaded) ApplyGeometry(element, (IIfcElement)entity, (Element)baseline);
                if (element.OpeningsLoaded) ApplyOpenings(element, (IIfcElement)entity, scope);
                if (element is Opening opening && opening.FillsLoaded && entity is IIfcOpeningElement ifcOpening) ApplyFills(opening, ifcOpening);
            }
            if (obj is Alignment alignment) ApplyAlignment(alignment, (IfcAlignment)entity, (Alignment)baseline);
            // Alignments of the project are applied before the spatial tree, so new ones are found here.
            if (obj is IReferencesAlignments referencing && referencing.ReferencedAlignmentsLoaded && entity is IIfcSpatialElement spatial)
                Builder.SetAlignmentReferences(spatial, referencing, Delete);
            ApplyChildren(obj, entity, scope);
        }

        /// <summary>
        /// Matches loaded children with the entity's mapped children by GlobalId: matches are applied, missing ones deleted and new ones
        /// created (spatial objects and element parts aggregated, elements in spatial objects contained). Unmapped children are kept.
        /// </summary>
        private void ApplyChildren(ModelObject obj, IIfcObjectDefinition entity, Scope scope)
        {
            if (!obj.ChildrenLoaded) return;
            Diff(XbimModelLoader.MappedChildren(entity), obj.Children,
                (child, e) => ApplyObject(child, e, scope),
                child => Builder.AddChild(obj, child, scope.Frame),
                created =>
                {
                    if (entity is IIfcSpatialElement spatial)
                    {
                        AttachAggregated(entity, created.Where(c => !(c is IIfcElement)).ToList());
                        AttachContained(spatial, created.OfType<IIfcElement>().ToList());
                    }
                    else AttachAggregated(entity, created);
                });
        }

        /// <summary>A new elevation moves the storey by the difference, unless it is also given an explicit placement.</summary>
        private Scope ApplyStorey(Storey storey, IIfcBuildingStorey entity, Storey baseline, Scope parent)
        {
            Placement target = null;
            var delta = storey.Elevation - baseline.Elevation;
            if (Math.Abs(delta) > LengthTolerance)
            {
                entity.Elevation = storey.Elevation / _toMetres;
                var current = Moved(storey.Placement, baseline.Placement) ? storey.Placement : Unmoved(baseline, parent);
                target = new Placement(new[] { current.Origin[0], current.Origin[1], current.Origin[2] + delta }, current.XAxis, current.ZAxis);
            }
            return ApplyPlacement(storey, entity, baseline, parent, target);
        }

        /// <summary>
        /// Matches the wanted objects with the file's children by GlobalId: matches are edited, missing children are deleted
        /// with their subtree and new objects are created and attached.
        /// </summary>
        private void Diff<T, TCreated>(IEnumerable<IIfcObjectDefinition> current, List<T> wanted,
            Action<T, IIfcObjectDefinition> applyExisting, Func<T, TCreated> create, Action<List<TCreated>> attach) where T : ModelObject
        {
            var existing = current.Distinct().ToDictionary(e => (string)e.GlobalId, StringComparer.Ordinal);
            var created = new List<TCreated>();
            foreach (var item in Builder.AlignmentsFirst(wanted))
            {
                if (item.GlobalId != null && existing.TryGetValue(item.GlobalId, out var entity))
                {
                    existing.Remove(item.GlobalId);
                    applyExisting(item, entity);
                }
                else if (item.GlobalId != null && _byGlobalId.ContainsKey(item.GlobalId))
                    throw new NotSupportedException($"'{item.Name}' ({item.GlobalId}) is used twice or moved to another parent; moving objects in place is not supported yet.");
                else
                {
                    var added = create(item);
                    if (added != null) created.Add(added);
                }
            }
            _deletionRoots.AddRange(existing.Values);
            if (created.Count > 0) attach(created);
        }

        private void AttachAggregated(IIfcObjectDefinition parent, List<IIfcObjectDefinition> children)
        {
            if (children.Count == 0) return;
            var rel = parent.IsDecomposedBy.FirstOrDefault();
            if (rel != null) foreach (var child in children) rel.RelatedObjects.Add(child);
            else Builder.Aggregate(parent, children);
        }

        private void AttachContained(IIfcSpatialElement structure, List<IIfcElement> elements)
        {
            if (elements.Count == 0) return;
            var rel = structure.ContainsElements.FirstOrDefault();
            if (rel != null) foreach (var element in elements) rel.RelatedElements.Add(element);
            else Builder.Contain(structure, elements);
        }

        private void ApplyRoot(ModelObject obj, IIfcRoot entity, ModelObject baseline)
        {
            if (obj.Name != baseline.Name) entity.Name = obj.Name == null ? (IfcLabel?)null : new IfcLabel(obj.Name);
            if (obj.Description != baseline.Description) entity.Description = obj.Description == null ? (IfcText?)null : new IfcText(obj.Description);

            if (obj is TypedModelObject typed && baseline is TypedModelObject typedBaseline &&
                (typed.PredefinedType != typedBaseline.PredefinedType || typed.ObjectType != typedBaseline.ObjectType))
            {
                // Clear the old values, then write the new ones exactly as a new file would (#49): a value the file schema
                // lacks becomes USERDEFINED with the value as ObjectType/ElementType, with a warning, and entities without a
                // PredefinedType in this schema (e.g. IFC2X3 walls) keep their type in ObjectType, where it is read from.
                switch (entity)
                {
                    case IIfcObject ifcObject:
                        Builder.SetEnum(entity, "PredefinedType", null);
                        ifcObject.ObjectType = null;
                        Builder.SetPredefinedType(ifcObject, typed, entity.ExpressType.Name);
                        break;
                    case IIfcTypeProduct typeProduct:
                        if (entity is IIfcElementType elementType) elementType.ElementType = null;
                        Builder.SetTypePredefinedType(typeProduct, typed, entity.ExpressType.Name);
                        break;
                }
            }
        }

        /// <summary>
        /// Writes an explicitly changed placement (or <paramref name="target"/>) relative to the parent, and returns the scope for children.
        /// Unchanged placements keep their position relative to the parent, so they move with it.
        /// </summary>
        private Scope ApplyPlacement(ModelObject obj, IIfcProduct entity, ModelObject baseline, Scope parent, Placement target)
        {
            target = target ?? (Moved(obj.Placement, baseline.Placement) ? obj.Placement : null);
            if (target == null)
            {
                // An object on an alignment moves with the alignment, not with its parent.
                var world = entity.ObjectPlacement is IfcLinearPlacement unmoved && baseline.Placement != null && (_alignmentsEdited || !SamePlacement(parent.OldWorld, parent.NewWorld))
                    ? Builder.WorldOf(unmoved) : Unmoved(baseline, parent);
                return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, world, parent);
            }

            var linear = entity.ObjectPlacement as IfcLinearPlacement;
            if (linear != null && baseline.Placement != null && target.Linear?.Matches(baseline.Placement.Linear) == true && Follows(linear, target, out var followed))
                return ChildScope(obj, entity, baseline.Placement, followed, parent, target);
            // Moved together with a parent that follows an edited alignment, e.g. by Move Model: it keeps its place in the parent.
            if (target.Linear == null && baseline.Placement != null && !SamePlacement(parent.Wanted, parent.NewWorld))
            {
                var relative = baseline.Placement.RelativeTo(parent.OldWorld);
                if (SamePlacement(target.RelativeTo(parent.Wanted), relative)) target = parent.NewWorld.Compose(relative);
            }
            if (obj is Alignment)
            {
                if (entity.ObjectPlacement == null)
                {
                    entity.ObjectPlacement = Builder.NewPlacement(parent.Frame, target);
                    return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, target, parent);
                }
                // A child alignment usually moved with its parent already.
                if (SamePlacement(Builder.WorldOf(entity.ObjectPlacement), target)) return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, target, parent);
            }
            if (!(entity.ObjectPlacement is IIfcLocalPlacement) && (linear == null || baseline.Placement == null))
                throw new NotSupportedException($"'{obj.Name}' has no local placement or readable linear placement and cannot be moved in place.");
            if (linear != null || target.Linear != null)
            {
                ReplacePlacement((IfcProduct)entity, (IfcObjectPlacement)Builder.NewPlacement(parent.Frame, target));
                if (linear != null && !(entity.ObjectPlacement is IfcLinearPlacement)) _unlinked.Add(entity.EntityLabel);
                return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, target, parent);
            }
            var local = (IIfcLocalPlacement)entity.ObjectPlacement;
            if (local == parent.Frame.Ifc)
            {
                // A child may reuse its parent's placement entity. Reparenting that
                // shared entity to itself would create a cycle; give the child its own.
                entity.ObjectPlacement = Builder.NewPlacement(parent.Frame, target);
                return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, target, parent);
            }
            // Keep the placement entity: children placements refer to it.
            // The new relative coordinates below use the containment/aggregation parent.
            // A source product may instead have been placed relative to world or another
            // spatial object; update that reference too or XY translation is applied twice.
            local.PlacementRelTo = parent.Frame.Ifc;
            Release(local.RelativePlacement as IPersistEntity);
            local.RelativePlacement = Builder.NewAxis(target.RelativeTo(parent.NewWorld));
            return ChildScope(obj, entity, baseline.Placement ?? parent.OldWorld, target, parent);
        }

        /// <summary>Labels of objects that lost their linear placement in this edit.</summary>
        private readonly HashSet<int> _unlinked = new HashSet<int>();

        private ILookup<int, IfcProduct> _productsByPlacement;
        private ILookup<int, IfcObjectPlacement> _placementsByParent;

        /// <summary>
        /// Gives an object another placement entity (IFC4X3 files only). Placements relative to the old one become relative to the new one, so they
        /// move along; when other objects share the old one, only those of the object's own subtree. The old one is deleted at the end if unused.
        /// </summary>
        private void ReplacePlacement(IfcProduct entity, IfcObjectPlacement placement)
        {
            // State before the edit, searched once instead of for every object. Later changes are checked below; they add no placements to old ones.
            _productsByPlacement = _productsByPlacement ?? _ifc.Instances.OfType<IfcProduct>().Where(p => p.ObjectPlacement != null).ToLookup(p => p.ObjectPlacement.EntityLabel);
            _placementsByParent = _placementsByParent ?? _ifc.Instances.OfType<IfcObjectPlacement>().Where(p => p.PlacementRelTo != null).ToLookup(p => p.PlacementRelTo.EntityLabel);

            var old = entity.ObjectPlacement;
            entity.ObjectPlacement = placement;
            HashSet<IIfcObjectDefinition> subtree = null;
            if (_productsByPlacement[old.EntityLabel].Any(p => p.EntityLabel != entity.EntityLabel && p.ObjectPlacement?.EntityLabel == old.EntityLabel))
                Collect(entity, subtree = new HashSet<IIfcObjectDefinition>(), new List<IfcAlignment>());
            foreach (var child in _placementsByParent[old.EntityLabel].Where(c => c.PlacementRelTo?.EntityLabel == old.EntityLabel))
                if (subtree == null || _productsByPlacement[child.EntityLabel].All(subtree.Contains)) child.PlacementRelTo = placement;
            Release(old);
        }

        /// <summary>Scope of an object's children; buildings start a new base for storey elevations.</summary>
        private static Scope ChildScope(ModelObject obj, IIfcProduct entity, Placement oldWorld, Placement newWorld, Scope parent, Placement wanted = null) =>
            new Scope(entity, oldWorld, newWorld, obj is Facility facility && facility.Type == FacilityType.Building ? newWorld : parent.ElevationBase, wanted);

        private static Placement Unmoved(ModelObject baseline, Scope parent) =>
            baseline.Placement == null ? parent.NewWorld : parent.NewWorld.Compose(baseline.Placement.RelativeTo(parent.OldWorld));

        private static bool Moved(Placement wanted, Placement baseline) =>
            wanted != null && (baseline == null || !SamePlacement(wanted, baseline) || wanted.Linear != null && !wanted.Linear.Matches(baseline.Linear));

        private static bool SamePlacement(Placement a, Placement b) =>
            Close(a.Origin, b.Origin, LengthTolerance) && Close(a.XAxis, b.XAxis, DirectionTolerance) && Close(a.ZAxis, b.ZAxis, DirectionTolerance);

        private static bool Close(double[] a, double[] b, double tolerance) =>
            a.Length == b.Length && a.Zip(b, (x, y) => Math.Abs(x - y) <= tolerance).All(c => c);
    }
}
