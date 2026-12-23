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
        /// The element with its placement and body, without its parts. An instance of its type maps the type's representation maps;
        /// other elements get their own body. The type relationship is written by <see cref="FinishTypes"/>.
        /// </summary>
        private IIfcElement AddElement(Element element, Frame frame)
        {
            element.CheckPlacement();
            var world = element.Placement ?? frame.World;
            var ifcElement = NewElement(element);
            ifcElement.ObjectPlacement = NewPlacement(frame, world);
            SetAttributes(ifcElement, element.Tag, element.Attributes);
            RelateToType(ifcElement, element.Type);
            AssociateMaterial(ifcElement, element.OwnMaterial);

            var body = NewInstanceBody(element, world) ?? (element.Body.Count > 0 ? NewBodyRepresentation(element.Body, world) : null);
            var representations = (body == null ? Enumerable.Empty<IIfcRepresentation>() : new[] { body }).Concat(NewOtherRepresentations(element, world)).ToList();
            if (representations.Count > 0) ifcElement.Representation = NewShape(representations);
            return ifcElement;
        }

        private readonly Dictionary<string, IIfcElement> _elementEntities = new Dictionary<string, IIfcElement>();
        private readonly List<(IIfcElement Opening, Opening Source, Element Fill)> _fills = new List<(IIfcElement, Opening, Element)>();

        /// <summary>
        /// Writes the openings of an element placed relative to it, with their property sets and classifications, each voiding the element
        /// (IfcRelVoidsElement). Their fills are related when the elements are finished (<see cref="FinishOpenings"/>).
        /// </summary>
        internal void AddOpenings(Element host, IIfcElement entity, Frame frame)
        {
            if (!string.IsNullOrWhiteSpace(host.GlobalId)) _elementEntities[host.GlobalId] = entity;
            foreach (var opening in host.Openings) AddOpening(host, entity, opening, frame);
        }

        /// <summary>Writes one opening of <paramref name="host"/> (see <see cref="AddOpenings"/>); <paramref name="frame"/> is the host's.</summary>
        internal IIfcElement AddOpening(Element host, IIfcElement entity, Opening opening, Frame frame)
        {
            var ifcOpening = AddElement(opening, frame);
            AddPropertySets(opening, ifcOpening);
            Classify(ifcOpening, opening.Classifications);
            if (!(ifcOpening is IIfcFeatureElementSubtraction subtraction))
            {
                Warn($"Opening '{opening.Name}' is written as an element that does not void '{host.Name}' ({SchemaName} has no {opening.IfcClass}).");
                return ifcOpening;
            }
            New<IIfcRelVoidsElement>(r =>
            {
                SetRelation(r, ifcOpening, "voids");
                r.RelatingBuildingElement = entity;
                r.RelatedOpeningElement = subtraction;
            });
            foreach (var fill in opening.Fills) Fill(ifcOpening, opening, fill);
            return ifcOpening;
        }

        /// <summary>Relates an opening to an element filling it when the openings are finished (<see cref="FinishOpenings"/>).</summary>
        internal void Fill(IIfcElement opening, Opening source, Element fill)
        {
            if (opening is IIfcOpeningElement) _fills.Add((opening, source, fill));
            else Warn($"Fills of '{source.Name}' are not saved: only IfcOpeningElement can be filled.");
        }

        /// <summary>
        /// Relates the written openings to the elements filling them (IfcRelFillsElement), found by GlobalId among the written elements or,
        /// in a file being edited, the file's elements. A fill that is not part of the model is left out with a warning.
        /// </summary>
        internal void FinishOpenings()
        {
            foreach (var (opening, source, fill) in _fills)
            {
                var filling = fill.GlobalId == null ? null
                    : _elementEntities.TryGetValue(fill.GlobalId, out var written) ? written : Existing?.Invoke(fill.GlobalId) as IIfcElement;
                if (filling == null)
                {
                    Warn($"'{fill.Name}' filling opening '{source.Name}' is not saved as its fill: it is not part of the model (add it to a storey or space too).");
                    continue;
                }
                New<IIfcRelFillsElement>(r =>
                {
                    SetRelation(r, opening, "fills/" + filling.GlobalId);
                    r.RelatingOpeningElement = (IIfcOpeningElement)opening;
                    r.RelatedBuildingElement = filling;
                });
            }
            _fills.Clear();
        }

        /// <summary>Sets the tag and the class-specific attributes of an element or type.</summary>
        internal void SetAttributes(IPersistEntity entity, string tag, IReadOnlyDictionary<string, object> attributes)
        {
            if (tag != null)
            {
                if (entity is IIfcElement element) element.Tag = tag;
                else if (entity is IIfcTypeProduct type) type.Tag = tag;
            }
            foreach (var attribute in attributes) SetAttribute(entity, attribute.Key, attribute.Value);
        }

        /// <summary>
        /// Sets an attribute of the entity's own class by name (null clears an optional one), converting lengths, areas and volumes to the
        /// file units. Attributes or enumeration values the class lacks in this schema are not saved, with a warning.
        /// </summary>
        internal void SetAttribute(IPersistEntity entity, string name, object value)
        {
            var className = entity.ExpressType.Name;
            // Legacy style entities carry the corresponding type's class-specific fields.
            var contractClass = className == "IfcDoorStyle" ? "IfcDoorType" :
                className == "IfcWindowStyle" ? "IfcWindowType" : className;
            var allowed = _schemaInfo.GetAttributes(contractClass).Any(attribute => attribute.Name == name) ||
                contractClass != className && _schemaInfo.GetAttributes(className).Any(attribute => attribute.Name == name);
            var info = allowed ? WriteProperty(entity, name) : null;
            if (info == null || !info.CanWrite)
            {
                Warn($"{className}.{name} is not saved ({SchemaName} has no such attribute).");
                return;
            }
            var type = Nullable.GetUnderlyingType(info.PropertyType) ?? info.PropertyType;
            if (value == null)
            {
                if (info.PropertyType.IsValueType && Nullable.GetUnderlyingType(info.PropertyType) == null) Warn($"{className}.{name} is mandatory and cannot be removed.");
                else info.SetValue(entity, null);
            }
            else if (type.IsEnum)
            {
                if (!SetEnum(entity, name, value as string)) Warn($"{className}.{name} value {value} is not saved ({SchemaName} has no such value).");
            }
            else if (typeof(IExpressValueType).IsAssignableFrom(type)) info.SetValue(entity, NewValue(type.Name, value, true));
            // Some attributes are plain values, e.g. IfcDoorStyle.ParameterTakesPrecedence in IFC2X3.
            else info.SetValue(entity, Convert.ChangeType(value, type, CultureInfo.InvariantCulture));
        }

        /// <summary>Relates an element to the entity of its type when the types are finished (<see cref="FinishTypes"/>); nothing for null.</summary>
        internal void RelateToType(IIfcObject entity, ElementType type)
        {
            if (type != null) _typeOccurrences[TypeEntity(type)].Add(entity);
        }

        /// <summary>
        /// Body of an instance of its type: mapped items of the type's Body maps relative to the element's world placement. Null when the
        /// element is no instance, its type has no geometry, or the transform shears (with a warning).
        /// </summary>
        internal IIfcShapeRepresentation NewInstanceBody(Element element, Placement world)
        {
            if (element.Type == null || element.TypeTransform == null) return null;
            var maps = XbimGeometryReader.BodyMaps(TypeEntity(element.Type)).ToList();
            if (maps.Count == 0) return null;
            var target = NewOperator(world, element.TypeTransform);
            if (target != null) return NewMappedRepresentation(maps, target);
            Warn("Elements placing their type with a shear are written with their own geometry (IFC mapped items cannot shear).");
            return null;
        }

        /// <summary>Finds an entity of the file being edited by GlobalId; null when writing a new file.</summary>
        internal Func<string, IIfcRoot> Existing { get; set; }

        private readonly Dictionary<object, IIfcTypeProduct> _typeEntities = new Dictionary<object, IIfcTypeProduct>();
        private readonly Dictionary<IIfcTypeProduct, List<IIfcObject>> _typeOccurrences = new Dictionary<IIfcTypeProduct, List<IIfcObject>>();

        /// <summary>
        /// The entity of a type: written once per GlobalId (or per object without one); in a file being edited, the type of the file with
        /// that GlobalId is used (its edits are written by the editor).
        /// </summary>
        internal IIfcTypeProduct TypeEntity(ElementType type)
        {
            var key = string.IsNullOrWhiteSpace(type.GlobalId) ? (object)type : type.GlobalId;
            if (_typeEntities.TryGetValue(key, out var entity)) return entity;

            entity = string.IsNullOrWhiteSpace(type.GlobalId) ? null : Existing?.Invoke(type.GlobalId) as IIfcTypeProduct;
            entity = entity ?? NewType(type);
            _typeOccurrences[entity] = new List<IIfcObject>();
            return _typeEntities[key] = entity;
        }

        /// <summary>
        /// The type class in this schema with its own property sets and a Body representation map of its geometry. Door and window types
        /// are written as styles in IFC2X3; other classes the schema lacks as IfcBuildingElementProxyType with the class in ElementType.
        /// </summary>
        private IIfcTypeProduct NewType(ElementType type)
        {
            var requested = string.IsNullOrWhiteSpace(type.IfcClass) ? "IfcBuildingElementProxyType" : type.IfcClass.Trim();
            var className = _schemaInfo.FindTypeClass(requested) ?? throw new ArgumentException($"'{requested}' is not an IFC4X3 element type class.");

            IIfcTypeProduct entity;
            var style = className.Replace("Type", "Style");
            if (ExpressType(className) is Type typeClass && typeof(IIfcTypeProduct).IsAssignableFrom(typeClass))
            {
                entity = (IIfcTypeProduct)_ifc.Instances.New(typeClass);
                SetRoot(entity, type);
                SetTypePredefinedType(entity, type, className);
            }
            else if ((className == "IfcDoorType" || className == "IfcWindowType") && ExpressType(style) != null)
            {
                Warn($"{className} is written as {style} ({SchemaName} has no {className}).");
                entity = New<IIfcTypeProduct>(style, s => SetRoot(s, type));
                if (!SetEnum(entity, "OperationType", type.PredefinedType ?? "NOTDEFINED")) SetEnum(entity, "OperationType", "NOTDEFINED");
                SetEnum(entity, "ConstructionType", "NOTDEFINED");
                entity.GetType().GetProperty("ParameterTakesPrecedence")?.SetValue(entity, false);
                entity.GetType().GetProperty("Sizeable")?.SetValue(entity, false);
            }
            else
            {
                Warn($"{className} is written as IfcBuildingElementProxyType with the class in ElementType ({SchemaName} has no {className}).");
                var proxy = New<IIfcElementType>("IfcBuildingElementProxyType", p => SetRoot(p, type));
                SetEnum(proxy, "PredefinedType", TypedModelObject.UserDefined);
                proxy.ElementType = Downgraded(className, type);
                entity = proxy;
            }

            foreach (var set in type.PropertySets.Where(s => !s.FromType))
                entity.HasPropertySets.Add(NewPropertySet(set, entity, NewItems(set)));
            if (type.Body.Count > 0) entity.RepresentationMaps.Add(NewRepresentationMap(type.Body));
            AssociateMaterial(entity, type.Material);
            Classify(entity, type.Classifications);
            SetAttributes(entity, type.Tag, type.Attributes);
            return entity;
        }

        /// <summary>Body representation map of type geometry, at the type's origin.</summary>
        internal IIfcRepresentationMap NewRepresentationMap(IEnumerable<BodyItem> body) =>
            New<IIfcRepresentationMap>(m =>
            {
                m.MappingOrigin = NewAxis(Placement.World);
                m.MappedRepresentation = NewBodyRepresentation(body, Placement.World);
            });

        /// <summary>
        /// Sets PredefinedType (mandatory on most type classes, so NOTDEFINED when not set) and ElementType, which holds the user defined
        /// type. A predefined type the class does not have in this schema is written as USERDEFINED with the value as ElementType.
        /// </summary>
        /// <remarks>Sets values only: the in-place editor clears ElementType before calling this on an existing entity.</remarks>
        internal void SetTypePredefinedType(IIfcTypeProduct entity, TypedModelObject source, string className)
        {
            var userDefined = source.ObjectType;
            if (source.PredefinedType != null && source.PredefinedType != TypedModelObject.UserDefined && !SetEnum(entity, "PredefinedType", source.PredefinedType))
            {
                Warn($"{className} predefined type {source.PredefinedType} is written as element type ({SchemaName} has no such value).");
                SetEnum(entity, "PredefinedType", TypedModelObject.UserDefined);
                userDefined = source.PredefinedType;
            }
            else if (source.PredefinedType == null) SetEnum(entity, "PredefinedType", "NOTDEFINED");
            else if (source.PredefinedType == TypedModelObject.UserDefined) SetEnum(entity, "PredefinedType", TypedModelObject.UserDefined);
            if (userDefined != null && entity is IIfcElementType elementType) elementType.ElementType = userDefined;
        }

        /// <summary>Body representation mapping each of <paramref name="maps"/> with <paramref name="target"/>.</summary>
        private IIfcShapeRepresentation NewMappedRepresentation(IEnumerable<IIfcRepresentationMap> maps, IIfcCartesianTransformationOperator3D target) =>
            New<IIfcShapeRepresentation>(r =>
            {
                r.ContextOfItems = BodyContext();
                r.RepresentationIdentifier = BodyIdentifier;
                r.RepresentationType = "MappedRepresentation";
                r.Items.AddRange(maps.Select(map => New<IIfcMappedItem>(i =>
                {
                    i.MappingSource = map;
                    i.MappingTarget = target;
                })));
            });

        /// <summary>
        /// The mapping target of a type instance: <paramref name="transform"/> (type coordinates to world, metres) relative to the element's
        /// world placement, with a uniform or non-uniform scale. Null when the transform shears, which an operator cannot hold.
        /// </summary>
        private IIfcCartesianTransformationOperator3D NewOperator(Placement world, Affine transform)
        {
            double[] Local(double[] v) => world.PointToLocal(world.Origin.Zip(v, (o, c) => o + c).ToArray());
            var axes = new[] { Local(transform.X), Local(transform.Y), Local(transform.Z) };
            var scales = axes.Select(a => Math.Sqrt(a.Sum(c => c * c))).ToArray();
            if (scales.Any(s => s < 1e-12)) return null;
            var units = axes.Select((a, i) => a.Select(c => c / scales[i]).ToArray()).ToArray();
            double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
            if (Math.Abs(Dot(units[0], units[1])) > 1e-6 || Math.Abs(Dot(units[0], units[2])) > 1e-6 || Math.Abs(Dot(units[1], units[2])) > 1e-6) return null;

            var nonUniform = Math.Abs(scales[1] - scales[0]) > 1e-9 * scales[0] || Math.Abs(scales[2] - scales[0]) > 1e-9 * scales[0];
            var target = nonUniform ? New<IIfcCartesianTransformationOperator3DnonUniform>() : New<IIfcCartesianTransformationOperator3D>();
            target.LocalOrigin = NewPoint(world.PointToLocal(transform.Origin).Select(v => v * _fromMetres));
            var identity = new[] { new[] { 1.0, 0, 0 }, new[] { 0, 1.0, 0 }, new[] { 0, 0, 1.0 } };
            if (units.Where((u, i) => u.Zip(identity[i], (a, b) => Math.Abs(a - b)).Max() > 1e-12).Any())
            {
                target.Axis1 = NewDirection(units[0]);
                target.Axis2 = NewDirection(units[1]);
                target.Axis3 = NewDirection(units[2]);
            }
            if (Math.Abs(scales[0] - 1) > 1e-12) target.Scale = scales[0];
            if (target is IIfcCartesianTransformationOperator3DnonUniform scaled)
            {
                scaled.Scale2 = scales[1];
                scaled.Scale3 = scales[2];
            }
            return target;
        }

        /// <summary>Relates the written elements to their types: added to the type's relationship in a file being edited, else a new one.</summary>
        internal void FinishTypes() =>
            FinishRelationships<IIfcTypeProduct, IIfcObject, IIfcRelDefinesByType>(_typeOccurrences,
                r => r.RelatingType as IIfcTypeProduct,
                (relation, key, items) =>
                {
                    SetRelation(relation, key, "types");
                    relation.RelatingType = key;
                    relation.RelatedObjects.AddRange(items);
                },
                (relation, items) => relation.RelatedObjects.AddRange(items));

        /// <summary>The element class in this schema, or an IfcBuildingElementProxy with the class in ObjectType when the schema has no such class.</summary>
        private IIfcElement NewElement(Element element)
        {
            var requested = string.IsNullOrWhiteSpace(element.IfcClass) ? Element.DefaultIfcClass : element.IfcClass.Trim();
            var className = _schemaInfo.FindElementClass(requested)
                ?? throw new ArgumentException($"'{requested}' is not an instantiable IFC4X3 element class.");

            var type = ExpressType(className);
            if (type != null && typeof(IIfcElement).IsAssignableFrom(type))
            {
                var entity = (IIfcElement)_ifc.Instances.New(type);
                SetRoot(entity, element);
                if (element.HasPredefinedType) SetPredefinedType(entity, element, className);
                return entity;
            }

            Warn($"{className} is written as IfcBuildingElementProxy with the class in ObjectType ({SchemaName} has no {className}).");
            var proxy = New<IIfcBuildingElementProxy>(p => SetRoot(p, element));
            SetEnum(proxy, "PredefinedType", TypedModelObject.UserDefined);
            proxy.ObjectType = Downgraded(className, element);
            return proxy;
        }
    }
}
