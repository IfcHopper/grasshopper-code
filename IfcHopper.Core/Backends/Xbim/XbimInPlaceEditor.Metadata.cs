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
using Frame = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder.Frame;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimInPlaceEditor
    {
        /// <summary>
        /// Matches the object's own references with the file's by value: references no longer wanted leave their relationship (deleted when
        /// empty), new ones are associated. Classifications and references stay in the file, like a library. References from the type are ignored.
        /// </summary>
        private void ApplyClassifications(ModelObject obj, IIfcObjectDefinition entity, ModelObject baseline)
        {
            var current = baseline.Classifications.Where(c => !c.FromType).ToList();
            var added = new List<ClassificationReference>();
            foreach (var reference in obj.Classifications.Where(c => !c.FromType))
            {
                var index = current.FindIndex(c => c.SameAs(reference));
                if (index >= 0) current.RemoveAt(index);
                else added.Add(reference);
            }
            foreach (var old in current)
            {
                // Baselines of objects without a source are read from this copy.
                var select = old.Source is IPersistEntity own && own.Model == _ifc ? own : InFile(old.Source);
                foreach (var rel in entity.HasAssociations.OfType<IIfcRelAssociatesClassification>().Where(r => r.RelatingClassification == select).ToList())
                {
                    RemoveRelated(rel, rel.RelatedObjects, entity, Delete);
                }
            }
            if (added.Count > 0) Builder.Classify(entity, added);
        }

        /// <summary>
        /// Writes edited materials read from this file onto the file's materials (the first edit of each): names, descriptions and, for single
        /// materials, category and colour. Every element using them changes.
        /// </summary>
        private void ApplyMaterialEdits(IEnumerable<MaterialDefinition> materials)
        {
            var ifc2x3 = _ifc.SchemaVersion == XbimSchemaVersion.Ifc2X3;
            foreach (var definition in materials.GroupBy(m => m.Source).Select(g => g.First()))
            {
                switch (definition, InFile(definition.Source))
                {
                    case (Material material, IIfcMaterial entity):
                        if (material.Name != entity.Name)
                        {
                            entity.Name = material.Name ?? "";
                            _builder?.MaterialRenamed();
                        }
                        if (!ifc2x3 && material.Description != entity.Description) entity.Description = material.Description == null ? (IfcText?)null : new IfcText(material.Description);
                        if (!ifc2x3 && material.Category != entity.Category) entity.Category = material.Category == null ? (IfcLabel?)null : new IfcLabel(material.Category);
                        if (Equals(material.Colour, XbimMaterials.ColourOf(entity))) break;
                        foreach (var representation in entity.HasRepresentation.ToList())
                        {
                            foreach (var styled in representation.Representations.ToList()) DeleteRepresentation(styled);
                            Delete(representation);
                        }
                        if (material.Colour != null) Builder.AddMaterialColour(entity, material.Colour);
                        break;
                    case (MaterialLayerSet set, IIfcMaterialLayerSet entity):
                        if (set.Name != entity.LayerSetName) entity.LayerSetName = set.Name == null ? (IfcLabel?)null : new IfcLabel(set.Name);
                        if (!ifc2x3 && set.Description != entity.Description) entity.Description = set.Description == null ? (IfcText?)null : new IfcText(set.Description);
                        break;
                    case (MaterialConstituentSet set, IIfcMaterialConstituentSet entity):
                        if (set.Name != entity.Name) entity.Name = set.Name == null ? (IfcLabel?)null : new IfcLabel(set.Name);
                        if (set.Description != entity.Description) entity.Description = set.Description == null ? (IfcText?)null : new IfcText(set.Description);
                        break;
                    case (MaterialProfileSet set, IIfcMaterialProfileSet entity):
                        if (set.Name != entity.Name) entity.Name = set.Name == null ? (IfcLabel?)null : new IfcLabel(set.Name);
                        if (set.Description != entity.Description) entity.Description = set.Description == null ? (IfcText?)null : new IfcText(set.Description);
                        break;
                    case (_, null):
                        _warnings.Add($"Material '{definition.Name}' was not found in the file and is not edited.");
                        break;
                }
                if (InFile(definition.Source) is IIfcMaterialDefinition target && definition.Source is IIfcMaterialDefinition source &&
                    !definition.SamePropertySets(Loader(source).LoadMaterialProperties(source).ToList()))
                    ReplaceMaterialProperties(target, definition.PropertySets);
            }
        }

        /// <summary>
        /// Associates an object or type with its new own material (the file's material it was read from, or a new one), removing its old
        /// association; relationships and layer set usages left unused are deleted.
        /// </summary>
        private void ApplyMaterial(MaterialDefinition material, IIfcObjectDefinition entity, MaterialDefinition baseline)
        {
            if (material == null ? baseline == null : baseline != null && InFile(material.Source) is IPersistEntity wanted && wanted == InFile(baseline.Source)) return;

            foreach (var rel in entity.HasAssociations.OfType<IIfcRelAssociatesMaterial>().ToList())
            {
                RemoveRelated(rel, rel.RelatedObjects, entity, DeleteMaterialRelation);
            }
            Builder.AssociateMaterial(entity, material);
        }

        /// <summary>
        /// Writes a changed tag and the attributes that differ from the file's (<paramref name="attributes"/> null when they were never loaded);
        /// attributes left out are cleared.
        /// </summary>
        private void ApplyAttributes(IPersistEntity entity, string tag, string baselineTag, IReadOnlyDictionary<string, object> attributes,
            IReadOnlyDictionary<string, object> baseline)
        {
            if (tag != baselineTag)
            {
                if (entity is IIfcElement element) element.Tag = tag == null ? (IfcIdentifier?)null : new IfcIdentifier(tag);
                else if (entity is IIfcTypeProduct type) type.Tag = tag == null ? (IfcLabel?)null : new IfcLabel(tag);
            }
            if (attributes == null) return;
            foreach (var name in attributes.Keys.Union(baseline.Keys).ToList())
            {
                attributes.TryGetValue(name, out var value);
                baseline.TryGetValue(name, out var old);
                if (!PropertySetDefinition.SameValue(value, old)) Builder.SetAttribute(entity, name, value);
            }
        }

        private readonly HashSet<IPersistEntity> _detachedMaterialUsages = new HashSet<IPersistEntity>();
        private readonly HashSet<IPersistEntity> _detachedSetItems = new HashSet<IPersistEntity>();

        /// <summary>Deletes a material relationship and marks its usage for cleanup once relationships are final.</summary>
        private void DeleteMaterialRelation(IIfcRelAssociatesMaterial rel)
        {
            var select = rel.RelatingMaterial;
            Delete(rel);
            if (select is IIfcMaterialLayerSetUsage || select is IIfcMaterialProfileSetUsage)
                _detachedMaterialUsages.Add((IPersistEntity)select);
        }

        private static void CheckUnits(Units wanted, Units baseline)
        {
            if (wanted.Length != baseline.Length || wanted.Area != baseline.Area || wanted.Volume != baseline.Volume || wanted.Angle != baseline.Angle)
                throw new NotSupportedException("Changing the units of a file in place is not supported; build a new project to write different units.");
        }

        /// <summary>New contexts are added; changing or removing existing contexts is not supported in place.</summary>
        private void ApplyContexts(Project project, IIfcProject entity, List<RepresentationContext> baseline)
        {
            var unmatched = baseline.ToList();
            foreach (var context in project.Contexts)
            {
                var match = unmatched.FirstOrDefault(c => c.ContextType == context.ContextType && c.Dimension == context.Dimension);
                if (match == null)
                {
                    entity.RepresentationContexts.Add(Builder.AddContext(context));
                    continue;
                }
                unmatched.Remove(match);
                if (!SameContext(context, match))
                    throw new NotSupportedException($"Changing the '{context.ContextType}' context in place is not supported yet.");
            }
            if (unmatched.Count > 0)
                throw new NotSupportedException($"Removing the '{unmatched[0].ContextType}' context in place is not supported.");
        }

        private static bool SameContext(RepresentationContext a, RepresentationContext b) =>
            Math.Abs(a.Precision - b.Precision) <= 1e-12 &&
            (a.TrueNorth == null ? b.TrueNorth == null : b.TrueNorth != null && Close(a.TrueNorth, b.TrueNorth, DirectionTolerance)) &&
            a.SubContexts.Count == b.SubContexts.Count &&
            a.SubContexts.Zip(b.SubContexts, (x, y) => x.Identifier == y.Identifier && x.TargetView == y.TargetView &&
                x.UserDefinedTargetView == y.UserDefinedTargetView && x.TargetScale == y.TargetScale).All(s => s);

        private static bool SameGeoreference(Georeference a, Georeference b)
        {
            if (a == null || b == null) return a == b;
            return a.CrsName == b.CrsName && a.CrsDescription == b.CrsDescription && a.GeodeticDatum == b.GeodeticDatum &&
                   a.VerticalDatum == b.VerticalDatum && a.MapProjection == b.MapProjection && a.MapZone == b.MapZone &&
                   Math.Abs(a.Eastings - b.Eastings) <= LengthTolerance && Math.Abs(a.Northings - b.Northings) <= LengthTolerance &&
                   Math.Abs(a.OrthogonalHeight - b.OrthogonalHeight) <= LengthTolerance &&
                   Math.Abs(a.XAxisAbscissa - b.XAxisAbscissa) <= DirectionTolerance && Math.Abs(a.XAxisOrdinate - b.XAxisOrdinate) <= DirectionTolerance &&
                   Math.Abs(a.Scale - b.Scale) <= 1e-12;
        }

        private void ReplaceGeoreference(Project project, IIfcProject entity)
        {
            foreach (var set in XbimPropertySets.Definitions(entity).Where(s => s.Name == Builder.MapConversionSet || s.Name == Builder.ProjectedCrsSet).ToList())
                Detach(entity, set);
            var contexts = entity.RepresentationContexts.OfType<IIfcGeometricRepresentationContext>().Where(c => !(c is IIfcGeometricRepresentationSubContext)).ToList();
            foreach (var conversion in contexts.SelectMany(c => c.HasCoordinateOperation).OfType<IIfcMapConversion>().ToList())
            {
                var crs = conversion.TargetCRS;
                Delete(conversion);
                if (crs != null && !crs.HasCoordinateOperation.Any()) Delete(crs);
            }
            if (project.Georeference == null) return;

            var context = contexts.FirstOrDefault(c => c.CoordinateSpaceDimension == 3)
                ?? throw new InvalidOperationException("The file has no 3D context to georeference.");
            Builder.AddGeoreference(project.Georeference, entity, context, project.Units ?? new Units(), replacement: true);
        }

        /// <summary>
        /// Matches the object's own sets with the file's by name: unchanged sets are kept, changed ones are edited (or copied for this
        /// object when other objects or types share them), missing ones are detached and new ones created. Sets from the type are ignored.
        /// </summary>
        private void ApplyPropertySets(ModelObject obj, IIfcObjectDefinition entity, ModelObject baseline)
        {
            var current = baseline.PropertySets.Where(s => !s.FromType).GroupBy(s => s.Name).ToDictionary(g => g.Key, g => g.First());
            foreach (var set in obj.PropertySets.Where(s => !s.FromType))
            {
                if (set.Name != null && current.TryGetValue(set.Name, out var old))
                {
                    current.Remove(set.Name);
                    if (!set.SameAs(old)) ReplacePropertySet(entity, set, old);
                }
                else Attach(entity, Builder.NewPropertySet(set, entity, Builder.NewItems(set)));
            }
            foreach (var old in current.Values) Detach(entity, FindSet(old));
        }

        /// <summary>Gives the object a set: in a type's HasPropertySets, else by a new IfcRelDefinesByProperties.</summary>
        private void Attach(IIfcObjectDefinition entity, IIfcPropertySetDefinition set)
        {
            if (entity is IIfcTypeObject type) type.HasPropertySets.Add(set);
            else Builder.DefineBy(entity, set);
        }

        private void ReplacePropertySet(IIfcObjectDefinition entity, PropertySetDefinition set, PropertySetDefinition old)
        {
            var ifcSet = FindSet(old);
            var existing = Items(ifcSet).ToList();
            var items = Items(set).Select(item =>
            {
                var oldItem = Items(old).FirstOrDefault(o => ItemName(o) == ItemName(item));
                var reused = oldItem != null && SameItem(item, oldItem) ? existing.FirstOrDefault(e => EntityName(e) == ItemName(item)) : null;
                return reused ?? (IPersistEntity)(item is Property property ? Builder.NewProperty(property) : (IPersistEntity)Builder.NewQuantity((Quantity)item));
            }).ToList();

            var users = ifcSet.DefinesOccurrence.SelectMany(r => r.RelatedObjects).Cast<IPersistEntity>().Concat(ifcSet.DefinesType);
            if (users.Any(u => u != entity))
            {
                Detach(entity, ifcSet);
                Attach(entity, Builder.NewPropertySet(set, entity, items));
                return;
            }

            if (set.Description != old.Description) ifcSet.Description = set.Description == null ? (IfcText?)null : new IfcText(set.Description);
            switch (ifcSet)
            {
                case IIfcPropertySet properties:
                    properties.HasProperties.Clear();
                    properties.HasProperties.AddRange(items.Cast<IIfcProperty>());
                    break;
                case IIfcElementQuantity quantities:
                    var method = ((QuantitySet)set).MethodOfMeasurement;
                    if (method != ((QuantitySet)old).MethodOfMeasurement) quantities.MethodOfMeasurement = method == null ? (IfcLabel?)null : new IfcLabel(method);
                    quantities.Quantities.Clear();
                    quantities.Quantities.AddRange(items.Cast<IIfcPhysicalQuantity>());
                    break;
            }
            foreach (var item in existing.Where(e => !items.Contains(e))) _detachedSetItems.Add(item);
        }

        private static IEnumerable<object> Items(PropertySetDefinition set) =>
            set is PropertySet properties ? properties.Properties.Cast<object>() : ((QuantitySet)set).Quantities;

        private static IEnumerable<IPersistEntity> Items(IIfcPropertySetDefinition set)
        {
            switch (set)
            {
                case IIfcPropertySet properties: return properties.HasProperties.Cast<IPersistEntity>();
                case IIfcElementQuantity quantities: return quantities.Quantities.Cast<IPersistEntity>();
                default: return Enumerable.Empty<IPersistEntity>();
            }
        }

        private static string ItemName(object item) => item is Property property ? property.Name : ((Quantity)item).Name;

        private static string EntityName(IPersistEntity entity) => entity is IIfcProperty property ? (string)property.Name : ((IIfcPhysicalQuantity)entity).Name;

        private static bool SameItem(object a, object b) =>
            a is Property property ? b is Property other && property.SameAs(other) : b is Quantity quantity && ((Quantity)a).SameAs(quantity);

        /// <summary>Removes the object from the relationships defining it by the set; the set is deleted when nothing uses it any more.</summary>
        private void Detach(IIfcObjectDefinition entity, IIfcPropertySetDefinition set)
        {
            if (entity is IIfcTypeObject type) type.HasPropertySets.Remove(set);
            foreach (var rel in XbimPropertySets.Relations(entity).Where(r => XbimPropertySets.Definitions(r.RelatingPropertyDefinition).Contains(set)).ToList())
            {
                if (!(rel.RelatingPropertyDefinition is IIfcPropertySetDefinition))
                    throw new NotSupportedException($"'{set.Name}' of '{entity.Name}' is defined together with other sets (IfcPropertySetDefinitionSet); editing it in place is not supported.");
                RemoveRelated(rel, rel.RelatedObjects, entity, Delete);
            }
            if (set.DefinesOccurrence.Any() || set.DefinesType.Any()) return;
            var items = Items(set).ToList();
            Delete(set);
            _detachedSetItems.UnionWith(items);
        }

        private static void RemoveRelated<TRelation, TItem>(TRelation relation, ICollection<TItem> related,
            TItem item, Action<TRelation> delete)
        {
            related.Remove(item);
            if (related.Count == 0) delete(relation);
        }

        /// <summary>Checks surviving references once, after all edits, so a detached value can still be reused by a later edit.</summary>
        private void DeleteDetachedMetadata()
        {
            if (_detachedMaterialUsages.Count > 0)
            {
                foreach (var relation in _ifc.Instances.OfType<IIfcRelAssociatesMaterial>())
                    _detachedMaterialUsages.Remove(relation.RelatingMaterial as IPersistEntity);
                foreach (var usage in _detachedMaterialUsages) Delete(usage);
                _detachedMaterialUsages.Clear();
            }

            if (_detachedSetItems.Count == 0) return;
            if (_detachedSetItems.Any(item => item is IIfcProperty))
                foreach (var set in _ifc.Instances.OfType<IIfcExtendedProperties>())
                    _detachedSetItems.ExceptWith(set.Properties);
            if (_detachedSetItems.Any(item => item is IIfcPhysicalQuantity))
            {
                foreach (var set in _ifc.Instances.OfType<IIfcElementQuantity>())
                    _detachedSetItems.ExceptWith(set.Quantities);
                foreach (var complex in _ifc.Instances.OfType<IIfcPhysicalComplexQuantity>())
                    _detachedSetItems.ExceptWith(complex.HasQuantities);
            }

            foreach (var item in _detachedSetItems)
                if (!(item is IIfcProperty property) || !property.PartOfPset.Any() && !property.PartOfComplex.Any())
                    Delete(item);
            _detachedSetItems.Clear();
        }

        /// <summary>Puts new material property sets (IfcMaterialProperties) in place of a material's, deleting the old ones and their unused properties.</summary>
        private void ReplaceMaterialProperties(IIfcMaterialDefinition material, IEnumerable<PropertySet> sets)
        {
            foreach (var old in material.HasProperties.ToList())
            {
                var properties = old.Properties.Cast<IPersistEntity>().ToList();
                Delete(old);
                _detachedSetItems.UnionWith(properties);
            }
            Builder.AddMaterialProperties(material, sets);
        }

        /// <summary>The copy of a set read from the source file.</summary>
        private IIfcPropertySetDefinition FindSet(PropertySetDefinition set) =>
            set.Source is IIfcRoot source && _byGlobalId.TryGetValue(source.GlobalId, out var entity) && entity is IIfcPropertySetDefinition definition
                ? definition
                : throw new InvalidOperationException($"Property set '{set.Name}' was not found in the source file.");
    }
}
