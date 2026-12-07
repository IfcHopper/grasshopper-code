using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Linq.Expressions;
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
        /// <summary>Writes the object's own property and quantity sets; sets from its type are not written.</summary>
        internal void AddPropertySets(ModelObject source, IIfcObjectDefinition entity, ICollection<string> skipped = null)
        {
            foreach (var set in source.PropertySets.Where(s => !s.FromType && (skipped == null || !skipped.Contains(s.Name))))
                DefineBy(entity, NewPropertySet(set, entity, NewItems(set)));
        }

        /// <summary>New properties or quantities of a set.</summary>
        internal IEnumerable<IPersistEntity> NewItems(PropertySetDefinition set) =>
            set is QuantitySet quantities ? quantities.Quantities.Select(NewQuantity) : ((PropertySet)set).Properties.Select(NewProperty).Cast<IPersistEntity>();

        /// <summary>New set holding <paramref name="items"/> (properties or quantities); its id is derived from the object it is written for.</summary>
        internal IIfcPropertySetDefinition NewPropertySet(PropertySetDefinition set, IIfcRoot owner, IEnumerable<IPersistEntity> items, string globalId = null)
        {
            IIfcPropertySetDefinition entity;
            if (set is QuantitySet quantities)
            {
                var quantitySet = New<IIfcElementQuantity>(q => q.Quantities.AddRange(items.Cast<IIfcPhysicalQuantity>()));
                if (quantities.MethodOfMeasurement != null) quantitySet.MethodOfMeasurement = quantities.MethodOfMeasurement;
                entity = quantitySet;
            }
            else entity = New<IIfcPropertySet>(p => p.HasProperties.AddRange(items.Cast<IIfcProperty>()));

            entity.GlobalId = Register(globalId ?? GlobalIds.FromSeed(owner.GlobalId + "/pset/" + set.Name), set.Name);
            entity.OwnerHistory = OwnerHistory();
            entity.Name = set.Name;
            if (set.Description != null) entity.Description = set.Description;
            return entity;
        }

        internal void DefineBy(IIfcObjectDefinition obj, IIfcPropertySetDefinition set) =>
            New<IIfcRelDefinesByProperties>(r =>
            {
                SetRelation(r, set, "defines");
                r.RelatingPropertyDefinition = set;
                r.RelatedObjects.Add(obj);
            });

        internal IIfcProperty NewProperty(Property property)
        {
            switch (property.Kind)
            {
                case PropertyKind.Single:
                    var single = New<IIfcPropertySingleValue>(p => SetProperty(p, property.Name, property.Description));
                    SetValue(single, "NominalValue", NewValue(property.ValueType, property.Value, true));
                    return single;
                case PropertyKind.Enumerated:
                    var enumerated = New<IIfcPropertyEnumeratedValue>(p => SetProperty(p, property.Name, property.Description));
                    var values = (property.Value as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();
                    foreach (var value in values.Select(v => NewValue(property.ValueType, v, true)).Where(v => v != null))
                        AddValue(enumerated, "EnumerationValues", value);
                    return enumerated;
                case PropertyKind.List:
                    var list = New<IIfcPropertyListValue>(p => SetProperty(p, property.Name, property.Description));
                    foreach (var value in ((property.Value as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>()).Select(v => NewValue(property.ValueType, v, true)).Where(v => v != null))
                        AddValue(list, "ListValues", value);
                    return list;
                case PropertyKind.Bounded:
                    var bounds = property.Value as BoundedValue ?? new BoundedValue(null, null);
                    var bounded = New<IIfcPropertyBoundedValue>(p => SetProperty(p, property.Name, property.Description));
                    SetValue(bounded, "LowerBoundValue", NewValue(property.ValueType, bounds.Lower, true));
                    SetValue(bounded, "UpperBoundValue", NewValue(property.ValueType, bounds.Upper, true));
                    if (bounds.SetPoint != null)
                    {
                        if (bounded.GetType().GetProperty("SetPointValue") != null) SetValue(bounded, "SetPointValue", NewValue(property.ValueType, bounds.SetPoint, true));
                        else Warn($"Set points of bounded properties are not saved ({SchemaName} has none).");
                    }
                    return bounded;
                case PropertyKind.Table:
                    var rows = property.Value as TableValue ?? new TableValue(Enumerable.Empty<object>(), Enumerable.Empty<object>(), null);
                    var table = New<IIfcPropertyTableValue>(p => SetProperty(p, property.Name, property.Description));
                    foreach (var value in rows.DefiningValues.Select(v => NewValue(rows.DefiningValueType, v, true))) AddValue(table, "DefiningValues", value);
                    foreach (var value in rows.DefinedValues.Select(v => NewValue(property.ValueType, v, true))) AddValue(table, "DefinedValues", value);
                    return table;
                case PropertyKind.Complex:
                    var nested = ((property.Value as IEnumerable<Property>) ?? Enumerable.Empty<Property>()).Select(NewProperty).ToList();
                    return New<IIfcComplexProperty>(p =>
                    {
                        SetProperty(p, property.Name, property.Description);
                        p.UsageName = property.UsageName ?? property.Name;
                        p.HasProperties.AddRange(nested);
                    });
                default:
                    throw new NotSupportedException($"'{property.Name}' is a {property.Kind.ToString().ToLowerInvariant()} property; these can be read but not written.");
            }
        }

        /// <summary>A single value property written as given, without unit conversion.</summary>
        private IIfcProperty NewRawProperty(string name, string valueType, object value)
        {
            var property = New<IIfcPropertySingleValue>(p => SetProperty(p, name, null));
            SetValue(property, "NominalValue", NewValue(valueType, value, false));
            return property;
        }

        private static void SetProperty(IIfcProperty entity, string name, string description)
        {
            entity.Name = name;
            // Written to Specification in IFC4X3, which renamed IfcProperty.Description.
            if (description != null) entity.Description = description;
        }

        private static readonly ConcurrentDictionary<Assembly, Dictionary<string, Type>> SchemaValueTypes =
            new ConcurrentDictionary<Assembly, Dictionary<string, Type>>();
        private static readonly ConcurrentDictionary<Type, (Type Underlying, Func<object, object> Construct)> ValueConstructors =
            new ConcurrentDictionary<Type, (Type, Func<object, object>)>();
        private static readonly ConcurrentDictionary<(Type Type, string Name), PropertyInfo> WriteProperties =
            new ConcurrentDictionary<(Type, string), PropertyInfo>();
        private static readonly ConcurrentDictionary<Type, MethodInfo> AddMethods = new ConcurrentDictionary<Type, MethodInfo>();
        private static readonly ConcurrentDictionary<Type, Dictionary<string, object>> EnumValues =
            new ConcurrentDictionary<Type, Dictionary<string, object>>();

        /// <summary>Simple value types of this schema by name, e.g. "IfcLabel".</summary>
        private static Dictionary<string, Type> ValueTypes(IModel ifc) =>
            SchemaValueTypes.GetOrAdd(ifc.Metadata.Types().First().Type.Assembly, assembly => assembly.GetTypes()
                .Where(t => t.IsValueType && typeof(IExpressValueType).IsAssignableFrom(t))
                .GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First()));

        private static PropertyInfo WriteProperty(object entity, string name) =>
            WriteProperties.GetOrAdd((entity.GetType(), name), key => key.Type.GetProperty(key.Name));

        /// <summary>
        /// A value of this schema's struct for <paramref name="valueType"/>; types the schema lacks are written as their base type
        /// (IfcLabel, IfcReal, IfcInteger, IfcBoolean or IfcLogical). Lengths, areas and volumes are converted from metres, m² and m³
        /// to the file units when <paramref name="convertUnits"/>.
        /// </summary>
        private object NewValue(string valueType, object value, bool convertUnits)
        {
            if (value == null) return null;
            if (valueType == null || !_valueTypes.TryGetValue(valueType, out var type))
            {
                var fallback = BaseType(_schemaInfo.GetValueKind(valueType) ?? KindOf(value));
                if (valueType != null) Warn($"{valueType} values are written as {fallback} ({SchemaName} has no {valueType}).");
                type = _valueTypes[fallback];
            }

            var (underlying, construct) = ValueConstructors.GetOrAdd(type, valueTypeClass =>
            {
                var storage = ((IExpressValueType)Activator.CreateInstance(valueTypeClass)).UnderlyingSystemType;
                var ctor = valueTypeClass.GetConstructor(new[] { storage });
                if (ctor == null) return (storage, null);

                // Repeated value writes avoid ConstructorInfo.Invoke and its per-value argument array.
                var argument = Expression.Parameter(typeof(object));
                var create = Expression.New(ctor, Expression.Convert(argument, storage));
                return (storage, Expression.Lambda<Func<object, object>>(Expression.Convert(create, typeof(object)), argument).Compile());
            });
            if (construct == null) throw new NotSupportedException($"{type.Name} values cannot be written.");
            var target = Nullable.GetUnderlyingType(underlying) ?? underlying;
            object converted;
            if (target == typeof(string)) converted = Property.ValueText(value);
            else if (target == typeof(bool)) converted = value is bool b ? b : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
            else if (target == typeof(double))
            {
                // Same rule as PropertySet.Convert: text never reads a comma as a thousands separator.
                var number = value is string text ? double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture) : Convert.ToDouble(value, CultureInfo.InvariantCulture);
                var dimension = convertUnits ? Units.MeasureDimension(valueType) : 0;
                converted = dimension == 0 ? number : number * FromSi(dimension);
            }
            else converted = Convert.ChangeType(value, target, CultureInfo.InvariantCulture);

            return construct(converted);
        }

        private static ValueKind KindOf(object value) =>
            value is bool ? ValueKind.Boolean : value is long || value is int ? ValueKind.Integer : value is double ? ValueKind.Real : ValueKind.Text;

        private static string BaseType(ValueKind kind)
        {
            switch (kind)
            {
                case ValueKind.Boolean: return "IfcBoolean";
                case ValueKind.Logical: return "IfcLogical";
                case ValueKind.Integer: return "IfcInteger";
                case ValueKind.Real: return "IfcReal";
                default: return "IfcLabel";
            }
        }

        /// <summary>Sets a value attribute of the entity's own class, which takes this schema's value structs.</summary>
        private static void SetValue(object entity, string property, object value) => WriteProperty(entity, property).SetValue(entity, value);

        private static void AddValue(object entity, string property, object value)
        {
            var list = WriteProperty(entity, property).GetValue(entity);
            var add = AddMethods.GetOrAdd(list.GetType(), type => type.GetMethods().First(m => m.Name == "Add" && m.GetParameters().Length == 1));
            add.Invoke(list, new[] { value });
        }

        internal IIfcPhysicalQuantity NewQuantity(Quantity quantity)
        {
            var value = quantity.Value * FromSi(Quantity.Dimension(quantity.Kind));
            IIfcPhysicalSimpleQuantity entity;
            switch (quantity.Kind)
            {
                case QuantityKind.Length: entity = New<IIfcQuantityLength>(q => q.LengthValue = new IfcLengthMeasure(value)); break;
                case QuantityKind.Area: entity = New<IIfcQuantityArea>(q => q.AreaValue = new IfcAreaMeasure(value)); break;
                case QuantityKind.Volume: entity = New<IIfcQuantityVolume>(q => q.VolumeValue = new IfcVolumeMeasure(value)); break;
                case QuantityKind.Count: entity = New<IIfcQuantityCount>(q => q.CountValue = new IfcCountMeasure(value)); break;
                case QuantityKind.Weight: entity = New<IIfcQuantityWeight>(q => q.WeightValue = new IfcMassMeasure(value)); break;
                case QuantityKind.Time: entity = New<IIfcQuantityTime>(q => q.TimeValue = new IfcTimeMeasure(value)); break;
                default:
                    if (ExpressType("IfcQuantityNumber") != null)
                    {
                        entity = New<IIfcPhysicalSimpleQuantity>("IfcQuantityNumber");
                        SetValue(entity, "NumberValue", NewValue("IfcNumericMeasure", value, false));
                    }
                    else
                    {
                        Warn($"Number quantities are written as count quantities ({SchemaName} has no IfcQuantityNumber).");
                        entity = New<IIfcQuantityCount>(q => q.CountValue = new IfcCountMeasure(value));
                    }
                    break;
            }
            entity.Name = quantity.Name;
            if (quantity.Description != null) entity.Description = quantity.Description;
            if (quantity.Formula != null)
            {
                var formula = entity.GetType().GetProperty("Formula");
                if (formula != null) formula.SetValue(entity, NewValue("IfcLabel", quantity.Formula, false));
                else Warn($"Quantity formulas are not saved ({SchemaName} has none).");
            }
            return entity;
        }

        /// <summary>Factor from metres, m² or m³ (dimension 1 to 3) to the file units; 1 for other dimensions.</summary>
        private double FromSi(int dimension) => dimension == 1 ? _fromMetres : 1.0 / _units.ToSi(dimension);
    }
}
