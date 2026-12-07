using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4.MeasureResource;
using Xbim.IO.Memory;

namespace IfcHopper.Core.Backends.Xbim
{
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Finds the entity of the file being edited that a definition was read from (its source); null when writing a new file.</summary>
        internal Func<object, IPersistEntity> ExistingSource { get; set; }

        private readonly Dictionary<MaterialDefinition, IIfcMaterialSelect> _materialEntities = new Dictionary<MaterialDefinition, IIfcMaterialSelect>();
        private readonly Dictionary<IIfcMaterialSelect, List<IIfcDefinitionSelect>> _materialOccurrences = new Dictionary<IIfcMaterialSelect, List<IIfcDefinitionSelect>>();
        private readonly Dictionary<(IIfcMaterialLayerSet, IfcLayerSetDirectionEnum), IIfcMaterialLayerSetUsage> _layerSetUsages =
            new Dictionary<(IIfcMaterialLayerSet, IfcLayerSetDirectionEnum), IIfcMaterialLayerSetUsage>();

        /// <summary>
        /// Associates an object or type with a material when the materials are finished (<see cref="FinishMaterials"/>); nothing for null.
        /// Elements take a layer set through a layer set usage with default values.
        /// </summary>
        internal void AssociateMaterial(IIfcDefinitionSelect entity, MaterialDefinition material)
        {
            var select = material == null ? null : MaterialEntity(material);
            if (select == null) return;
            if (select is IIfcMaterialLayerSet set && entity is IIfcElement element) select = LayerSetUsage(set, element);
            if (!_materialOccurrences.TryGetValue(select, out var related)) _materialOccurrences[select] = related = new List<IIfcDefinitionSelect>();
            related.Add(entity);
        }

        /// <summary>Usage of a layer set with the layers along the thickness of slabs, plates, coverings and roofs, across that of other elements.</summary>
        private IIfcMaterialLayerSetUsage LayerSetUsage(IIfcMaterialLayerSet set, IIfcElement element)
        {
            var direction = new[] { "IfcSlab", "IfcPlate", "IfcCovering", "IfcRoof" }.Any(c => element.ExpressType.Name.StartsWith(c))
                ? IfcLayerSetDirectionEnum.AXIS3 : IfcLayerSetDirectionEnum.AXIS2;
            if (_layerSetUsages.TryGetValue((set, direction), out var usage)) return usage;
            return _layerSetUsages[(set, direction)] = New<IIfcMaterialLayerSetUsage>(u =>
            {
                u.ForLayerSet = set;
                u.LayerSetDirection = direction;
                u.DirectionSense = IfcDirectionSenseEnum.POSITIVE;
                u.OffsetFromReferenceLine = new IfcLengthMeasure(0);
            });
        }

        /// <summary>
        /// The entity of a material definition, written once per definition: in a file being edited the entity it was read from; for a
        /// single material an existing one with the same name and values; else a new one. Null for definitions that cannot be written.
        /// </summary>
        internal IIfcMaterialSelect MaterialEntity(MaterialDefinition definition)
        {
            if (_materialEntities.TryGetValue(definition, out var entity)) return entity;
            entity = ExistingSource?.Invoke(definition.Source) as IIfcMaterialSelect
                ?? (definition is Material material ? SameMaterial(material) : null)
                ?? NewMaterial(definition);
            return _materialEntities[definition] = entity;
        }

        /// <summary>Materials written by this builder, to compare their property sets when reusing them.</summary>
        private ILookup<string, IIfcMaterial> _existingMaterials;
        private readonly Dictionary<(string Name, bool Missing), List<IIfcMaterial>> _newMaterialsByName =
            new Dictionary<(string, bool), List<IIfcMaterial>>();

        private static (string Name, bool Missing) MaterialNameKey(string name) => (name, name == null);
        private readonly Dictionary<IIfcMaterial, Material> _newMaterials = new Dictionary<IIfcMaterial, Material>();

        /// <summary>
        /// An existing material with the same name, description, category, colour and property sets; materials already in the file are
        /// reused only when neither has property sets.
        /// </summary>
        private IIfcMaterial SameMaterial(Material material)
        {
            if (_existingMaterials == null)
                _existingMaterials = _ifc.Instances.OfType<IIfcMaterial>()
                    .Where(entity => !_newMaterials.ContainsKey(entity)).ToLookup(entity => (string)entity.Name);
            var candidates = _existingMaterials[material.Name];
            if (_newMaterialsByName.TryGetValue(MaterialNameKey(material.Name), out var created))
                candidates = candidates.Concat(created);
            return candidates.FirstOrDefault(e => (_schema == IfcSchema.Ifc2x3 || (string)e.Description == material.Description && (string)e.Category == material.Category) &&
                Equals(XbimMaterials.ColourOf(e), material.Colour) &&
                (_newMaterials.TryGetValue(e, out var written) ? material.SamePropertySets(written.PropertySets) : material.PropertySets.Count == 0 && !e.HasProperties.Any()));
        }

        // A rename during an in-place edit may change an existing material's lookup key.
        internal void MaterialRenamed() => _existingMaterials = null;

        private IIfcMaterialSelect NewMaterial(MaterialDefinition definition)
        {
            var entity = NewMaterialEntity(definition);
            if (definition.PropertySets.Count > 0)
            {
                if (entity is IIfcMaterialDefinition withProperties) AddMaterialProperties(withProperties, definition.PropertySets);
                else if (entity != null) Warn("Property sets of material lists are not saved.");
            }
            if (entity is IIfcMaterial material && definition is Material written)
            {
                _newMaterials[material] = written;
                var key = MaterialNameKey(material.Name);
                if (!_newMaterialsByName.TryGetValue(key, out var created))
                    _newMaterialsByName[key] = created = new List<IIfcMaterial>();
                created.Add(material);
            }
            return entity;
        }

        /// <summary>Property sets of a material or set (IfcMaterialProperties); IFC2X3 only has typed material properties.</summary>
        internal void AddMaterialProperties(IIfcMaterialDefinition material, IEnumerable<PropertySet> sets)
        {
            if (_schema == IfcSchema.Ifc2x3)
            {
                Warn("Material property sets are not saved (IFC2X3 has only typed material properties).");
                return;
            }
            foreach (var set in sets)
                New<IIfcMaterialProperties>(p =>
                {
                    p.Name = set.Name;
                    if (set.Description != null) p.Description = set.Description;
                    p.Material = material;
                    // The IFC4 interface exposes the properties read-only; the schema class has the list.
                    foreach (var property in set.Properties) AddValue(p, "Properties", NewProperty(property));
                });
        }

        private IIfcMaterialSelect NewMaterialEntity(MaterialDefinition definition)
        {
            var ifc2x3 = _schema == IfcSchema.Ifc2x3;
            switch (definition)
            {
                case Material material:
                    var entity = New<IIfcMaterial>(m =>
                    {
                        m.Name = material.Name ?? "";
                        if (ifc2x3) return;
                        if (material.Description != null) m.Description = material.Description;
                        if (material.Category != null) m.Category = material.Category;
                    });
                    if (ifc2x3 && (material.Description != null || material.Category != null))
                        Warn("Material descriptions and categories are not saved (IFC2X3 has none).");
                    if (material.Colour != null) AddMaterialColour(entity, material.Colour);
                    return entity;
                case MaterialLayerSet set:
                    return New<IIfcMaterialLayerSet>(s =>
                    {
                        if (set.Name != null) s.LayerSetName = set.Name;
                        if (set.Description != null && !ifc2x3) s.Description = set.Description;
                        s.MaterialLayers.AddRange(set.Layers.Select(l => New<IIfcMaterialLayer>(layer =>
                        {
                            if (l.Material != null) layer.Material = (IIfcMaterial)MaterialEntity(l.Material);
                            layer.LayerThickness = new IfcNonNegativeLengthMeasure(l.Thickness * _fromMetres);
                            if (ifc2x3) return;
                            if (l.Name != null) layer.Name = l.Name;
                            if (l.Category != null) layer.Category = l.Category;
                        })));
                    });
                case MaterialConstituentSet set when ifc2x3:
                    Warn("Material constituent sets are written as material lists without names, categories and fractions (IFC2X3 has no constituent sets).");
                    return New<IIfcMaterialList>(l => l.Materials.AddRange(set.Materials.Where(m => m != null).Select(m => (IIfcMaterial)MaterialEntity(m))));
                case MaterialConstituentSet set:
                    if (set.Constituents.Any(c => c.Material == null)) Warn("Material constituents without a material are not saved.");
                    return New<IIfcMaterialConstituentSet>(s =>
                    {
                        if (set.Name != null) s.Name = set.Name;
                        if (set.Description != null) s.Description = set.Description;
                        s.MaterialConstituents.AddRange(set.Constituents.Where(c => c.Material != null).Select(c => New<IIfcMaterialConstituent>(constituent =>
                        {
                            constituent.Material = (IIfcMaterial)MaterialEntity(c.Material);
                            if (c.Name != null) constituent.Name = c.Name;
                            if (c.Category != null) constituent.Category = c.Category;
                            if (c.Fraction.HasValue) constituent.Fraction = new IfcNormalisedRatioMeasure(c.Fraction.Value);
                        })));
                    });
                default:
                    Warn($"{definition.IfcClass} materials are not saved (their profiles are not modelled).");
                    return null;
            }
        }

        /// <summary>Surface style of a material (IfcMaterialDefinitionRepresentation in the 3D model context).</summary>
        internal void AddMaterialColour(IIfcMaterial material, Colour colour) =>
            New<IIfcMaterialDefinitionRepresentation>(d =>
            {
                d.RepresentedMaterial = material;
                d.Representations.Add(New<IIfcStyledRepresentation>(r =>
                {
                    r.ContextOfItems = BodyContext().ParentContext;
                    r.RepresentationIdentifier = "Style";
                    r.RepresentationType = "Material";
                    r.Items.Add(New<IIfcStyledItem>(s => s.Styles.Add(SurfaceStyle(colour))));
                }));
            });

        /// <summary>Relates the written objects and types to their materials: added to the material's relationship in a file being edited, else a new one.</summary>
        internal void FinishMaterials() =>
            FinishRelationships<IIfcMaterialSelect, IIfcDefinitionSelect, IIfcRelAssociatesMaterial>(_materialOccurrences,
                r => r.RelatingMaterial,
                (relation, key, items) =>
                {
                    SetRelation(relation, (IIfcRoot)items[0], "material");
                    relation.RelatingMaterial = key;
                    relation.RelatedObjects.AddRange(items);
                },
                (relation, items) => relation.RelatedObjects.AddRange(items));
    }
}
