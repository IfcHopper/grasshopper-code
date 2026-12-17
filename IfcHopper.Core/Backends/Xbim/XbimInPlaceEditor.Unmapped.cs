using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Builder = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// Products that IfcHopper does not map stay in the file. When the whole model was moved (Move Model), most of them follow the object or
    /// alignment they are placed relative to. The others, e.g. those in world coordinates, are moved here.
    /// </remarks>
    internal sealed partial class XbimInPlaceEditor
    {
        /// <summary>The unmapped products with the coordinate system of their placement in the file, before the edits.</summary>
        private List<(IIfcProduct Product, Affine Frame)> UnmappedProducts(IIfcProject project)
        {
            var frames = new Dictionary<IIfcObjectPlacement, Affine>();
            return XbimModelLoader.UnmappedProducts(project).Select(p => (p, FrameOf(p.ObjectPlacement, frames))).ToList();
        }

        /// <summary>Moves the unmapped products that did not follow an edited object.</summary>
        private void MoveUnmapped(List<(IIfcProduct Product, Affine Frame)> products, Placement translation)
        {
            IIfcObjectPlacement added = null;
            foreach (var (product, before) in products)
            {
                // It may have been deleted with its parent.
                if (!ReferenceEquals(_ifc.Instances[product.EntityLabel], product)) continue;
                if (product.ObjectPlacement == null)
                {
                    // Without a placement the geometry is in world coordinates.
                    if (product.Representation != null) product.ObjectPlacement = added = added ?? Builder.NewPlacement(Builder.Frame.Root, translation);
                    continue;
                }
                // Earlier ones can have moved it already, so the frames are not kept between products.
                if (!Same(before, FrameOf(product.ObjectPlacement, new Dictionary<IIfcObjectPlacement, Affine>()))) continue;

                var root = product.ObjectPlacement;
                while (ParentOf(root) != null) root = ParentOf(root);
                if (root is IfcLinearPlacement linear)
                    linear.PlacementRelTo = (IfcObjectPlacement)Builder.NewPlacement(Builder.Frame.Root, translation);
                else
                {
                    var local = (IIfcLocalPlacement)root;
                    var world = translation.Compose(Builder.WorldOf(local));
                    Release(local.RelativePlacement as IPersistEntity);
                    local.RelativePlacement = Builder.NewAxis(world);
                }
            }
        }

        private static IIfcObjectPlacement ParentOf(IIfcObjectPlacement placement) =>
            placement is IfcLinearPlacement linear ? linear.PlacementRelTo : (placement as IIfcLocalPlacement)?.PlacementRelTo;

        /// <summary>
        /// The coordinate system of a placement in file units. Positions along curves are left out: they need not be readable, and change with
        /// the curve when the object itself does not move.
        /// </summary>
        private static Affine FrameOf(IIfcObjectPlacement placement, Dictionary<IIfcObjectPlacement, Affine> known)
        {
            if (placement == null) return Affine.Identity;
            if (known.TryGetValue(placement, out var frame)) return frame;
            frame = FrameOf(ParentOf(placement), known);
            if ((placement as IIfcLocalPlacement)?.RelativePlacement is IIfcAxis2Placement axis) frame = frame.Compose(XbimGeometryReader.Axis(axis));
            return known[placement] = frame;
        }

        private bool Same(Affine a, Affine b) =>
            Close(a.Origin, b.Origin, LengthTolerance / _toMetres) && Close(a.X, b.X, DirectionTolerance) && Close(a.Z, b.Z, DirectionTolerance);
    }
}
