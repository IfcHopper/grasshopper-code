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
        private readonly Dictionary<(string, string, string, string, string), IIfcClassificationSelect> _classificationEntities =
            new Dictionary<(string, string, string, string, string), IIfcClassificationSelect>();
        private ILookup<(string System, string Edition), (IIfcClassification Entity, string Location)> _existingSystems;
        private ILookup<(string System, string Edition, string Code, string Name, string Location), IIfcClassificationReference> _existingReferences;
        private readonly Dictionary<(string System, string Edition), List<(IIfcClassification Entity, string Location)>> _createdSystems =
            new Dictionary<(string, string), List<(IIfcClassification, string)>>();

        private readonly Dictionary<IIfcClassificationSelect, List<IIfcDefinitionSelect>> _classified = new Dictionary<IIfcClassificationSelect, List<IIfcDefinitionSelect>>();
        private readonly Dictionary<IIfcClassificationSelect, string> _classificationSeeds = new Dictionary<IIfcClassificationSelect, string>();

        /// <summary>Associates an object or type with its own classification references when they are finished (<see cref="FinishClassifications"/>).</summary>
        internal void Classify(IIfcDefinitionSelect entity, IEnumerable<ClassificationReference> references)
        {
            foreach (var reference in references.Where(r => !r.FromType))
            {
                var select = ClassificationEntity(reference);
                if (select == null) continue;
                if (!_classified.TryGetValue(select, out var related)) _classified[select] = related = new List<IIfcDefinitionSelect>();
                if (!related.Contains(entity)) related.Add(entity);
            }
        }

        /// <summary>
        /// The entity of a reference, written once per value: in a file being edited the entity it was read from; else an existing one with
        /// the same values; else a new reference in the classification of its system. A reference without code and name is its whole system.
        /// </summary>
        internal IIfcClassificationSelect ClassificationEntity(ClassificationReference reference)
        {
            var key = (reference.System, reference.Edition, reference.Code, reference.Name, reference.Location);
            if (_classificationEntities.TryGetValue(key, out var entity)) return entity;
            var whole = reference.Code == null && reference.Name == null;
            entity = ExistingSource?.Invoke(reference.Source) as IIfcClassificationSelect
                ?? (whole ? (IIfcClassificationSelect)FindSystem(reference.System, reference.Edition, reference.Location, matchLocation: true)
                    : FindReference(key))
                ?? NewClassification(reference, whole);
            if (entity != null) _classificationSeeds[entity] = string.Join("/", key.System, key.Edition, key.Code, key.Name, key.Location);
            return _classificationEntities[key] = entity;
        }

        private IIfcClassificationSelect NewClassification(ClassificationReference reference, bool whole)
        {
            if (whole)
            {
                if (_schema != IfcSchema.Ifc2x3) return Classification(reference.System, reference.Edition, reference.Location);
                Warn("Associations with a whole classification system are not saved (IFC2X3 only associates classification references).");
                return null;
            }
            return New<IIfcClassificationReference>(r =>
            {
                if (reference.Code != null) r.Identification = reference.Code;
                if (reference.Name != null) r.Name = reference.Name;
                if (reference.Location != null) r.Location = reference.Location;
                if (reference.System != null) r.ReferencedSource = Classification(reference.System, reference.Edition, null);
            });
        }

        private IIfcClassificationReference FindReference((string System, string Edition, string Code, string Name, string Location) key)
        {
            if (_existingReferences == null)
                _existingReferences = _ifc.Instances.OfType<IIfcClassificationReference>().ToLookup(entity =>
                {
                    var value = XbimClassifications.Values(entity);
                    return (value.System, value.Edition, value.Code, value.Name, value.Location);
                });
            return _existingReferences[key].FirstOrDefault();
        }

        private IIfcClassification FindSystem(string system, string edition, string location, bool matchLocation)
        {
            if (_existingSystems == null)
                _existingSystems = _ifc.Instances.OfType<IIfcClassification>()
                    .Select(entity => (Entity: entity, Value: XbimClassifications.Values(entity)))
                    .ToLookup(entry => (entry.Value.System, entry.Value.Edition), entry => (entry.Entity, entry.Value.Location));
            var key = (system, edition);
            var results = _existingSystems[key];
            if (_createdSystems.TryGetValue(key, out var created)) results = results.Concat(created);
            return results.FirstOrDefault(entry => !matchLocation || entry.Location == location).Entity;
        }

        /// <summary>The classification (system) with the name and edition: an existing one, else a new one (IFC2X3 needs a source and an edition).</summary>
        private IIfcClassification Classification(string system, string edition, string location)
        {
            var existing = FindSystem(system, edition, location, matchLocation: location != null);
            if (existing != null) return existing;

            var classification = New<IIfcClassification>(c =>
            {
                c.Name = system ?? "";
                if (edition != null) c.Edition = edition;
                if (location != null) c.Location = location;
                if (_schema != IfcSchema.Ifc2x3) return;
                c.Source = "";
                if (edition == null) c.Edition = "";
            });
            var value = XbimClassifications.Values(classification);
            var key = (value.System, value.Edition);
            if (!_createdSystems.TryGetValue(key, out var created))
                _createdSystems[key] = created = new List<(IIfcClassification, string)>();
            created.Add((classification, value.Location));
            return classification;
        }

        /// <summary>Relates the written objects and types to their classification references: added to the reference's relationship in a file being edited, else a new one.</summary>
        internal void FinishClassifications() =>
            FinishRelationships<IIfcClassificationSelect, IIfcDefinitionSelect, IIfcRelAssociatesClassification>(_classified,
                r => r.RelatingClassification,
                (relation, key, items) =>
                {
                    SetRelation(relation, (IIfcRoot)items[0], "classification/" + _classificationSeeds[key]);
                    relation.RelatingClassification = key;
                    relation.RelatedObjects.AddRange(items);
                },
                (relation, items) => relation.RelatedObjects.AddRange(items.Where(item => !relation.RelatedObjects.Contains(item)).ToList()));
    }
}
