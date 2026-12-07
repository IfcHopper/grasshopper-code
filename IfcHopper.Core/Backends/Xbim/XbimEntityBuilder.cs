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
    /// <summary>
    /// Maps the IfcHopper model onto entities of the model's schema (IFC2X3, IFC4 or IFC4X3) inside an open transaction, through the
    /// xBIM IFC4 interfaces. Entities are created by name in the target schema; what the schema lacks is downgraded where IFC allows
    /// (e.g. IfcRoad as IfcBuilding, meshes as faceted Breps in IFC2X3) and reported in <see cref="Warnings"/>.
    /// Also used by <see cref="XbimInPlaceEditor"/> to add new objects to an existing file.
    /// </summary>
    internal sealed partial class XbimEntityBuilder
    {
        private readonly IModel _ifc;
        private readonly IfcSchema _schema;

        /// <summary>Converts Core lengths (metres) to the file length unit.</summary>
        private double _fromMetres = 1.0;

        /// <summary>File units, for property and quantity values in areas and volumes.</summary>
        private Units _units = new Units();

        private readonly HashSet<string> _globalIds = new HashSet<string>();
        private readonly Dictionary<string, int> _warnings = new Dictionary<string, int>();
        private readonly Dictionary<string, Type> _valueTypes;

        /// <summary>Owning user of the IFC2X3 owner history (where it is mandatory).</summary>
        public string Author { get; set; }
        public string Organization { get; set; }

        /// <param name="fromMetres">Converts metres to the file length unit (set from the project units by <see cref="AddProject"/>).</param>
        /// <param name="existingGlobalIds">GlobalIds already in the file, so new objects cannot reuse them.</param>
        /// <param name="units">File units (set from the project units by <see cref="AddProject"/>).</param>
        private readonly ISchemaInfo _schemaInfo;

        public XbimEntityBuilder(IModel ifc, ISchemaInfo schemaInfo, double fromMetres = 1.0, IEnumerable<string> existingGlobalIds = null, Units units = null)
        {
            _ifc = ifc;
            _schemaInfo = schemaInfo;
            _schema = XbimIfcWriter.SchemaOf(ifc);
            _fromMetres = fromMetres;
            _units = units ?? _units;
            _valueTypes = ValueTypes(ifc);
            if (existingGlobalIds != null) _globalIds.UnionWith(existingGlobalIds);
        }

        /// <summary>What was downgraded or not saved because the schema does not support it; repeated messages are counted.</summary>
        public IReadOnlyList<string> Warnings => _warnings.Select(w => w.Value > 1 ? $"{w.Key} (×{w.Value})" : w.Key).ToList();

        private void Warn(string message) => _warnings[message] = _warnings.TryGetValue(message, out var count) ? count + 1 : 1;

        // Classification associations exclude objects already related. Material and type associations
        // retain their caller's established append behavior.
        private void FinishRelationships<TKey, TItem, TRelation>(Dictionary<TKey, List<TItem>> pending,
            Func<TRelation, TKey> getKey, Action<TRelation, TKey, List<TItem>> initialize,
            Action<TRelation, List<TItem>> append) where TKey : class where TRelation : class, IPersistEntity
        {
            if (!pending.Values.Any(items => items.Count > 0)) return;

            var existing = _ifc.Instances.OfType<TRelation>().ToLookup(getKey);
            foreach (var pair in pending.Where(pair => pair.Value.Count > 0))
            {
                var relation = existing[pair.Key].FirstOrDefault();
                if (relation == null) New<TRelation>(created => initialize(created, pair.Key, pair.Value));
                else append(relation, pair.Value);
                pair.Value.Clear();
            }
        }

        private string SchemaName => _schema.Name();

        /// <summary>New entity of the class named like the interface (IIfcWall: IfcWall) in this schema.</summary>
        private T New<T>(Action<T> init = null) where T : class, IPersistEntity => New(typeof(T).Name.Substring(1), init);

        /// <summary>New entity of <paramref name="ifcClass"/> in this schema, seen through the IFC4 interface <typeparamref name="T"/>.</summary>
        private T New<T>(string ifcClass, Action<T> init = null) where T : class, IPersistEntity
        {
            var type = ExpressType(ifcClass) ?? throw new NotSupportedException($"{ifcClass} cannot be written to an {SchemaName} file.");
            var entity = (T)_ifc.Instances.New(type);
            init?.Invoke(entity);
            return entity;
        }

        /// <summary>The instantiable class of this schema with the given IFC name, or null.</summary>
        private Type ExpressType(string ifcClass)
        {
            var type = _ifc.Metadata.ExpressType(ifcClass.ToUpperInvariant());
            return type == null || type.Type.IsAbstract ? null : type.Type;
        }

        private void SetRoot(IIfcRoot entity, ModelObject source)
        {
            entity.GlobalId = Register(string.IsNullOrWhiteSpace(source.GlobalId) ? GlobalIds.New() : source.GlobalId, source.Name);
            entity.OwnerHistory = OwnerHistory();
            entity.Name = source.Name;
            if (source.Description != null) entity.Description = source.Description;
        }

        /// <summary>Relationship ids are derived from their parent, so they stay stable when the parent id is stable.</summary>
        private void SetRelation(IIfcRoot relation, IIfcRoot parent, string kind)
        {
            // A file edited in place may still hold the id, e.g. from a relationship that was emptied and deleted.
            var globalId = GlobalIds.FromSeed(parent.GlobalId + "/" + kind);
            relation.GlobalId = Register(_globalIds.Contains(globalId) ? GlobalIds.New() : globalId, kind);
            relation.OwnerHistory = OwnerHistory();
        }

        private string Register(string globalId, string owner)
        {
            if (!GlobalIds.IsValid(globalId))
                throw new ArgumentException($"'{globalId}' of '{owner}' is not a valid IFC GlobalId.");
            if (!_globalIds.Add(globalId))
                throw new ArgumentException($"GlobalId '{globalId}' of '{owner}' is used more than once; is the same object connected twice?");
            return globalId;
        }
    }
}
