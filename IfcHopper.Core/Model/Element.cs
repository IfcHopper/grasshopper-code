using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    public class Element : ProductDefinition
    {
        public const string DefaultIfcClass = "IfcBuildingElementProxy";
        public const string DefaultName = "Hopper Object";

        /// <summary>Elements this one is made of (IfcRelAggregates), e.g. the parts of an IfcElementAssembly.</summary>
        public ChildView<Element> Parts => new ChildView<Element>(this);

        private LazyList<Opening> _openings = new LazyList<Opening>();

        /// <summary>Openings and recesses voiding the element (IfcRelVoidsElement); the element's geometry is stored without them.</summary>
        /// <remarks>Loads the opening objects from the source model on first access. Their geometry loads separately.</remarks>
        public List<Opening> Openings => _openings.Value;
        internal bool OpeningsLoaded => _openings.IsLoaded;

        /// <summary>Fills <see cref="Openings"/> on first access (models read from a file).</summary>
        internal void LoadOpenings(Func<IEnumerable<Opening>> loader) => _openings.SetLoader(loader);

        private LazyList<CompositeCurve> _axis = new LazyList<CompositeCurve>();
        private LazyList<CompositeCurve> _footprint = new LazyList<CompositeCurve>();

        /// <summary>
        /// Curves along the element (the Axis representation), in world coordinates, metres. Written as Curve2D when they all lie in the XY
        /// plane of the element placement, else as Curve3D.
        /// </summary>
        /// <remarks>Loads the curves on first access for elements read from a file. Curves are immutable; edit the list.</remarks>
        public List<CompositeCurve> Axis => _axis.Value;

        /// <summary>
        /// Planar curves outlining the element seen from above (the FootPrint representation), in world coordinates, metres. They must lie in
        /// the XY plane of the element placement (<see cref="PlanarCurves.InXYPlane"/>); writing fails otherwise.
        /// </summary>
        /// <remarks>Loads the curves on first access for elements read from a file. Curves are immutable; edit the list.</remarks>
        public List<CompositeCurve> Footprint => _footprint.Value;

        internal bool AxisLoaded => _axis.IsLoaded;
        internal bool FootprintLoaded => _footprint.IsLoaded;

        /// <summary>Fills <see cref="Axis"/> and <see cref="Footprint"/> on first access (elements read from a file).</summary>
        internal void LoadCurves(Func<IEnumerable<CompositeCurve>> axis, Func<IEnumerable<CompositeCurve>> footprint)
        {
            _axis.SetLoader(axis);
            _footprint.SetLoader(footprint);
        }

        /// <summary>The element's direct material assignment. Loads the material on first access for read elements.</summary>
        public MaterialDefinition OwnMaterial => base.Material;

        /// <summary>Material of the element, or of its type if it has no direct assignment.</summary>
        /// <remarks>First access loads the element's material and, when absent, its assigned type and that type's material.</remarks>
        public override MaterialDefinition Material => OwnMaterial ?? Type?.Material;

        /// <summary>True when the material is inherited from the element's type.</summary>
        /// <remarks>May load material and type data from the source file on first access.</remarks>
        public bool MaterialFromType => OwnMaterial == null && Material != null;

        private Lazy<ElementType> _type = new Lazy<ElementType>(() => null);

        /// <summary>Type of the element (IfcRelDefinesByType); null when it has none.</summary>
        /// <remarks>Resolves the assigned type from the source model on first access.</remarks>
        public ElementType Type => _type.Value;

        /// <summary>Reads <see cref="Type"/> on first access (models read from a file).</summary>
        internal void LoadType(Func<ElementType> loader) => _type = new Lazy<ElementType>(loader);

        private Lazy<Affine> _typeTransform = new Lazy<Affine>(() => null);

        /// <summary>
        /// Transform from the coordinates of <see cref="Type"/> to world (metres) when the geometry is the type's geometry placed once
        /// (IfcMappedItem of its representation maps), like a block instance; null otherwise.
        /// </summary>
        /// <remarks>Inspects the source placement and mapped representations on first access for elements read from a file.</remarks>
        public Affine TypeTransform => _typeTransform.Value;

        /// <summary>Reads <see cref="TypeTransform"/> on first access (models read from a file).</summary>
        internal void LoadTypeTransform(Func<Affine> loader) => _typeTransform = new Lazy<Affine>(loader);

        /// <summary>Gives the element a type (null removes it); the element keeps its own geometry, so it is no instance of the type.</summary>
        public void AssignType(ElementType type)
        {
            _type = new Lazy<ElementType>(() => type);
            _typeTransform = new Lazy<Affine>(() => null);
        }

        /// <summary>
        /// Makes the element an instance of <paramref name="type"/>, like a block instance: its geometry becomes the type's geometry placed by
        /// <paramref name="transform"/> (type coordinates to world, metres), written as mapped items of the type's representation maps.
        /// </summary>
        public void PlaceType(ElementType type, Affine transform)
        {
            _type = new Lazy<ElementType>(() => type);
            _typeTransform = new Lazy<Affine>(() => transform);
            ReplaceBodyOnAccess(() => type.Body.Select(item => item.Transform(transform)));
        }

        /// <inheritdoc />
        public override void ReplaceBody(IEnumerable<BodyItem> items)
        {
            base.ReplaceBody(items);
            _typeTransform = new Lazy<Affine>(() => null);
        }

        /// <summary>
        /// Moves the geometry and the openings rigidly from <paramref name="from"/> to <paramref name="to"/>, so they keep their position relative
        /// to the placement. Geometry and openings not yet read from the file stay unread until accessed. Solids along an alignment leave it,
        /// so they become meshes.
        /// </summary>
        public void MoveGeometry(Placement from, Placement to) => MoveGeometry(from, to, null);

        /// <param name="onAlignment">Gives the item of a solid along an alignment when its alignment moves with it (a moved model); null to move it as any solid.</param>
        internal void MoveGeometry(Placement from, Placement to, Func<AlignmentSolid, BodyItem> onAlignment)
        {
            Func<double[], double[]> move = p => to.PointToWorld(from.PointToLocal(p));
            var rigid = to.Compose(Placement.World.RelativeTo(from)).ToAffine();
            // Meshes keep the point mapping they always had; solids move their position.
            MapBody(item => item is MeshGeometry mesh ? mesh.Transform(move)
                : item is AlignmentSolid along && onAlignment != null ? onAlignment(along) : item.Transform(rigid));
            var transform = _typeTransform;
            _typeTransform = new Lazy<Affine>(() => transform.Value == null ? null : Moved(transform.Value, move));
            _axis = LazyList<CompositeCurve>.Mapped(_axis, curve => curve.Transform(rigid));
            _footprint = LazyList<CompositeCurve>.Mapped(_footprint, curve => curve.Transform(rigid));

            var openings = _openings;
            _openings = new LazyList<Opening>();
            _openings.SetLoader(() => openings.Value.Select(o =>
            {
                var moved = (Opening)o.Copy();
                if (moved.Placement != null) moved.Placement = to.Compose(moved.Placement.RelativeTo(from));
                moved.MoveGeometry(from, to);
                return moved;
            }));
        }

        /// <summary>The transform followed by the rigid <paramref name="move"/>.</summary>
        private static Affine Moved(Affine transform, Func<double[], double[]> move)
        {
            var origin = move(transform.Origin);
            double[] Axis(double[] axis) => move(transform.Origin.Zip(axis, (o, a) => o + a).ToArray()).Zip(origin, (p, o) => p - o).ToArray();
            return new Affine(origin, Axis(transform.X), Axis(transform.Y), Axis(transform.Z));
        }

        /// <summary>Sets the surface colour of all meshes and detaches the geometry from the type's representation.</summary>
        public override void SetColour(Colour colour)
        {
            base.SetColour(colour);
            _typeTransform = new Lazy<Affine>(() => null);
        }

        public Element(string name = DefaultName, string ifcClass = DefaultIfcClass) : this(name, ifcClass, IfcBackend.Schema) { }

        /// <summary>Creates an occurrence whose IFC class metadata comes from <paramref name="schema"/>.</summary>
        public Element(string name, string ifcClass, ISchemaInfo schema) : base(name, ifcClass, schema) { }

        protected override void CopyChildren()
        {
            base.CopyChildren();
            _openings = LazyList<Opening>.CopyOf(_openings);
            _axis = LazyList<CompositeCurve>.CopyOf(_axis);
            _footprint = LazyList<CompositeCurve>.CopyOf(_footprint);
        }
    }
}
