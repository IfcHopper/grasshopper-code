using System;
using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;

namespace IfcHopper.Core.Model
{
    /// <summary>Translates a complete supported model horizontally, optionally preserving its projected map location.</summary>
    public static class ModelTranslation
    {
        /// <summary>Creates a translated copy without modifying upstream object values or the source file.</summary>
        /// <param name="model">Model to copy, including its project, alignments, child objects, parts, openings and fills.</param>
        /// <param name="x">Translation along model world X, in metres; negative values move toward negative X.</param>
        /// <param name="y">Translation along model world Y, in metres; Z, orientation and storey elevations are unchanged.</param>
        /// <param name="keepMapLocation">Compensate an existing map conversion so projected positions remain unchanged. Without one, no CRS is inferred.</param>
        /// <returns>A model with preserved identities/source links and translated world placements/geometry. Type-local geometry is unchanged.</returns>
        /// <exception cref="ArgumentNullException">The model or project is null.</exception>
        /// <exception cref="ArgumentException">Offsets or the map conversion being compensated are non-finite or invalid.</exception>
        /// <exception cref="NotSupportedException">The source contains products or placements that cannot all be translated safely.</exception>
        /// <remarks>
        /// Traverses and copies the object tree, openings and fills, but keeps body/type geometry lazy. Property data, materials and type definitions
        /// retain their existing sharing contracts. Alignments move with their placement: layouts and curves keep their coordinates, and objects
        /// placed along an alignment stay linked to it. Products of the source file that are not in the model are moved when it is
        /// written to the source format. Geometry is translated on first access. The returned tree is independently editable through the
        /// normal copy-based edit APIs; this operation does not make shared metadata deeply immutable. Use on the owning model thread, not concurrently
        /// with mutation. Read-time warnings are preserved as source diagnostics, not recomputed bounds. Writing still requires an explicit writer action.
        /// </remarks>
        public static IfcHopperModel Move(IfcHopperModel model, double x, double y, bool keepMapLocation = true) =>
            Move(model, x, y, keepMapLocation, IfcBackend.Reader);

        /// <inheritdoc cref="Move(IfcHopperModel,double,double,bool)"/>
        /// <param name="reader">Reader that checks whether the source supports whole-model translation.</param>
        public static IfcHopperModel Move(IfcHopperModel model, double x, double y, bool keepMapLocation, IIfcReader reader)
        {
            if (model?.Project == null) throw new ArgumentNullException(nameof(model), "A model with a project is required.");
            if (!IsFinite(x) || !IsFinite(y)) throw new ArgumentException("X and Y must be finite metre offsets.");
            var limitations = reader.GetTranslationLimitations(model);
            if (limitations.Count > 0) throw new NotSupportedException(string.Join(" ", limitations));
            var geo = model.Project.Georeference;
            var adjusted = keepMapLocation && geo != null ? AdjustMapConversion(geo, x, y) : geo;
            var project = (Project)TranslateTree(model.Project, x, y);
            project.Georeference = adjusted;
            var earlier = project.Translation?.Origin ?? new double[3];
            project.Translation = Placement.Translation(earlier[0] + x, earlier[1] + y, 0);
            return model.CopyWithProject(project);
        }

        internal static Georeference AdjustMapConversion(Georeference geo, double x, double y)
        {
            var norm = Math.Sqrt(geo.XAxisAbscissa * geo.XAxisAbscissa + geo.XAxisOrdinate * geo.XAxisOrdinate);
            if (!IsFinite(norm) || norm == 0 || !IsFinite(geo.Scale) || geo.Scale <= 0
                || !IsFinite(geo.Eastings) || !IsFinite(geo.Northings))
                throw new ArgumentException("The map conversion needs finite offsets, a nonzero X axis and a positive finite scale.");
            // IFC map = offset + scale * rotation * model. For model' = model + d,
            // offset' = offset - scale * rotation * d. Height is unaffected by XY translation.
            // https://standards.buildingsmart.org/IFC/RELEASE/IFC4_3/HTML/lexical/IfcMapConversion.htm
            var adjusted = new Georeference(geo.CrsName)
            {
                CrsDescription = geo.CrsDescription, GeodeticDatum = geo.GeodeticDatum, VerticalDatum = geo.VerticalDatum,
                MapProjection = geo.MapProjection, MapZone = geo.MapZone,
                Eastings = geo.Eastings - geo.Scale * (geo.XAxisAbscissa * x - geo.XAxisOrdinate * y) / norm,
                Northings = geo.Northings - geo.Scale * (geo.XAxisOrdinate * x + geo.XAxisAbscissa * y) / norm,
                OrthogonalHeight = geo.OrthogonalHeight, XAxisAbscissa = geo.XAxisAbscissa,
                XAxisOrdinate = geo.XAxisOrdinate, Scale = geo.Scale,
            };
            if (!IsFinite(adjusted.Eastings) || !IsFinite(adjusted.Northings))
                throw new ArgumentException("The translated map conversion overflows. Use smaller offsets.");
            return adjusted;
        }

        private static ModelObject TranslateTree(Project project, double x, double y)
        {
            var copies = new Dictionary<ModelObject, ModelObject>();
            var active = new HashSet<ModelObject>();
            var from = Placement.World;
            var to = Placement.Translation(x, y, 0);
            var alignments = new Dictionary<string, Alignment>(StringComparer.Ordinal);
            // An object or solid along an alignment stays linked to it: the copy of the alignment is looked up on first use, when all are copied.
            Alignment Copied(string id, Alignment original)
            {
                if (id != null && alignments.TryGetValue(id, out var alignment)) return alignment;
                var copy = (Alignment)original.Copy();
                copy.Placement = Translated(copy.Placement ?? Placement.World);
                return copy;
            }
            Placement Translated(Placement original)
            {
                var moved = new Placement(new[] { original.Origin[0] + x, original.Origin[1] + y, original.Origin[2] }, original.XAxis, original.ZAxis);
                var linear = original.Linear;
                return linear == null ? moved : moved.WithLinear(linear.On(() => Copied(linear.AlignmentId, linear.Alignment)));
            }
            ModelObject Visit(ModelObject node, bool projectChild = false)
            {
                if (active.Contains(node)) throw new NotSupportedException($"'{node.Name}' forms a cycle in the model hierarchy or opening relationships.");
                if (copies.TryGetValue(node, out var cached)) return cached;
                node.CheckPlacement();
                active.Add(node);
                var copy = node.Copy();
                copies.Add(node, copy);
                if (!(node is Project))
                {
                    var original = node.Placement;
                    if (original != null)
                    {
                        if (!IsFinite(original.Origin[0] + x) || !IsFinite(original.Origin[1] + y))
                            throw new ArgumentException($"The translated placement of '{node.Name}' overflows. Use smaller offsets.");
                        copy.Placement = Translated(original);
                    }
                    else if (projectChild || node is Alignment) copy.Placement = to;
                }
                if (copy is Alignment alignment)
                {
                    if (alignment.GlobalId != null) alignments[alignment.GlobalId] = alignment;
                    for (int i = 0; i < alignment.Referents.Count; i++)
                    {
                        var referent = (Referent)alignment.Referents[i].Copy();
                        referent.CheckPlacement();
                        if (referent.Placement != null) referent.Placement = Translated(referent.Placement);
                        alignment.Referents[i] = referent;
                    }
                }
                if (copy is Element element && node is Element originalElement)
                {
                    element.MoveGeometry(from, to, along => along.On(() => Copied(along.AlignmentId, along.Alignment)));
                    // MoveGeometry handles openings for a single-element edit. Here the
                    // visitor owns that traversal, so replace its loader to avoid moving twice.
                    element.LoadOpenings(() => originalElement.Openings.Select(opening => (Opening)Visit(opening)));
                    _ = element.Openings;
                    if (element is Opening resultOpening && node is Opening originalOpening)
                    {
                        resultOpening.Fills.Clear();
                        foreach (var fill in originalOpening.Fills) resultOpening.Fills.Add((Element)Visit(fill));
                    }
                }
                copy.Children.Clear();
                foreach (var child in node.Children) copy.Children.Add(Visit(child, node is Project));
                active.Remove(node);
                return copy;
            }
            return Visit(project);
        }

        // Equivalent to double.IsFinite, which .NET Framework 4.8 lacks.
        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
