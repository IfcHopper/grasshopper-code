using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using IfcHopper.Core.IO;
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
    /// <summary>
    /// Writes edits of a model read from a file onto a fresh copy of that file, so everything IfcHopper does not map is kept.
    /// Objects are matched by GlobalId and compared with their state in the source file (the baseline): only differences are written.
    /// Child lists that were never loaded are unchanged. A loaded list replaces the file's children of the same kinds:
    /// missing ones are deleted with their subtree, new ones are created.
    /// </summary>
    internal sealed partial class XbimInPlaceEditor
    {
        private const double LengthTolerance = 1e-6;
        private const double DirectionTolerance = 1e-9;

        private readonly MemoryModel _ifc;
        private readonly ISchemaInfo _schema;
        private readonly double _toMetres;
        private readonly Dictionary<string, IIfcRoot> _byGlobalId;
        private readonly List<IIfcObjectDefinition> _deletionRoots = new List<IIfcObjectDefinition>();
        private readonly Dictionary<IModel, XbimModelLoader> _loaders = new Dictionary<IModel, XbimModelLoader>();
        private Builder _builder;

        /// <summary>File units, for property and quantity values in areas and volumes.</summary>
        private readonly Units _units;
        private readonly string _author, _organization;

        public XbimInPlaceEditor(MemoryModel ifc, ISchemaInfo schema, string author = null, string organization = null)
        {
            _ifc = ifc;
            _schema = schema;
            _toMetres = ifc.ModelFactors.LengthToMetresConversionFactor;
            _byGlobalId = new Dictionary<string, IIfcRoot>(StringComparer.Ordinal);
            foreach (var entity in ifc.Instances.OfType<IIfcRoot>())
            {
                string id = entity.GlobalId;
                if (string.IsNullOrWhiteSpace(id))
                    throw new NotSupportedException($"Cannot edit in place: {entity.ExpressType.Name} #{entity.EntityLabel} has no GlobalId. Repair the source IFC and read it again.");

                if (_byGlobalId.TryGetValue(id, out var other))
                    throw new NotSupportedException($"Cannot edit in place: duplicate GlobalId '{id}' on {other.ExpressType.Name} #{other.EntityLabel} and {entity.ExpressType.Name} #{entity.EntityLabel}. Repair the source IFC and read it again.");

                _byGlobalId.Add(id, entity);
            }
            var project = ifc.Instances.FirstOrDefault<IIfcProject>();
            _units = project == null ? null : Loader(project).ReadUnits(project);
            _author = author;
            _organization = organization;
        }

        /// <summary>Writes the bodies written anew as meshes (<see cref="IfcHopperModel.MeshesOnly"/>); unchanged bodies keep their entities.</summary>
        internal bool MeshesOnly { get; set; }

        /// <summary>Creates new entities in the schema of the file, downgrading what it does not support (see <see cref="Warnings"/>).</summary>
        private Builder Builder => _builder ?? (_builder = new Builder(_ifc, _schema, 1.0 / _toMetres, _byGlobalId.Keys, _units)
        {
            MeshesOnly = MeshesOnly,
            Author = _author,
            Organization = _organization,
            Existing = id => _byGlobalId.TryGetValue(id, out var entity) ? entity : null,
            ExistingSource = InFile,
        });

        /// <summary>The cached model the edited objects were read from; its entities have the labels of this copy.</summary>
        private IModel _sourceModel;

        /// <summary>This copy's entity for an entity of the source model (e.g. a material, which has no GlobalId); null for other sources.</summary>
        private IPersistEntity InFile(object source) =>
            source is IPersistEntity entity && entity.Model == _sourceModel ? _ifc.Instances[entity.EntityLabel] : null;

        private readonly List<string> _warnings = new List<string>();

        /// <summary>What was downgraded or not saved because the schema of the file does not support it, and edits that were not applied.</summary>
        public IReadOnlyList<string> Warnings => _warnings.Concat(_builder?.Warnings ?? new List<string>()).ToList();

        private readonly List<string> _remarks = new List<string>();

        /// <summary>Status notes about the edit, e.g. what deleting objects removed.</summary>
        public IReadOnlyList<string> Remarks => _remarks;

        /// <param name="types">Edited types of the model (Apply Edits); edited types of loaded elements are applied as well.</param>
        /// <param name="materials">Edited materials of the model (Apply Edits); edited materials of loaded elements and of edited types are applied as well.</param>
        public void Apply(Project project, IEnumerable<ElementType> types = null, IEnumerable<MaterialDefinition> materials = null)
        {
            var entity = Find(project) as IIfcProject ?? throw new InvalidOperationException("The project was not found in its source file.");
            _sourceModel = (project.Source as IPersistEntity)?.Model;
            var baseline = Loader(project.Source as IIfcProject ?? entity).LoadProject(project.Source as IIfcProject ?? entity);

            ApplyRoot(project, entity, baseline);
            if (project.PropertySetsLoaded) ApplyPropertySets(project, entity, baseline);
            if (project.ClassificationsLoaded) ApplyClassifications(project, entity, baseline);
            if (project.Units != null) CheckUnits(project.Units, baseline.Units);
            if (project.ContextsLoaded) ApplyContexts(project, entity, baseline.Contexts);
            if (!SameGeoreference(project.Georeference, baseline.Georeference)) ReplaceGeoreference(project, entity);

            // Types first, so new and changed instances map the edited representation maps.
            var elements = LoadedDescendants(project).OfType<Element>().ToList();
            var editedTypes = (types ?? Enumerable.Empty<ElementType>()).Concat(elements.Select(e => e.Type).Where(t => t != null && t.Edited)).ToList();
            ApplyTypes(editedTypes);
            var usedMaterials = elements.Where(e => e.MaterialLoaded).Select(e => e.OwnMaterial).Concat(editedTypes.Where(t => t.MaterialLoaded).Select(t => t.Material));
            ApplyMaterialEdits((materials ?? Enumerable.Empty<MaterialDefinition>()).Concat(usedMaterials).Where(m => m != null && m.Edited));
            var unmapped = project.Translation == null || SamePlacement(project.Translation, Placement.World) ? null : UnmappedProducts(entity);
            DeleteMissingAlignments(project, entity);
            ApplyChildren(project, entity, new Scope(null, Placement.World, Placement.World, null));
            DeleteSubtrees(_deletionRoots);
            _deletionRoots.Clear();
            if (unmapped != null) MoveUnmapped(unmapped, project.Translation);
            _builder?.FinishTypes();
            _builder?.FinishMaterials();
            _builder?.FinishClassifications();
            _builder?.FinishOpenings();
            _builder?.FinishPositions(_unlinked, Delete);
            DeleteDetachedMetadata();
            DeleteReleased();
        }

        private IIfcRoot Find(ModelObject obj) =>
            obj.GlobalId != null && _byGlobalId.TryGetValue(obj.GlobalId, out var entity) ? entity : null;

        /// <summary>Loader of the model a baseline entity belongs to (the cached source, or this copy for objects without a source).</summary>
        private XbimModelLoader Loader(IPersistEntity entity)
        {
            if (!_loaders.TryGetValue(entity.Model, out var loader))
                _loaders[entity.Model] = loader = new XbimModelLoader(entity.Model, _schema);
            return loader;
        }

        /// <summary>Parent of objects being applied: its entity and its world placement before and after the edits.</summary>
        private sealed class Scope
        {
            private readonly IIfcProduct _entity;

            public Placement OldWorld { get; }
            public Placement NewWorld { get; }

            /// <summary>World placement in the edited model. The new one differs from it when the object follows an alignment that was edited too.</summary>
            public Placement Wanted { get; }

            /// <summary>World placement of the enclosing building after the edits; null outside buildings.</summary>
            public Placement ElevationBase { get; }

            public Scope(IIfcProduct entity, Placement oldWorld, Placement newWorld, Placement elevationBase, Placement wanted = null)
            {
                _entity = entity;
                OldWorld = oldWorld;
                NewWorld = newWorld;
                ElevationBase = elevationBase;
                Wanted = wanted ?? newWorld;
            }

            /// <summary>Frame for new children (IFC4X3 files only).</summary>
            public Frame Frame => _entity == null ? Frame.Root : new Frame(_entity.ObjectPlacement, NewWorld, ElevationBase);
        }
    }
}
