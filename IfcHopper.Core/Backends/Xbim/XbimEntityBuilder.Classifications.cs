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
                ?? (whole ? (IIfcClassificationSelect)_ifc.Instances.OfType<IIfcClassification>().FirstOrDefault(c => reference.SameAs(XbimClassifications.Values(c)))
                    : _ifc.Instances.OfType<IIfcClassificationReference>().FirstOrDefault(r => reference.SameAs(XbimClassifications.Values(r))))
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

        /// <summary>The classification (system) with the name and edition: an existing one, else a new one (IFC2X3 needs a source and an edition).</summary>
        private IIfcClassification Classification(string system, string edition, string location) =>
            _ifc.Instances.OfType<IIfcClassification>().FirstOrDefault(c => XbimClassifications.Values(c) is ClassificationReference v &&
                    v.System == system && v.Edition == edition && (location == null || v.Location == location))
                ?? New<IIfcClassification>(c =>
                {
                    c.Name = system ?? "";
                    if (edition != null) c.Edition = edition;
                    if (location != null) c.Location = location;
                    if (_schema != IfcSchema.Ifc2x3) return;
                    c.Source = "";
                    if (edition == null) c.Edition = "";
                });

        /// <summary>Relates the written objects and types to their classification references: added to the reference's relationship in a file being edited, else a new one.</summary>
        internal void FinishClassifications()
        {
            foreach (var pair in _classified.Where(p => p.Value.Count > 0))
            {
                var rel = _ifc.Instances.OfType<IIfcRelAssociatesClassification>().FirstOrDefault(r => r.RelatingClassification == pair.Key);
                if (rel != null) rel.RelatedObjects.AddRange(pair.Value.Where(o => !rel.RelatedObjects.Contains(o)).ToList());
                else
                    New<IIfcRelAssociatesClassification>(r =>
                    {
                        SetRelation(r, (IIfcRoot)pair.Value[0], "classification/" + _classificationSeeds[pair.Key]);
                        r.RelatingClassification = pair.Key;
                        r.RelatedObjects.AddRange(pair.Value);
                    });
                pair.Value.Clear();
            }
        }
    }
}
