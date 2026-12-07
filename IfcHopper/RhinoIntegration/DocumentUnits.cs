using System;
using System.Linq;
using Grasshopper;
using Grasshopper.Kernel;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Rhino;
using Rhino.Geometry;

using IfcHopper.Components;

namespace IfcHopper
{
    /// <summary>Converts between the Rhino document units and the Core model (metres).</summary>
    internal readonly struct DocumentUnits
    {
        public RhinoDoc Document { get; }
        public UnitSystem System { get; }
        public double MetresPerUnit { get; }
        public double ToleranceMetres { get; }

        private DocumentUnits(RhinoDoc doc)
        {
            Document = doc;
            System = doc?.ModelUnitSystem ?? UnitSystem.Meters;
            MetresPerUnit = RhinoMath.UnitScale(System, UnitSystem.Meters);
            ToleranceMetres = (doc?.ModelAbsoluteTolerance ?? 0.001) * MetresPerUnit;
        }

        public static DocumentUnits For(IGH_DocumentObject owner)
        {
            var definition = owner?.OnPingDocument();
            var units = ForDocument(definition);
            if (owner is IfcComponent component && definition != null)
                ElementPreviews.TrackUnits(component, definition, units);
            return units;
        }

        /// <summary>IFC length unit of the Rhino document; metres with a warning when IFC has no matching unit.</summary>
        internal static UnitDefinition DocumentLength(GH_Component component)
        {
            var units = DocumentUnits.For(component);
            var unit = units.LengthUnit;
            if (unit != null) return unit;
            component.AddRuntimeMessage(GH_RuntimeMessageLevel.Warning, $"Rhino units ({units.System}) have no IFC equivalent; metres are used.");
            return new Units().Length;
        }

        public static DocumentUnits ForDocument(GH_Document definition)
        {
            if (!string.IsNullOrEmpty(definition?.FilePath))
            {
                var associated = Instances.DocumentAssociationServer.GetRhinoAssociations(definition.FilePath);
                if (associated != null && associated.Any())
                {
                    var match = RhinoDoc.OpenDocuments(true).FirstOrDefault(doc => associated.Any(path =>
                        string.Equals(path, doc.Path, StringComparison.OrdinalIgnoreCase)));
                    if (match != null) return ForRhino(match);
                }
            }
            return Fallback;
        }

        public static DocumentUnits ForRhino(RhinoDoc document) => new DocumentUnits(document);

        /// <summary>Unassociated definitions and document-free calls use active Rhino units, or metres without an active Rhino document.</summary>
        public static DocumentUnits Fallback => ForRhino(RhinoDoc.ActiveDoc);

        public double ToMetres(double value) => value * MetresPerUnit;
        public double FromMetres(double value) => value / MetresPerUnit;
        public double ToSi(double value, int dimension) => UnitScale.ToSi(value, MetresPerUnit, dimension);
        public double FromSi(double value, int dimension) => UnitScale.FromSi(value, MetresPerUnit, dimension);

        public Placement ToPlacement(Plane plane) => new Placement(
            new[] { plane.OriginX * MetresPerUnit, plane.OriginY * MetresPerUnit, plane.OriginZ * MetresPerUnit },
            new[] { plane.XAxis.X, plane.XAxis.Y, plane.XAxis.Z },
            new[] { plane.ZAxis.X, plane.ZAxis.Y, plane.ZAxis.Z });

        public Plane ToPlane(Placement placement)
        {
            var scale = 1.0 / MetresPerUnit;
            var point = placement.Origin;
            var x = placement.XAxis;
            var y = placement.YAxis;
            return new Plane(new Point3d(point[0] * scale, point[1] * scale, point[2] * scale),
                new Vector3d(x[0], x[1], x[2]), new Vector3d(y[0], y[1], y[2]));
        }

        public UnitDefinition LengthUnit => Units.FromFactor(UnitKind.Length, MetresPerUnit);

        /// <summary>Rhino unit system of an IFC length unit, or null when Rhino has no matching unit.</summary>
        public static UnitSystem? ToRhino(UnitDefinition length)
        {
            foreach (var system in new[] { UnitSystem.Millimeters, UnitSystem.Centimeters, UnitSystem.Decimeters, UnitSystem.Meters, UnitSystem.Kilometers, UnitSystem.Inches, UnitSystem.Feet })
                if (Units.FromFactor(UnitKind.Length, RhinoMath.UnitScale(system, UnitSystem.Meters)) == length) return system;
            return null;
        }
    }
}
