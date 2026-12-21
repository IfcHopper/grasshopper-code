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
        internal IIfcProductDefinitionShape NewShape(IEnumerable<IIfcRepresentation> representations) =>
            New<IIfcProductDefinitionShape>(s => s.Representations.AddRange(representations));

        /// <summary>
        /// Body representation relative to the element placement: one IfcPolygonalFaceSet per mesh, or in IFC2X3 one IfcFacetedBrep per
        /// mesh (IfcFaceBasedSurfaceModels when a mesh is open).
        /// </summary>
        internal IIfcShapeRepresentation NewBodyRepresentation(IEnumerable<MeshGeometry> meshes, Placement placement)
        {
            var local = meshes.Select(m => m.Transform(placement.PointToLocal)).ToList();
            string type;
            List<IIfcRepresentationItem> items;
            if (_schema != IfcSchema.Ifc2x3)
            {
                type = "Tessellation";
                items = local.Select(m => Styled(NewFaceSet(m), m.Colour)).ToList();
            }
            else if (local.All(m => m.IsClosed))
            {
                type = "Brep";
                items = local.Select(m => Styled(New<IIfcFacetedBrep>(b => b.Outer = New<IIfcClosedShell>(s => s.CfsFaces.AddRange(NewFaces(m)))), m.Colour)).ToList();
            }
            else
            {
                type = "SurfaceModel";
                items = local.Select(m => Styled(New<IIfcFaceBasedSurfaceModel>(s =>
                    s.FbsmFaces.Add(New<IIfcConnectedFaceSet>("IfcConnectedFaceSet", f => f.CfsFaces.AddRange(NewFaces(m))))), m.Colour)).ToList();
            }
            return New<IIfcShapeRepresentation>(r =>
            {
                r.ContextOfItems = BodyContext();
                r.RepresentationIdentifier = BodyIdentifier;
                r.RepresentationType = type;
                r.Items.AddRange(items);
            });
        }

        private IIfcRepresentationItem NewFaceSet(MeshGeometry mesh)
        {
            var points = New<IIfcCartesianPointList3D>();
            for (int i = 0; i < mesh.Vertices.Count; i++)
                points.CoordList.GetAt(i).AddRange(mesh.Vertices[i].Select(v => new IfcLengthMeasure(v * _fromMetres)));

            return New<IIfcPolygonalFaceSet>(f =>
            {
                f.Coordinates = points;
                f.Closed = mesh.IsClosed;
                f.Faces.AddRange(mesh.Faces.Select(face => New<IIfcIndexedPolygonalFace>(p => p.CoordIndex.AddRange(face.Select(i => new IfcPositiveInteger(i + 1))))));
            });
        }

        /// <summary>Faces bounded by poly loops over shared points, for IFC2X3 Breps and surface models.</summary>
        private List<IIfcFace> NewFaces(MeshGeometry mesh)
        {
            var points = mesh.Vertices.Select(v => NewPoint(v.Select(c => c * _fromMetres))).ToList();
            return mesh.Faces.Select(face => New<IIfcFace>(f => f.Bounds.Add(New<IIfcFaceOuterBound>(b =>
            {
                b.Bound = New<IIfcPolyLoop>(l => l.Polygon.AddRange(face.Select(i => points[i])));
                b.Orientation = true;
            })))).ToList();
        }

        private IIfcRepresentationItem Styled(IIfcRepresentationItem item, Colour colour)
        {
            if (colour != null)
                New<IIfcStyledItem>(s =>
                {
                    s.Item = item;
                    s.Styles.Add(SurfaceStyle(colour));
                });
            return item;
        }

        private readonly Dictionary<Colour, IIfcSurfaceStyle> _surfaceStyles = new Dictionary<Colour, IIfcSurfaceStyle>();

        /// <summary>
        /// Surface style of a colour, shared by all items of that colour written by this builder. IFC2X3 shading has no transparency,
        /// so transparent colours are written as rendering styles there.
        /// </summary>
        private IIfcSurfaceStyle SurfaceStyle(Colour colour)
        {
            if (_surfaceStyles.TryGetValue(colour, out var style)) return style;
            var shading = colour.Transparency > 0 && _schema == IfcSchema.Ifc2x3
                ? New<IIfcSurfaceStyleRendering>(r => r.ReflectanceMethod = IfcReflectanceMethodEnum.NOTDEFINED)
                : New<IIfcSurfaceStyleShading>("IfcSurfaceStyleShading");
            shading.SurfaceColour = New<IIfcColourRgb>(c =>
            {
                c.Red = colour.Red;
                c.Green = colour.Green;
                c.Blue = colour.Blue;
            });
            if (colour.Transparency > 0) shading.Transparency = colour.Transparency;
            return _surfaceStyles[colour] = New<IIfcSurfaceStyle>(s =>
            {
                s.Name = colour.ToString();
                s.Side = IfcSurfaceSide.BOTH;
                s.Styles.Add(shading);
            });
        }

        private const string BodyIdentifier = "Body";
        private readonly Dictionary<string, IIfcGeometricRepresentationSubContext> _subContexts = new Dictionary<string, IIfcGeometricRepresentationSubContext>();

        private IIfcGeometricRepresentationSubContext BodyContext() => SubContext(BodyIdentifier);

        /// <summary>The subcontext of the 3D model context with this identifier; created when the file has none.</summary>
        private IIfcGeometricRepresentationSubContext SubContext(string identifier)
        {
            if (_subContexts.TryGetValue(identifier, out var context)) return context;
            context = _ifc.Instances.OfType<IIfcGeometricRepresentationSubContext>()
                .FirstOrDefault(s => string.Equals(s.ContextIdentifier, identifier, StringComparison.OrdinalIgnoreCase) && IsModelContext(s.ParentContext));
            if (context != null) return _subContexts[identifier] = context;

            var model = _ifc.Instances.OfType<IIfcGeometricRepresentationContext>().FirstOrDefault(c => !(c is IIfcGeometricRepresentationSubContext) && IsModelContext(c))
                ?? throw new InvalidOperationException("The file has no 3D model representation context for geometry.");
            return _subContexts[identifier] = New<IIfcGeometricRepresentationSubContext>(s =>
            {
                s.ContextIdentifier = identifier;
                s.ContextType = model.ContextType;
                s.ParentContext = model;
                s.TargetView = IfcGeometricProjectionEnum.MODEL_VIEW;
            });
        }

        private static bool IsModelContext(IIfcGeometricRepresentationContext context) =>
            context != null && Dimension(context) == 3 && string.Equals(context.ContextType, RepresentationContext.ModelType, StringComparison.OrdinalIgnoreCase);

        /// <summary>Placement of an object: along its alignment when it is linked to one and the file allows it, else relative to the parent frame.</summary>
        internal IIfcObjectPlacement NewPlacement(Frame parent, Placement world) =>
            (world.Linear == null ? null : NewLinearPlacement(world)) ?? (IIfcObjectPlacement)NewLocalPlacement(parent, world);

        private IIfcLocalPlacement NewLocalPlacement(Frame parent, Placement world) =>
            New<IIfcLocalPlacement>(p =>
            {
                p.PlacementRelTo = parent.Ifc;
                p.RelativePlacement = NewAxis(world.RelativeTo(parent.World));
            });

        internal IIfcAxis2Placement3D NewAxis(Placement placement) =>
            New<IIfcAxis2Placement3D>(a =>
            {
                a.Location = NewPoint(placement.Origin.Select(v => v * _fromMetres));
                if (placement.HasDefaultAxes) return;
                a.Axis = NewDirection(placement.ZAxis);
                a.RefDirection = NewDirection(placement.XAxis);
            });

        private IIfcCartesianPoint NewPoint(IEnumerable<double> coordinates) =>
            New<IIfcCartesianPoint>(p => p.Coordinates.AddRange(coordinates.Select(v => new IfcLengthMeasure(v))));

        private IIfcDirection NewDirection(IEnumerable<double> ratios) =>
            New<IIfcDirection>(d => d.DirectionRatios.AddRange(ratios.Select(v => new IfcReal(v))));
    }
}
