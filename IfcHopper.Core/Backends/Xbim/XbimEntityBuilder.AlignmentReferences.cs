using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.ProductExtension;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// Spatial objects reference alignments with IfcRelReferencedInSpatialStructure (concept "Alignment Spatial Reference"); the alignments
    /// themselves stay aggregated to the project or to a parent alignment. Alignments are written before the spatial tree, so they are found here.
    /// </remarks>
    internal sealed partial class XbimEntityBuilder
    {
        /// <summary>Relates a new spatial element to the alignments its object references.</summary>
        /// <exception cref="ArgumentException">An alignment is not in the model.</exception>
        internal void AddAlignmentReferences(IIfcSpatialElement entity, IReferencesAlignments source)
        {
            if (source.ReferencedAlignments.Count == 0) return;
            var related = ReferencedEntities(source);
            if (related.Count > 0) NewAlignmentReference(entity, related);
        }

        /// <summary>
        /// Makes the alignments a spatial element of the file references those of its object: others are removed from its relationships, which are
        /// deleted when they have nothing left, and missing ones are added. Objects other than alignments in these relationships are kept.
        /// </summary>
        /// <param name="delete">Deletes a relationship.</param>
        /// <exception cref="ArgumentException">An alignment is not in the model.</exception>
        internal void SetAlignmentReferences(IIfcSpatialElement entity, IReferencesAlignments source, Action<IPersistEntity> delete)
        {
            var wanted = ReferencedEntities(source);
            var labels = new HashSet<int>(wanted.Select(a => a.EntityLabel));
            var present = new HashSet<int>();
            IfcRelReferencedInSpatialStructure holder = null;
            // By the IFC4X3 classes: xBIM 6.1 does not implement their RelatedElements through the IFC4 interface.
            var relations = (entity as IfcSpatialElement)?.ReferencesElements.ToList() ?? new List<IfcRelReferencedInSpatialStructure>();
            foreach (var relation in relations)
            {
                foreach (var alignment in relation.RelatedElements.OfType<IfcAlignment>().ToList())
                {
                    if (labels.Contains(alignment.EntityLabel) && present.Add(alignment.EntityLabel)) holder = holder ?? relation;
                    else relation.RelatedElements.Remove(alignment);
                }
                if (relation.RelatedElements.Count == 0) delete(relation);
                else if (holder == null && relation.RelatedElements.OfType<IfcAlignment>().Any()) holder = relation;
            }

            var missing = wanted.Where(a => !present.Contains(a.EntityLabel)).ToList();
            if (missing.Count == 0) return;
            if (holder != null) holder.RelatedElements.AddRange(missing);
            else NewAlignmentReference(entity, missing);
        }

        /// <summary>
        /// The entities of the alignments an object references, written here or in the file, without repetitions. Alignments that are not written
        /// are left out with a warning.
        /// </summary>
        /// <exception cref="ArgumentException">An alignment is not in the model.</exception>
        private List<IfcAlignment> ReferencedEntities(IReferencesAlignments source)
        {
            var result = new List<IfcAlignment>();
            var alignments = source.ReferencedAlignments.Where(a => a != null).ToList();
            if (alignments.Count == 0) return result;
            if (_schema != IfcSchema.Ifc4x3)
            {
                Warn($"'{source.Name}' references alignments, which are not written: {SchemaName} has none.");
                return result;
            }
            foreach (var alignment in alignments)
            {
                if (alignment.GlobalId != null && _omittedAlignments.Contains(alignment.GlobalId))
                {
                    Warn($"'{source.Name}' does not reference alignment '{alignment.Name}', because the alignment is not written.");
                    continue;
                }
                var entity = alignment.GlobalId == null ? null
                    : _newAlignments.TryGetValue(alignment.GlobalId, out var added) ? added : Existing?.Invoke(alignment.GlobalId) as IfcAlignment;
                if (entity == null)
                    throw new ArgumentException($"'{source.Name}' references alignment '{alignment.Name}' ({alignment.GlobalId}), which is not in the model. " +
                        "An alignment belongs to the project: connect it to the Alignments input of the project too.");
                if (!result.Contains(entity)) result.Add(entity);
            }
            return result;
        }

        private void NewAlignmentReference(IIfcSpatialElement entity, IReadOnlyCollection<IfcAlignment> alignments) =>
            _ifc.Instances.New<IfcRelReferencedInSpatialStructure>(r =>
            {
                SetRelation(r, entity, "references/alignments");
                r.RelatingStructure = (IfcSpatialElement)entity;
                r.RelatedElements.AddRange(alignments);
            });
    }
}
