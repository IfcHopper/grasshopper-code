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
        public void AddProject(Project project)
        {
            var units = project.Units ?? new Units();
            _fromMetres = 1.0 / units.Length.ToSi;
            _units = units;

            var ifcProject = New<IIfcProject>(p => SetRoot(p, project));
            ifcProject.UnitsInContext = NewUnits(units);
            var contexts = project.Contexts.Count > 0 ? project.Contexts : new List<RepresentationContext> { new RepresentationContext() };
            var ifcContexts = contexts.Select(AddContext).ToList();
            ifcProject.RepresentationContexts.AddRange(ifcContexts);
            if (project.Georeference != null)
                AddGeoreference(project.Georeference, ifcProject, ifcContexts.First(c => Dimension(c) == 3), units);

            // The georeference is written above, also when it was read from IFC2X3 property sets.
            AddPropertySets(project, ifcProject, project.Georeference == null ? null : new[] { MapConversionSet, ProjectedCrsSet });
            Classify(ifcProject, project.Classifications);
            AddChildren(project, ifcProject, Frame.Root);
            FinishTypes();
            FinishMaterials();
            FinishClassifications();
            FinishOpenings();
            FinishPositions(new int[0], _ => { });
        }

        internal IIfcGeometricRepresentationContext AddContext(RepresentationContext context)
        {
            var ifcContext = New<IIfcGeometricRepresentationContext>(c =>
            {
                c.ContextType = context.ContextType;
                c.CoordinateSpaceDimension = new global::Xbim.Ifc4.GeometryResource.IfcDimensionCount(context.Dimension);
                c.Precision = context.Precision * _fromMetres;
                c.WorldCoordinateSystem = context.Dimension == 2 ? (IIfcAxis2Placement)NewAxis2D() : NewAxis(Placement.World);
                if (context.TrueNorth != null) c.TrueNorth = NewDirection(context.TrueNorth);
            });

            foreach (var sub in context.SubContexts)
            {
                New<IIfcGeometricRepresentationSubContext>(s =>
                {
                    s.ContextIdentifier = sub.Identifier;
                    s.ContextType = context.ContextType;
                    s.ParentContext = ifcContext;
                    s.TargetView = (IfcGeometricProjectionEnum)Enum.Parse(typeof(IfcGeometricProjectionEnum), sub.TargetView);
                    if (sub.UserDefinedTargetView != null) s.UserDefinedTargetView = sub.UserDefinedTargetView;
                    if (sub.TargetScale.HasValue) s.TargetScale = new IfcPositiveRatioMeasure(sub.TargetScale.Value);
                });
            }
            return ifcContext;
        }

        private static int Dimension(IIfcGeometricRepresentationContext context) => Convert.ToInt32(context.CoordinateSpaceDimension.Value);

        private IIfcAxis2Placement2D NewAxis2D() => New<IIfcAxis2Placement2D>(a => a.Location = NewPoint(new[] { 0.0, 0.0 }));

        /// <summary>
        /// Georeference of the model context: an IfcMapConversion to an IfcProjectedCRS in metres, or in IFC2X3 (which has neither)
        /// the ePSet_MapConversion and ePSet_ProjectedCRS property sets on the project.
        /// IFC scale converts model length units to map units, so the file length unit is folded into it.
        /// </summary>
        internal void AddGeoreference(Georeference georeference, IIfcProject project, IIfcGeometricRepresentationContext context, Units units, bool replacement = false)
        {
            var scale = georeference.Scale * units.Length.ToSi;
            if (_schema == IfcSchema.Ifc2x3)
            {
                Warn("The georeference is written as the ePSet_MapConversion and ePSet_ProjectedCRS property sets of the project (IFC2X3 has no IfcMapConversion).");
                var conversion = new List<IPersistEntity>
                {
                    NewRawProperty("Eastings", "IfcLengthMeasure", georeference.Eastings),
                    NewRawProperty("Northings", "IfcLengthMeasure", georeference.Northings),
                    NewRawProperty("OrthogonalHeight", "IfcLengthMeasure", georeference.OrthogonalHeight),
                    NewRawProperty("XAxisAbscissa", "IfcReal", georeference.XAxisAbscissa),
                    NewRawProperty("XAxisOrdinate", "IfcReal", georeference.XAxisOrdinate),
                    NewRawProperty("Scale", "IfcReal", scale),
                };
                // Replacement detaches the old georeference sets. Their seeded IDs may
                // still be reserved or shared by another object; use new identities (#19).
                DefineBy(project, NewPropertySet(new PropertySet(MapConversionSet, _schemaInfo), project, conversion, replacement ? GlobalIds.New() : null));
                var crs = new List<IPersistEntity> { NewRawProperty("Name", "IfcLabel", georeference.CrsName), NewRawProperty("MapUnit", "IfcLabel", "METRE") };
                foreach (var (name, value) in new[] { ("Description", georeference.CrsDescription), ("GeodeticDatum", georeference.GeodeticDatum),
                    ("VerticalDatum", georeference.VerticalDatum), ("MapProjection", georeference.MapProjection), ("MapZone", georeference.MapZone) })
                    if (value != null) crs.Add(NewRawProperty(name, "IfcLabel", value));
                DefineBy(project, NewPropertySet(new PropertySet(ProjectedCrsSet, _schemaInfo), project, crs, replacement ? GlobalIds.New() : null));
                return;
            }

            var ifcCrs = New<IIfcProjectedCRS>(c =>
            {
                c.Name = georeference.CrsName;
                if (georeference.CrsDescription != null) c.Description = georeference.CrsDescription;
                if (georeference.GeodeticDatum != null) c.GeodeticDatum = georeference.GeodeticDatum;
                if (georeference.VerticalDatum != null) c.VerticalDatum = georeference.VerticalDatum;
                if (georeference.MapProjection != null) c.MapProjection = georeference.MapProjection;
                if (georeference.MapZone != null) c.MapZone = georeference.MapZone;
                c.MapUnit = NewSIUnit(IfcUnitEnum.LENGTHUNIT, IfcSIUnitName.METRE, null);
            });
            New<IIfcMapConversion>(m =>
            {
                m.SourceCRS = context;
                m.TargetCRS = ifcCrs;
                m.Eastings = new IfcLengthMeasure(georeference.Eastings);
                m.Northings = new IfcLengthMeasure(georeference.Northings);
                m.OrthogonalHeight = new IfcLengthMeasure(georeference.OrthogonalHeight);
                m.XAxisAbscissa = new IfcReal(georeference.XAxisAbscissa);
                m.XAxisOrdinate = new IfcReal(georeference.XAxisOrdinate);
                if (Math.Abs(scale - 1.0) > 1e-12) m.Scale = new IfcReal(scale);
            });
        }

        /// <summary>Names of the IFC2X3 georeferencing property sets (buildingSMART Australasia convention).</summary>
        internal const string MapConversionSet = "ePSet_MapConversion";
        internal const string ProjectedCrsSet = "ePSet_ProjectedCRS";

        /// <summary>An IFC object placement with its world placement, used to place children relative to it.</summary>
        internal sealed class Frame
        {
            public static readonly Frame Root = new Frame(null, Placement.World);

            public IIfcObjectPlacement Ifc { get; }
            public Placement World { get; }

            /// <summary>World placement of the enclosing building, where storey elevations are measured; null outside buildings.</summary>
            public Placement ElevationBase { get; }

            public Frame(IIfcObjectPlacement ifc, Placement world, Placement elevationBase = null)
            {
                Ifc = ifc;
                // Children without a placement take over this one, but not its link to an alignment.
                World = world.WithLinear(null);
                ElevationBase = elevationBase;
            }
        }

        private IIfcUnitAssignment NewUnits(Units units) =>
            New<IIfcUnitAssignment>(u =>
            {
                u.Units.Add(NewUnit(units.Length, IfcUnitEnum.LENGTHUNIT, IfcSIUnitName.METRE, 1));
                u.Units.Add(NewUnit(units.Area, IfcUnitEnum.AREAUNIT, IfcSIUnitName.SQUARE_METRE, 2));
                u.Units.Add(NewUnit(units.Volume, IfcUnitEnum.VOLUMEUNIT, IfcSIUnitName.CUBIC_METRE, 3));
                u.Units.Add(NewUnit(units.Angle, IfcUnitEnum.PLANEANGLEUNIT, IfcSIUnitName.RADIAN, 0));
            });

        /// <summary>SI units are written with their prefix; other units as IfcConversionBasedUnit with a factor to the SI unit.</summary>
        private IIfcNamedUnit NewUnit(UnitDefinition unit, IfcUnitEnum type, IfcSIUnitName siName, int lengthExponent)
        {
            if (unit.IsSi) return NewSIUnit(type, siName, unit.SiPrefix);

            return New<IIfcConversionBasedUnit>(c =>
            {
                c.UnitType = type;
                c.Name = unit.ConversionName;
                c.Dimensions = New<IIfcDimensionalExponents>(d => d.LengthExponent = lengthExponent);
                c.ConversionFactor = New<IIfcMeasureWithUnit>(m =>
                {
                    m.ValueComponent = NewMeasure(unit.Kind, unit.ToSi);
                    m.UnitComponent = NewSIUnit(type, siName, null);
                });
            });
        }

        private static IIfcValue NewMeasure(UnitKind kind, double value)
        {
            switch (kind)
            {
                case UnitKind.Length: return new IfcLengthMeasure(value);
                case UnitKind.Area: return new IfcAreaMeasure(value);
                case UnitKind.Volume: return new IfcVolumeMeasure(value);
                default: return new IfcPlaneAngleMeasure(value);
            }
        }

        private IIfcSIUnit NewSIUnit(IfcUnitEnum type, IfcSIUnitName name, string prefix) =>
            New<IIfcSIUnit>(u =>
            {
                u.UnitType = type;
                u.Name = name;
                if (prefix != null) u.Prefix = (IfcSIPrefix)Enum.Parse(typeof(IfcSIPrefix), prefix);
            });

        private IIfcOwnerHistory _ownerHistory;

        /// <summary>Owner history of new rooted entities in IFC2X3, where it is mandatory: the file's first one, else a new one. Null in later schemas.</summary>
        private IIfcOwnerHistory OwnerHistory()
        {
            if (_schema != IfcSchema.Ifc2x3) return null;
            if (_ownerHistory != null) return _ownerHistory;
            _ownerHistory = _ifc.Instances.OfType<IIfcOwnerHistory>().FirstOrDefault();
            if (_ownerHistory != null) return _ownerHistory;

            var person = New<IIfcPerson>(p => p.FamilyName = string.IsNullOrWhiteSpace(Author) ? "Unknown" : Author);
            var organization = New<IIfcOrganization>(o => o.Name = string.IsNullOrWhiteSpace(Organization) ? "Unknown" : Organization);
            var developer = New<IIfcOrganization>(o => o.Name = XbimIfcWriter.OriginatingSystem);
            return _ownerHistory = New<IIfcOwnerHistory>(h =>
            {
                h.OwningUser = New<IIfcPersonAndOrganization>(po =>
                {
                    po.ThePerson = person;
                    po.TheOrganization = organization;
                });
                h.OwningApplication = New<IIfcApplication>(a =>
                {
                    a.ApplicationDeveloper = developer;
                    a.Version = typeof(XbimEntityBuilder).Assembly.GetName().Version?.ToString(2) ?? "1.0";
                    a.ApplicationFullName = XbimIfcWriter.OriginatingSystem;
                    a.ApplicationIdentifier = XbimIfcWriter.OriginatingSystem;
                });
                h.ChangeAction = IfcChangeActionEnum.ADDED;
                h.CreationDate = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            });
        }
    }
}
