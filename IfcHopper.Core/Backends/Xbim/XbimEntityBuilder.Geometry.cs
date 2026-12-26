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
        /// Body representation relative to the element placement. Solids along an alignment are written as such when the element is placed where
        /// the alignment is (XbimEntityBuilder.AlignmentSolids.cs). Extruded and revolved solids are written as solids (see
        /// XbimEntityBuilder.Solids.cs), sweeps along a directrix and swept disks as theirs (XbimEntityBuilder.Sweeps.cs, which also gives
        /// their IFC2X3 downgrades), Breps as advanced Breps (XbimEntityBuilder.Breps.cs), cut bodies as IfcBooleanResult differences, CSG primitives, unions, intersections and clippings by half spaces as theirs (XbimEntityBuilder.Csg.cs; each in an IfcCsgSolid when mixed with other items);
        /// meshes, and solids the schema cannot hold, as one IfcPolygonalFaceSet each, or in IFC2X3 as one IfcFacetedBrep each
        /// (IfcFaceBasedSurfaceModels when a mesh is open). The type follows IfcShapeRepresentationTypes: Tessellation, SweptSolid,
        /// AdvancedSweptSolid, CSG, Clipping (only clipping results), SolidModel or SurfaceOrSolidModel; in IFC2X3 Brep, SweptSolid, CSG, Clipping, SolidModel or SurfaceModel. IFC2X3
        /// cannot mix open meshes with solids, so such a body is written faceted as a SurfaceModel, with a warning. A body of nothing but
        /// uncapped sweeps that have IFC surfaces is written as those surfaces (Surface3D, IFC4 and later); no representation type mixes
        /// surfaces with other items, so elsewhere uncapped sweeps are written as open meshes, with a warning.
        /// </summary>
        /// <param name="body">The items, in the coordinates the placement is given in (world for elements), metres.</param>
        /// <param name="placement">The placement the representation is relative to.</param>
        /// <param name="reuse">An existing IFC item to use for a body item instead of writing it (in-place edits keep unchanged solids); null to write.</param>
        internal IIfcShapeRepresentation NewBodyRepresentation(IEnumerable<BodyItem> body, Placement placement, Func<BodyItem, IIfcRepresentationItem> reuse = null)
        {
            var items = body.ToList();
            var toLocal = placement.ToAffine().Inverse();
            // A solid along an alignment stays in world coordinates: its curve is in those of the alignment, which must be the element's.
            var local = items.Select(i => !(i is AlignmentSolid along) ? i.Transform(toLocal)
                : Writable(along, placement) ? i : (BodyItem)i.ToMesh().Transform(toLocal)).ToList();
            // Meshes only: every item faceted in the coordinates it is given in, then moved, as a body of meshes would be written.
            if (MeshesOnly)
            {
                items = items.Select(i => (BodyItem)Faceted(i)).Where(m => m != null).ToList();
                local = items.Select(i => i.Transform(toLocal)).ToList();
            }
            var faceted = false;
            // In IFC2X3 Breps are faceted like meshes, so they count as meshes here, open when they are not solids.
            if (_schema == IfcSchema.Ifc2x3 && local.Any(i => !(i is MeshGeometry) && !(i is BrepGeometry))
                && local.Any(i => i is MeshGeometry m && !m.IsClosed || i is BrepGeometry b && !b.IsSolid))
            {
                Warn("IFC2X3 bodies cannot mix open meshes with solids: such bodies are written faceted as surface models.");
                faceted = true;
            }
            // Items written as IFC solids or booleans, each with the colour still to style (null when reused, already styled).
            if (!faceted && _schema != IfcSchema.Ifc2x3 && local.Count > 0 && local.All(i => i is SweptAreaSolid s && SurfaceWritable(s)))
            {
                var surfaces = local.Zip(items, (l, o) => reuse?.Invoke(o) ?? Styled(NewSurface((SweptAreaSolid)l), l.Colour)).ToList();
                return New<IIfcShapeRepresentation>(r =>
                {
                    r.ContextOfItems = BodyContext();
                    r.RepresentationIdentifier = BodyIdentifier;
                    r.RepresentationType = "Surface3D";
                    r.Items.AddRange(surfaces);
                });
            }
            var solids = new List<(IIfcRepresentationItem Item, Colour Colour)>();
            var meshes = new List<MeshGeometry>();
            foreach (var (item, original) in local.Zip(items, (l, o) => (l, o)))
            {
                // A kept surface (an uncapped sweep read from a file) cannot join other items: it is written anew, as a mesh.
                var kept = faceted || MeshesOnly || original is SweptAreaSolid open && !open.Capped || original is AlignmentSolid along && !along.Capped ? null : reuse?.Invoke(original);
                if (kept != null)
                {
                    solids.Add((kept, null));
                    continue;
                }
                var written = faceted ? null : NewItem(item);
                if (written != null) solids.Add((written, item.Colour));
                else if (item is AlignmentSolid) meshes.Add(item.ToMesh().Transform(toLocal));
                else if (Faceted(item) is MeshGeometry mesh) meshes.Add(mesh);
            }

            var booleans = solids.Count(s => IsCsg(s.Item));
            // IFC2X3's CSG type takes only boolean results: there primitives alone go into IfcCsgSolids too, a SolidModel.
            var alone = meshes.Count == 0 && solids.All(s => _schema == IfcSchema.Ifc2x3 ? s.Item is IIfcBooleanResult : IsCsg(s.Item));
            // Boolean results and CSG primitives are CSG items: with other items each goes into an IfcCsgSolid, a solid model, which carries its style.
            var csgType = solids.All(s => s.Item is IIfcBooleanClippingResult) ? "Clipping" : "CSG";
            var final = solids.Select(s =>
            {
                var item = IsCsg(s.Item) && !alone ? New<IIfcCsgSolid>(c => c.TreeRootExpression = (IIfcCsgSelect)s.Item) : s.Item;
                return s.Colour == null ? item : Styled(item, s.Colour);
            }).ToList();

            string type;
            List<IIfcRepresentationItem> all;
            if (_schema != IfcSchema.Ifc2x3)
            {
                all = final.Concat(meshes.Select(m => Styled(NewFaceSet(m), m.Colour))).ToList();
                type = final.Count == 0 ? "Tessellation" : alone ? csgType : SolidRepresentationType(final, meshes.Count);
            }
            else if (meshes.All(m => m.IsClosed))
            {
                all = final.Concat(meshes.Select(m => Styled(NewFacetedBrep(m), m.Colour))).ToList();
                type = final.Count == 0 ? "Brep" : alone ? csgType : meshes.Count == 0 && booleans == 0 ? SolidRepresentationType2x3(final) : "SolidModel";
            }
            else
            {
                type = "SurfaceModel";
                all = meshes.Select(m => Styled(New<IIfcFaceBasedSurfaceModel>(s =>
                    s.FbsmFaces.Add(New<IIfcConnectedFaceSet>("IfcConnectedFaceSet", f => f.CfsFaces.AddRange(NewFaces(m))))), m.Colour)).ToList();
            }
            return New<IIfcShapeRepresentation>(r =>
            {
                r.ContextOfItems = BodyContext();
                r.RepresentationIdentifier = BodyIdentifier;
                r.RepresentationType = type;
                r.Items.AddRange(all);
            });
        }

        /// <summary>A body item as an IFC solid or boolean result, or null when it is to be written as a mesh (with a warning where it loses something).</summary>
        private IIfcRepresentationItem NewItem(BodyItem item)
        {
            switch (item)
            {
                case SweptAreaSolid swept: return NewSolid(swept);
                case SweptDiskSolid disk: return NewSweptDisk(disk);
                case BrepGeometry brep: return NewBrep(brep);
                case AlignmentSolid along: return NewAlignmentSolid(along);
                case CsgPrimitive primitive: return NewPrimitive(primitive);
                case BooleanResult boolean:
                    var combined = NewBoolean(boolean);
                    if (combined == null) Warn("Unions and intersections with an open mesh are written as meshes: IFC booleans take only closed operands.");
                    return combined;
                case ClippedSolid clipped:
                    var clipping = NewClipping(clipped);
                    if (clipping == null) Warn("Clipped solids of an open mesh are written as meshes: IFC booleans take only closed operands.");
                    return clipping;
                case CutBody cut:
                    var difference = NewDifference(cut);
                    if (difference != null) return difference;
                    Warn("Cut bodies with an open mesh (the body or a cut) are written uncut: IFC booleans take only closed operands.");
                    return NewItem(cut.Body);
                default: return null;
            }
        }

        /// <summary>Whether an item is a CSG item that is not a solid model: a boolean result or a CSG primitive.</summary>
        private static bool IsCsg(IIfcRepresentationItem item) => item is IIfcBooleanResult || item is IIfcCsgPrimitive3D;

        /// <summary>The cut body as nested IfcBooleanResults (DIFFERENCE), or null when an operand cannot be one (an open mesh).</summary>
        private IIfcBooleanResult NewDifference(CutBody cut)
        {
            var result = NewOperand(cut.Body);
            if (result == null) return null;
            foreach (var c in cut.Cuts)
            {
                var operand = NewOperand(c);
                if (operand == null) return null;
                var first = result;
                result = New<IIfcBooleanResult>(b =>
                {
                    b.Operator = IfcBooleanOperator.DIFFERENCE;
                    b.FirstOperand = (IIfcBooleanOperand)first;
                    b.SecondOperand = (IIfcBooleanOperand)operand;
                });
            }
            return (IIfcBooleanResult)result;
        }

        /// <summary>
        /// An operand of a boolean: a solid, a nested boolean, or a closed mesh (an IfcPolygonalFaceSet, closed; an IfcFacetedBrep in IFC2X3);
        /// null for an open mesh.
        /// </summary>
        private IIfcRepresentationItem NewOperand(BodyItem item)
        {
            if (item is CutBody cut) return NewDifference(cut);
            if (item is BooleanResult boolean) return NewBoolean(boolean);
            if (item is ClippedSolid clipped) return NewClipping(clipped);
            if (item is CsgPrimitive primitive) return NewPrimitive(primitive);
            if (item is BrepGeometry brep && !brep.IsSolid) return null;
            var solid = item is SweptAreaSolid swept ? NewSolid(swept) : item is SweptDiskSolid disk ? NewSweptDisk(disk) : item is BrepGeometry b ? NewBrep(b) : null;
            if (solid != null) return solid;
            var mesh = Faceted(item);
            if (mesh == null || !mesh.IsClosed) return null;
            return _schema == IfcSchema.Ifc2x3 ? NewFacetedBrep(mesh) : NewFaceSet(mesh);
        }

        /// <summary>The item's mesh, or null with a warning when it cannot be faceted (a Brep without a host to facet it).</summary>
        private MeshGeometry Faceted(BodyItem item)
        {
            try
            {
                return item.ToMesh();
            }
            catch (InvalidOperationException) when (item is BrepGeometry || item is CutBody)
            {
                Warn("Breps that cannot be faceted here (no Rhino to facet them, or meshing failed) are left out where they would be written as meshes.");
                return null;
            }
        }

        private IIfcFacetedBrep NewFacetedBrep(MeshGeometry mesh) =>
            New<IIfcFacetedBrep>(b => b.Outer = New<IIfcClosedShell>(s => s.CfsFaces.AddRange(NewFaces(mesh))));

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
