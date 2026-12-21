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
        /// <summary>
        /// Writes <paramref name="child"/> with its subtree; throws when <paramref name="parent"/> does not accept it.
        /// The caller relates it to the parent (<see cref="AddChildren"/>). Null, with a warning, for an alignment that cannot be written.
        /// </summary>
        internal IIfcObjectDefinition AddChild(ModelObject parent, ModelObject child, Frame frame)
        {
            var error = SpatialRules.Check(parent, child);
            if (error != null) throw new ArgumentException(error);
            child.CheckPlacement();
            if (child is Alignment alignment) return AddAlignment(parent, alignment, frame);

            IIfcProduct entity;
            Frame childFrame;
            switch (child)
            {
                case Site site:
                    entity = NewSpatial<IIfcSite>("IfcSite", site, frame, site.Placement ?? frame.World);
                    childFrame = new Frame(entity.ObjectPlacement, site.Placement ?? frame.World);
                    break;
                case Facility facility:
                    {
                        var world = facility.Placement ?? frame.World;
                        entity = NewFacility(facility, frame, world);
                        childFrame = facility.Type == FacilityType.Building
                            ? new Frame(entity.ObjectPlacement, world, world)
                            : new Frame(entity.ObjectPlacement, world, frame.ElevationBase);
                        break;
                    }
                case Storey storey:
                    {
                        var world = (frame.ElevationBase ?? frame.World).Compose(Placement.Translation(0, 0, storey.Elevation));
                        var ifcStorey = NewSpatial<IIfcBuildingStorey>("IfcBuildingStorey", storey, frame, world);
                        ifcStorey.Elevation = storey.Elevation * _fromMetres;
                        entity = ifcStorey;
                        childFrame = new Frame(ifcStorey.ObjectPlacement, world, frame.ElevationBase);
                        break;
                    }
                case FacilityPart part:
                    entity = AddPart(part, frame);
                    childFrame = new Frame(entity.ObjectPlacement, part.Placement ?? frame.World, frame.ElevationBase);
                    break;
                case Space space:
                    {
                        var world = space.Placement ?? frame.World;
                        var ifcSpace = NewSpatial<IIfcSpace>("IfcSpace", space, frame, world);
                        // IFC2X3 spaces have a mandatory InteriorOrExteriorSpace and no PredefinedType.
                        SetEnum(ifcSpace, "InteriorOrExteriorSpace", "NOTDEFINED");
                        SetPredefinedType(ifcSpace, space, "IfcSpace");
                        entity = ifcSpace;
                        childFrame = new Frame(ifcSpace.ObjectPlacement, world, frame.ElevationBase);
                        break;
                    }
                case Element element:
                    entity = AddElement(element, frame);
                    childFrame = new Frame(entity.ObjectPlacement, element.Placement ?? frame.World, frame.ElevationBase);
                    AddOpenings(element, (IIfcElement)entity, childFrame);
                    break;
                default:
                    throw new ArgumentException($"Unsupported object '{child.Name}' ({child.GetType().Name}).");
            }
            AddPropertySets(child, entity);
            Classify(entity, child.Classifications);
            AddChildren(child, entity, childFrame);
            if (child is IReferencesAlignments referencing) AddAlignmentReferences((IIfcSpatialElement)entity, referencing);
            return entity;
        }

        /// <summary>Writes the children of <paramref name="parent"/>: aggregated, except elements in spatial objects, which are contained.</summary>
        internal void AddChildren(ModelObject parent, IIfcObjectDefinition entity, Frame frame)
        {
            var created = AlignmentsFirst(parent.Children).Select(c => AddChild(parent, c, frame)).Where(c => c != null).ToList();
            if (entity is IIfcSpatialElement spatial)
            {
                Aggregate(entity, created.Where(c => !(c is IIfcElement)));
                var elements = created.OfType<IIfcElement>().ToList();
                if (elements.Count > 0) Contain(spatial, elements);
            }
            else Aggregate(entity, created);
        }

        /// <summary>Alignments come first, since the placements of other objects can refer to them.</summary>
        internal static IEnumerable<T> AlignmentsFirst<T>(IEnumerable<T> children) where T : ModelObject => children.OrderBy(c => c is Alignment ? 0 : 1);

        /// <summary>The facility class in IFC4X3; an IfcBuilding with the class in ObjectType in schemas without facilities.</summary>
        private IIfcSpatialStructureElement NewFacility(Facility facility, Frame parent, Placement world)
        {
            if (facility.Type == FacilityType.Building || _schema == IfcSchema.Ifc4x3)
            {
                var entity = NewSpatial<IIfcSpatialStructureElement>(facility.IfcClass, facility, parent, world);
                if (facility.HasPredefinedType) SetPredefinedType(entity, facility, facility.IfcClass);
                return entity;
            }
            Warn($"{facility.IfcClass} is written as IfcBuilding with the class in ObjectType ({SchemaName} has no {facility.IfcClass}).");
            var building = NewSpatial<IIfcBuilding>("IfcBuilding", facility, parent, world);
            building.ObjectType = Downgraded(facility.IfcClass, facility);
            return building;
        }

        /// <summary>The facility part class in IFC4X3; an IfcBuildingStorey with the class in ObjectType in schemas without facility parts.</summary>
        private IIfcSpatialStructureElement AddPart(FacilityPart part, Frame parent)
        {
            var world = part.Placement ?? parent.World;
            if (_schema == IfcSchema.Ifc4x3)
            {
                var entity = NewSpatial<IIfcSpatialStructureElement>(part.IfcClass, part, parent, world);
                SetPredefinedType(entity, part, part.IfcClass);
                SetEnum(entity, "UsageType", part.Usage.ToString());
                return entity;
            }
            Warn($"{part.IfcClass} is written as IfcBuildingStorey with the class in ObjectType; its usage is not saved ({SchemaName} has no facility parts).");
            var storey = NewSpatial<IIfcBuildingStorey>("IfcBuildingStorey", part, parent, world);
            storey.ObjectType = Downgraded(part.IfcClass, part);
            return storey;
        }

        /// <summary>Object type of a downgraded object: its IFC class, with its type after a dot.</summary>
        private static string Downgraded(string ifcClass, TypedModelObject source)
        {
            var type = source.HasPredefinedType ? (source.PredefinedType == TypedModelObject.UserDefined ? source.ObjectType : source.PredefinedType) : null;
            return type == null ? ifcClass : $"{ifcClass}.{type}";
        }

        /// <summary>
        /// Sets PredefinedType and ObjectType. A predefined type the entity does not have in this schema is written as USERDEFINED
        /// (where the entity has a PredefinedType) with the value as ObjectType, with a warning. Entities without a PredefinedType
        /// in this schema (e.g. IFC2X3 walls) keep the type in ObjectType, where <see cref="XbimModelLoader"/> reads it.
        /// </summary>
        /// <remarks>Sets values only: the in-place editor clears both attributes before calling this on an existing entity.</remarks>
        internal void SetPredefinedType(IIfcObject entity, TypedModelObject source, string ifcClass)
        {
            if (source.PredefinedType != null && source.PredefinedType != TypedModelObject.UserDefined && !SetEnum(entity, "PredefinedType", source.PredefinedType))
            {
                Warn($"{ifcClass} predefined type {source.PredefinedType} is written as object type ({SchemaName} has no such value).");
                SetEnum(entity, "PredefinedType", TypedModelObject.UserDefined);
                entity.ObjectType = source.PredefinedType;
                return;
            }
            if (source.PredefinedType == TypedModelObject.UserDefined) SetEnum(entity, "PredefinedType", TypedModelObject.UserDefined);
            if (source.ObjectType != null) entity.ObjectType = source.ObjectType;
        }

        /// <summary>
        /// Sets an enum attribute of the entity's own class by value name (ignoring case). Returns false when the class has no such
        /// attribute or value in this schema; xBIM's interfaces would drop or misplace the value silently.
        /// </summary>
        internal static bool SetEnum(object entity, string property, string value)
        {
            var info = WriteProperty(entity, property);
            if (info == null || !info.CanWrite) return false;
            var enumType = Nullable.GetUnderlyingType(info.PropertyType) ?? info.PropertyType;
            if (!enumType.IsEnum) return false;
            if (value == null)
            {
                info.SetValue(entity, null);
                return true;
            }
            var values = EnumValues.GetOrAdd(enumType, type => Enum.GetNames(type)
                .ToDictionary(name => name, name => Enum.Parse(type, name), StringComparer.OrdinalIgnoreCase));
            if (!values.TryGetValue(value, out var parsed)) return false;
            info.SetValue(entity, parsed);
            return true;
        }

        /// <summary>New containment relationship; its id is derived from the structure.</summary>
        internal void Contain(IIfcSpatialElement structure, IEnumerable<IIfcProduct> elements) =>
            New<IIfcRelContainedInSpatialStructure>(r =>
            {
                SetRelation(r, structure, "contains");
                r.RelatingStructure = structure;
                r.RelatedElements.AddRange(elements);
            });

        internal void Aggregate(IIfcObjectDefinition parent, IEnumerable<IIfcObjectDefinition> children)
        {
            var related = children.ToList();
            if (related.Count == 0) return;

            New<IIfcRelAggregates>(r =>
            {
                SetRelation(r, parent, "aggregates");
                r.RelatingObject = parent;
                r.RelatedObjects.AddRange(related);
            });
        }

        private T NewSpatial<T>(string ifcClass, ModelObject source, Frame parent, Placement world) where T : class, IIfcSpatialStructureElement =>
            New<T>(ifcClass, s =>
            {
                SetRoot(s, source);
                s.CompositionType = IfcElementCompositionEnum.ELEMENT;
                s.ObjectPlacement = NewPlacement(parent, world);
            });
    }
}
