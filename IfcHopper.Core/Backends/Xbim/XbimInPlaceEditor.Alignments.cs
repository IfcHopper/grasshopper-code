using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.Geometry;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Metadata;
using Xbim.Ifc4.Interfaces;
using Xbim.Ifc4x3.GeometricConstraintResource;
using Xbim.Ifc4x3.GeometricModelResource;
using Xbim.Ifc4x3.GeometryResource;
using Xbim.Ifc4x3.Kernel;
using Xbim.Ifc4x3.ProductExtension;
using Xbim.Ifc4x3.RepresentationResource;
using Builder = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder;
using Frame = IfcHopper.Core.Backends.Xbim.XbimEntityBuilder.Frame;

namespace IfcHopper.Core.Backends.Xbim
{
    /// <remarks>
    /// An edited alignment keeps its layout and curve entities; only the segments of the changed layouts are written anew. Everything that refers to
    /// the curves (placed objects, solids along the line, child alignments) follows them without being touched.
    /// </remarks>
    internal sealed partial class XbimInPlaceEditor
    {
        /// <summary>True once the line of an alignment was changed or moved: objects placed along one can then have another position than when read.</summary>
        private bool _alignmentsEdited;

        /// <summary>True once layouts were changed: objects that follow then have another position than in the edited model.</summary>
        private bool _layoutsEdited;

        /// <summary>
        /// True when a linear placement that keeps its distance and offsets needs no change, because it already gives the wanted position or is
        /// relative to the alignment, which was edited before.
        /// </summary>
        private bool Follows(IfcLinearPlacement placement, Placement wanted, out Placement world)
        {
            world = null;
            if (Position(placement) == null) return false;
            world = Builder.WorldOf(placement);
            if (SamePlacement(world, wanted)) return true;
            return _layoutsEdited && placement.PlacementRelTo != null && _byGlobalId.TryGetValue(wanted.Linear.AlignmentId, out var alignment) &&
                (alignment as IfcAlignment)?.ObjectPlacement?.EntityLabel == placement.PlacementRelTo.EntityLabel;
        }

        private static IEnumerable<IfcProduct> Parts(IfcAlignment alignment) =>
            alignment.IsNestedBy.SelectMany(r => r.RelatedObjects).Where(IsLayout)
                .SelectMany(layout => new[] { layout }.Concat(XbimAlignmentReader.Nested<IfcAlignmentSegment>(layout))).OfType<IfcProduct>();

        /// <summary>World placements of the layouts and segments of an alignment, by label. They need not refer to the placement of the alignment.</summary>
        private Dictionary<int, Placement> PartPlacements(IfcAlignment alignment)
        {
            var byPlacement = new Dictionary<int, Placement>();
            var result = new Dictionary<int, Placement>();
            foreach (var part in Parts(alignment))
            {
                var key = part.ObjectPlacement?.EntityLabel ?? 0;
                if (!byPlacement.TryGetValue(key, out var world)) byPlacement[key] = world = part.ObjectPlacement == null ? Placement.World : Builder.WorldOf(part.ObjectPlacement);
                result[part.EntityLabel] = world;
            }
            return result;
        }

        /// <summary>Moves the layouts and segments of a moved alignment that did not follow it.</summary>
        private void MoveParts(IfcAlignment alignment, Dictionary<int, Placement> before, Scope scope)
        {
            var now = PartPlacements(alignment);
            foreach (var part in Parts(alignment).ToList())
            {
                if (part.ObjectPlacement == null && part.Representation == null) continue;
                var relative = before[part.EntityLabel].RelativeTo(scope.OldWorld);
                if (SamePlacement(now[part.EntityLabel], scope.NewWorld.Compose(relative))) continue;
                var placement = relative.IsWorld ? alignment.ObjectPlacement : (IfcObjectPlacement)Builder.NewPlacement(scope.Frame, scope.NewWorld.Compose(relative));
                if (part.ObjectPlacement == null) part.ObjectPlacement = placement;
                else ReplacePlacement(part, placement);
            }
        }

        private void ApplyAlignment(Alignment alignment, IfcAlignment entity, Alignment baseline)
        {
            // Read before the curves change: an alignment without a source is compared with this file.
            var referents = alignment.ReferentsLoaded ? baseline.Referents.ToDictionary(r => r.GlobalId, StringComparer.Ordinal) : null;
            var offsetCurve = XbimAlignmentReader.Curve(entity) as IfcOffsetCurveByDistances;
            if (alignment.LayoutsEdited && offsetCurve != null)
                throw new NotSupportedException($"Alignment '{alignment.Name}' is an offset alignment in the file: it cannot be given layouts in place. Give it offsets, or delete it and add a new alignment.");
            if (alignment.OffsetsEdited && !AlignmentOffsets.Same(alignment.Offsets, baseline.Offsets)) ApplyOffsets(alignment, entity, offsetCurve);
            if (alignment.LayoutsEdited) ApplyLayouts(alignment, entity, baseline);
            if (referents != null) ApplyReferents(alignment, entity, referents);
        }

        private static bool HasSegments(AlignmentLayout layout) => layout?.AllSegments.Count > 0;

        private void ApplyLayouts(Alignment alignment, IfcAlignment entity, Alignment baseline)
        {
            var ownHorizontal = XbimAlignmentReader.Nested<IfcAlignmentHorizontal>(entity).FirstOrDefault();
            bool horizontalChanged = !AlignmentLayout.Same(alignment.Horizontal, baseline.Horizontal),
                verticalChanged = !AlignmentLayout.Same(alignment.Vertical, baseline.Vertical),
                cantChanged = !AlignmentLayout.Same(alignment.Cant, baseline.Cant);
            // Viennese bends turn with the change of the cant over them, so their curve changes with the cant even where their values stay.
            horizontalChanged |= cantChanged && ownHorizontal != null && alignment.Horizontal?.Segments.Any(s => s.Type == "VIENNESEBEND") == true;
            if (!horizontalChanged && !verticalChanged && !cantChanged) return;

            if (ownHorizontal == null && entity.Decomposes.Any(r => r.RelatingObject is IfcAlignment))
            {
                // The parent comes first: its edit may have made this change already.
                var current = new XbimAlignmentReader(_toMetres, _ifc.ModelFactors.AngleToRadiansConversionFactor, new XbimAlignments()).Horizontal(entity);
                if (!AlignmentLayout.Same(alignment.Horizontal, baseline.Horizontal) && !AlignmentLayout.Same(alignment.Horizontal, current))
                    throw new NotSupportedException($"Alignment '{alignment.Name}' has the horizontal layout of its parent alignment. Change it there, or leave it as it is.");
                if (!verticalChanged && !cantChanged) return;
                horizontalChanged = false;
                alignment = new Alignment(alignment.Name, current, alignment.Vertical, alignment.Cant);
            }

            // The curves of the file: cant on heights on the horizontal curve, each of which can be missing.
            var line = XbimAlignmentReader.Curve(entity);
            var segmented = line as IfcSegmentedReferenceCurve;
            var gradient = (segmented?.BaseCurve ?? line) as IfcGradientCurve;
            IfcCurve oldPlan = gradient?.BaseCurve ?? segmented?.BaseCurve ?? line;
            // Any other curve, e.g. a polyline, cannot carry the curves of the other layouts.
            var plan = oldPlan is IfcCompositeCurve composite && composite.GetType() == typeof(IfcCompositeCurve) &&
                composite.Segments.All(s => s is IfcCurveSegment) ? composite : null;
            horizontalChanged |= plan == null;
            bool hasVertical = HasSegments(alignment.Vertical), hasCant = HasSegments(alignment.Cant);
            if (gradient != null && !hasVertical && !HasSegments(baseline.Vertical))
                _warnings.Add($"The line of alignment '{alignment.Name}' had heights but no vertical layout: they are lost with the edit. Give it a vertical layout to keep heights.");
            verticalChanged |= hasVertical == (gradient == null);
            cantChanged |= hasCant == (segmented == null);

            var heightsRemoved = gradient != null && !hasVertical;

            CheckLayouts(alignment, horizontalChanged, verticalChanged, cantChanged);
            var before = LinearPositions();
            var straightUp = Builder.StraightUpOffsets();
            var edited = new HashSet<int>();

            if (horizontalChanged)
            {
                plan = plan ?? Builder.NewCurve<IfcCompositeCurve>();
                Rewrite(ownHorizontal ?? AddLayout<IfcAlignmentHorizontal>(entity), plan, alignment.Horizontal, alignment.Cant);
                edited.Add(plan.EntityLabel);
                if (oldPlan != null && oldPlan.EntityLabel != plan.EntityLabel)
                {
                    Redirect(oldPlan, plan);
                    Release(oldPlan);
                }
            }

            if (hasVertical)
            {
                var added = gradient == null;
                gradient = gradient ?? Builder.NewCurve<IfcGradientCurve>();
                if (verticalChanged)
                {
                    Rewrite(XbimAlignmentReader.Nested<IfcAlignmentVertical>(entity).FirstOrDefault() ?? AddLayout<IfcAlignmentVertical>(entity), gradient, alignment.Vertical);
                    edited.Add(gradient.EntityLabel);
                }
                // Objects at the height of the horizontal curve now follow the heights. Other alignments stay on it.
                if (added) Redirect(plan, gradient, referrer => !(referrer is IfcCompositeCurve || referrer is IfcShapeRepresentation));
                gradient.BaseCurve = plan;
            }
            else
            {
                DeleteLayout<IfcAlignmentVertical>(entity);
                if (gradient != null)
                {
                    Redirect(gradient, plan);
                    Release(gradient);
                    gradient = null;
                }
            }

            IfcCompositeCurve upright = plan;
            if (gradient != null) upright = gradient;
            if (hasCant)
            {
                segmented = segmented ?? Builder.NewCurve<IfcSegmentedReferenceCurve>();
                segmented.BaseCurve = upright;
                if (cantChanged)
                {
                    Rewrite(XbimAlignmentReader.Nested<IfcAlignmentCant>(entity).FirstOrDefault() ?? AddLayout<IfcAlignmentCant>(entity), segmented, alignment.Cant);
                    edited.Add(segmented.EntityLabel);
                }
            }
            else
            {
                DeleteLayout<IfcAlignmentCant>(entity);
                if (segmented != null)
                {
                    Redirect(segmented, upright);
                    Release(segmented);
                    segmented = null;
                }
            }

            // IFC wants a line with heights here (DirectrixIs3D).
            var solids = !heightsRemoved ? 0 : _ifc.Instances.OfType<IfcSectionedSolid>().Count(s => s.Directrix != null && s.Directrix.EntityLabel == plan.EntityLabel);
            if (solids > 0)
                _warnings.Add($"{solids} solid(s) follow the line of alignment '{alignment.Name}', which has no heights any more. Not all software reads them: give the alignment a vertical layout, also when it is level.");
            IfcCurve result = upright;
            if (segmented != null) result = segmented;
            ApplyRepresentation(entity, result, plan);
            _alignmentsEdited = _layoutsEdited = true;
            Builder.CurvesChanged();
            // Offsets straight up stay so where the gradient changed.
            if (Builder.RestateStraightUp(straightUp)) Builder.CurvesChanged();
            if (AlignmentEvaluation.OfLayouts(alignment.Horizontal, alignment.Vertical, alignment.Cant, Placement.World).Path != null) Builder.CheckCurve(entity, alignment, result);
            UpdatePositions(alignment, before, edited);
        }

        /// <summary>
        /// Replaces the offsets of an offset alignment. Objects placed along its curve move with it; those that IfcHopper placed along it are along
        /// the curve of its parent (see <see cref="XbimEntityBuilder"/>), so they keep their position.
        /// </summary>
        private void ApplyOffsets(Alignment alignment, IfcAlignment entity, IfcOffsetCurveByDistances curve)
        {
            if (curve == null)
                throw new NotSupportedException($"Alignment '{alignment.Name}' is not an offset alignment in the file: it cannot be given offsets in place. Delete it and add an offset alignment.");
            var hasHeights = curve.BasisCurve is IfcGradientCurve || curve.BasisCurve is IfcSegmentedReferenceCurve;
            if (!hasHeights && alignment.Offsets.Points.Any(p => p.Vertical != 0))
                throw new NotSupportedException($"Offset alignment '{alignment.Name}' cannot have vertical offsets: the line it follows has no heights.");
            var before = LinearPositions();
            foreach (var point in curve.OffsetValues.ToList()) Release(point);
            curve.OffsetValues.Clear();
            curve.OffsetValues.AddRange(alignment.Offsets.Points.Select(p => Builder.NewDistanceExpression(curve.BasisCurve, p, alignment.Offsets.Direction)));
            try { new XbimAlignments().Curve(curve); }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException)
            {
                throw new NotSupportedException($"The offsets of alignment '{alignment.Name}' do not fit the line it follows. {error.Message}");
            }
            _alignmentsEdited = true;
            Builder.CurvesChanged();
            UpdatePositions(alignment, before, new HashSet<int> { curve.EntityLabel });

            var kept = _ifc.Instances.OfType<IfcRelPositions>().Where(r => r.RelatingPositioningElement?.EntityLabel == entity.EntityLabel)
                .SelectMany(r => r.RelatedProducts).Count(p => !(p.ObjectPlacement is IfcLinearPlacement linear && BasisOf(linear)?.EntityLabel == curve.EntityLabel));
            if (kept > 0)
                _warnings.Add($"{kept} object(s) placed along offset alignment '{alignment.Name}' keep their position: they are placed along the line it follows. Place them again to follow the new offsets.");
        }

        /// <summary>Throws when a changed layout cannot be written. Layouts that stay as they are can have segments that are only read.</summary>
        private static void CheckLayouts(Alignment alignment, bool horizontalChanged, bool verticalChanged, bool cantChanged)
        {
            var unsupported = new List<string>();
            if (horizontalChanged) unsupported.AddRange(Builder.Unsupported(alignment.Horizontal, HorizontalLayout.CreatableTypes));
            if (verticalChanged) unsupported.AddRange(Builder.Unsupported(alignment.Vertical, VerticalLayout.CreatableTypes));
            if (cantChanged) unsupported.AddRange(Builder.Unsupported(alignment.Cant, CantLayout.CreatableTypes));
            if (unsupported.Count > 0)
                throw new NotSupportedException($"The layouts of alignment '{alignment.Name}' cannot be changed: segments of type {string.Join(", ", unsupported)} can only be read. Replace them with other types.");

            // Layouts of types that can be written have wrong values when they cannot be evaluated.
            var evaluation = AlignmentEvaluation.OfLayouts(alignment.Horizontal, alignment.Vertical, alignment.Cant, Placement.World);
            if (evaluation.Path == null && !Builder.Unsupported(alignment.Horizontal, HorizontalLayout.CreatableTypes)
                .Concat(Builder.Unsupported(alignment.Vertical, VerticalLayout.CreatableTypes)).Concat(Builder.Unsupported(alignment.Cant, CantLayout.CreatableTypes)).Any())
                throw new NotSupportedException($"The layouts of alignment '{alignment.Name}' cannot be written. {string.Join(" ", evaluation.Warnings)}");
        }

        /// <summary>A layout without segments, nested next to the layouts the alignment has.</summary>
        private T AddLayout<T>(IfcAlignment alignment) where T : IfcLinearElement, IInstantiableEntity
        {
            var layout = Builder.NewLayout<T>(alignment, alignment.ObjectPlacement);
            var relation = alignment.IsNestedBy.FirstOrDefault(r => r.RelatedObjects.Any(IsLayout));
            if (relation == null)
            {
                Builder.Nest(alignment, new[] { layout }, "layouts");
                return layout;
            }
            var related = relation.RelatedObjects.ToList();
            related.Insert(layout is IfcAlignmentHorizontal ? 0 : related.FindLastIndex(IsLayout) + 1, layout);
            relation.RelatedObjects.Clear();
            relation.RelatedObjects.AddRange(related);
            return layout;
        }

        private static bool IsLayout(IfcObjectDefinition entity) => entity is IfcAlignmentHorizontal || entity is IfcAlignmentVertical || entity is IfcAlignmentCant;

        private void DeleteLayout<T>(IfcAlignment alignment) where T : IfcLinearElement
        {
            var layouts = XbimAlignmentReader.Nested<T>(alignment).ToList();
            if (layouts.Count > 0) DeleteSubtrees(layouts, rewritten: true);
        }

        /// <summary>Replaces the segments of a layout and of its curve.</summary>
        /// <param name="cant">The cant of the alignment, which shapes Viennese bends of a horizontal layout.</param>
        private void Rewrite(IfcLinearElement layout, IfcCompositeCurve curve, AlignmentLayout source, CantLayout cant = null)
        {
            foreach (var segment in curve.Segments) Release(segment);
            curve.Segments.Clear();
            // The new segments end with one of zero length instead.
            if (curve is IfcGradientCurve gradient && gradient.EndPoint != null)
            {
                Release(gradient.EndPoint);
                gradient.EndPoint = null;
            }
            if (curve is IfcSegmentedReferenceCurve reference && reference.EndPoint != null)
            {
                Release(reference.EndPoint);
                reference.EndPoint = null;
            }
            var segments = XbimAlignmentReader.Nested<IfcAlignmentSegment>(layout).ToList();
            if (segments.Count > 0) DeleteSubtrees(segments, rewritten: true);
            if (layout.ObjectPlacement == null) layout.ObjectPlacement = layout.Nests.Select(r => r.RelatingObject).OfType<IfcAlignment>().FirstOrDefault()?.ObjectPlacement;
            Builder.WriteSegments(layout, curve, source, cant);
        }

        /// <summary>Makes entities that refer to a curve refer to another one.</summary>
        private void Redirect(IfcCurve from, IfcCurve to, Func<IPersistEntity, bool> only = null)
        {
            var attributes = new Dictionary<ExpressType, List<ExpressMetaProperty>>();
            foreach (var entity in _ifc.Instances.ToList())
            {
                if (entity.EntityLabel == to.EntityLabel) continue;
                if (!attributes.TryGetValue(entity.ExpressType, out var holding))
                    attributes[entity.ExpressType] = holding = ReferenceAttributes(entity.ExpressType, new[] { from.GetType() });
                if (holding.Count == 0 || only != null && !only(entity)) continue;
                foreach (var attribute in holding)
                {
                    var value = attribute.PropertyInfo.GetValue(entity);
                    if (value is IPersistEntity single)
                    {
                        if (single.EntityLabel == from.EntityLabel && attribute.PropertyInfo.CanWrite && attribute.PropertyInfo.PropertyType.IsInstanceOfType(to))
                            attribute.PropertyInfo.SetValue(entity, to);
                    }
                    else if (value is IList<IfcRepresentationItem> items)
                    {
                        var index = items.ToList().FindIndex(i => i.EntityLabel == from.EntityLabel);
                        if (index >= 0) items[index] = to;
                    }
                }
            }
        }

        /// <summary>Shows the line as Axis and, when it has heights, the horizontal curve as FootPrint. Other representations are kept.</summary>
        private void ApplyRepresentation(IfcAlignment entity, IfcCurve line, IfcCompositeCurve plan)
        {
            if (entity.Representation == null) entity.Representation = _ifc.Instances.New<IfcProductDefinitionShape>();
            var shape = entity.Representation;
            var flat = line.EntityLabel == plan.EntityLabel;
            Show("Axis", flat ? "Curve2D" : "Curve3D", line);
            Show("FootPrint", "Curve2D", flat ? null : plan);

            void Show(string identifier, string type, IfcCurve curve)
            {
                var representation = shape.Representations.FirstOrDefault(r => r.RepresentationIdentifier == identifier);
                if (curve == null)
                {
                    if (representation == null) return;
                    shape.Representations.Remove(representation);
                    DeleteRepresentation(representation);
                }
                else if (representation == null) shape.Representations.Add(Builder.NewCurveRepresentation(identifier, type, curve));
                else if (representation.Items.Count != 1 || representation.Items[0].EntityLabel != curve.EntityLabel || representation.RepresentationType != type)
                {
                    foreach (var item in representation.Items) Release(item);
                    representation.Items.Clear();
                    representation.Items.Add(curve);
                    representation.RepresentationType = type;
                }
            }
        }

        /// <summary>
        /// Positions of the readable linear placements relative to what they are placed relative to, and their axes relative to the curve frame
        /// (null: the curve frame), by label.
        /// </summary>
        private Dictionary<int, (Placement Position, Placement Axes)> LinearPositions()
        {
            var result = new Dictionary<int, (Placement, Placement)>();
            foreach (var placement in _ifc.Instances.OfType<IfcLinearPlacement>())
            {
                try
                {
                    if (placement.RelativePlacement == null) continue;
                    var axes = Builder.RelativeAxes(placement);
                    result[placement.EntityLabel] = (Builder.PositionOnCurve(placement, axes), axes);
                }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException) { }
            }
            return result;
        }

        /// <summary>Position with the axes of the file; null when it cannot be evaluated.</summary>
        private Placement Position(IfcLinearPlacement placement)
        {
            try { return placement.RelativePlacement == null ? null : Builder.PositionOnCurve(placement); }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException) { return null; }
        }

        /// <summary>Position with the given axes relative to the curve frame; null when it cannot be evaluated.</summary>
        private Placement Position(IfcLinearPlacement placement, Placement axes)
        {
            try { return placement.RelativePlacement == null ? null : Builder.PositionOnCurve(placement, axes); }
            catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException) { return null; }
        }

        /// <summary>
        /// Updates the Cartesian positions of the objects along the edited curves, and their Axis and RefDirection: these are directions in the
        /// coordinate system of the alignment (see <see cref="XbimAlignments.RelativeAxes"/>), so they turn with the curve. Tells how many objects moved.
        /// </summary>
        private void UpdatePositions(Alignment alignment, Dictionary<int, (Placement Position, Placement Axes)> before, HashSet<int> edited)
        {
            var moved = new HashSet<int>();
            var beyond = new HashSet<int>();
            var unknown = 0;
            foreach (var placement in _ifc.Instances.OfType<IfcLinearPlacement>().ToList())
            {
                var known = before.TryGetValue(placement.EntityLabel, out var was);
                var old = known ? was.Position : null;
                Placement axes = null;
                try { axes = known ? was.Axes : placement.RelativePlacement == null ? null : Builder.RelativeAxes(placement); }
                catch (Exception error) when (error is NotSupportedException || error is InvalidDataException || error is ArgumentException) { }
                var position = Position(placement, axes);
                if (position == null)
                {
                    if (placement.CartesianPosition == null || !(BasisOf(placement) is IfcCurve basis) || !DependsOn(basis, edited)) continue;
                    // A wrong position is worse than none: the distance along still says where the object is.
                    Release(placement.CartesianPosition);
                    placement.CartesianPosition = null;
                    unknown++;
                    continue;
                }
                if (old != null && SamePlacement(old, position) || old == null && !(BasisOf(placement) is IfcCurve curve && DependsOn(curve, edited))) continue;
                moved.Add(placement.EntityLabel);
                if (Builder.BeyondEnds(placement) > LengthTolerance) beyond.Add(placement.EntityLabel);
                // Placements without them (from other software) keep the curve frame by default; leave them so.
                var relative = placement.RelativePlacement;
                if (relative.Axis != null || relative.RefDirection != null)
                {
                    Release(relative.Axis);
                    Release(relative.RefDirection);
                    Builder.SetAxes(placement, axes);
                }
                if (placement.CartesianPosition == null) continue;
                Release(placement.CartesianPosition);
                placement.CartesianPosition = (IfcAxis2Placement3D)Builder.NewAxis(position);
            }
            if (unknown > 0)
                _warnings.Add($"{unknown} placement(s) along alignment '{alignment.Name}' have no Cartesian position in the file any more, because its line cannot be evaluated.");
            if (moved.Count == 0) return;
            var objects = _ifc.Instances.OfType<IfcElement>().Where(p => p.ObjectPlacement != null).ToLookup(p => p.ObjectPlacement.EntityLabel);
            int count = moved.Sum(label => objects[label].Count()), outside = beyond.Sum(label => objects[label].Count());
            if (count > 0) _remarks.Add($"{count} object(s) placed along alignment '{alignment.Name}' moved with it.");
            if (outside > 0)
                _warnings.Add($"{outside} object(s) are now beyond the ends of alignment '{alignment.Name}', where its line continues straight. They keep their distance along it.");
        }

        private static IfcCurve BasisOf(IfcLinearPlacement placement) => (placement.RelativePlacement?.Location as IfcPointByDistanceExpression)?.BasisCurve;

        private static bool DependsOn(IfcCurve curve, HashSet<int> curves)
        {
            for (; curve != null; curve = BaseOf(curve) ?? (curve as IfcOffsetCurve)?.BasisCurve)
                if (curves.Contains(curve.EntityLabel)) return true;
            return false;
        }

        private static IfcCurve BaseOf(IfcCurve curve) => (curve as IfcSegmentedReferenceCurve)?.BaseCurve ?? (curve as IfcGradientCurve)?.BaseCurve;

        /// <param name="baseline">The referents as read, by GlobalId.</param>
        private void ApplyReferents(Alignment alignment, IfcAlignment entity, Dictionary<string, Referent> baseline)
        {
            var existing = XbimAlignmentReader.Nested<IfcReferent>(entity).ToDictionary(r => (string)r.GlobalId, StringComparer.Ordinal);
            var ordered = new List<IfcReferent>();
            var created = new List<IfcReferent>();
            var moved = false;
            foreach (var referent in alignment.Referents)
            {
                if (referent.GlobalId == null || !existing.TryGetValue(referent.GlobalId, out var current) || !baseline.TryGetValue(referent.GlobalId, out var old))
                {
                    var added = Builder.NewReferent(entity, referent, created.Count);
                    created.Add(added);
                    ordered.Add(added);
                    continue;
                }
                existing.Remove(referent.GlobalId);
                ordered.Add(current);
                ApplyRoot(referent, current, old);
                if (referent.PropertySetsLoaded) ApplyPropertySets(referent, current, old);
                if (referent.ClassificationsLoaded) ApplyClassifications(referent, current, old);
                var linear = referent.Placement?.Linear;
                if (linear == null ? referent.DistanceAlong == old.DistanceAlong : linear.Matches(old.Placement?.Linear))
                {
                    // It usually followed the alignment.
                    if (!Moved(referent.Placement, old.Placement) || SamePlacement(Builder.WorldOf(current.ObjectPlacement), referent.Placement)) continue;
                }
                else moved = true;
                var placement = Builder.NewReferentPlacement(entity, referent);
                if (current.ObjectPlacement == null) current.ObjectPlacement = placement;
                else ReplacePlacement(current, placement);
            }

            if (existing.Count > 0)
            {
                // Objects positioned by a referent are placed along its alignment.
                var removed = new HashSet<int>(existing.Values.Select(r => r.EntityLabel));
                foreach (var relation in _ifc.Instances.OfType<IfcRelPositions>().ToList())
                    if (relation.RelatingPositioningElement is IfcReferent referent && removed.Contains(referent.EntityLabel)) relation.RelatingPositioningElement = entity;
                DeleteSubtrees(existing.Values.ToList());
            }
            if (created.Count == 0 && !moved) return;

            // IFC takes the first referent as the start of the stationing.
            var nests = entity.IsNestedBy.Where(r => r.RelatedObjects.Any(o => o is IfcReferent)).ToList();
            if (nests.Count == 0) Builder.Nest(entity, ordered, "referents");
            else if (nests.Count > 1) nests[0].RelatedObjects.AddRange(created);
            else
            {
                var others = nests[0].RelatedObjects.Where(o => !(o is IfcReferent)).ToList();
                nests[0].RelatedObjects.Clear();
                nests[0].RelatedObjects.AddRange(others.Concat(ordered));
            }
        }

        /// <summary>
        /// Deletes the alignments that are no longer in the lists of the project and of its alignments. Done before other edits, so that the
        /// objects placed along them keep the position they have in the file.
        /// </summary>
        private void DeleteMissingAlignments(Project project, IIfcProject entity)
        {
            var missing = new List<IfcAlignment>();
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            void Search(ModelObject parent, IIfcObjectDefinition parentEntity)
            {
                if (!parent.ChildrenLoaded) return;
                var children = parent.Children.OfType<Alignment>().Where(a => a.GlobalId != null).GroupBy(a => a.GlobalId).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                wanted.UnionWith(children.Keys);
                foreach (var current in XbimModelLoader.MappedChildren(parentEntity).OfType<IfcAlignment>().ToList())
                {
                    if (children.TryGetValue(current.GlobalId, out var kept)) Search(kept, current);
                    else missing.Add(current);
                }
            }
            Search(project, entity);
            if (missing.Count == 0) return;

            var doomed = new HashSet<IIfcObjectDefinition>();
            foreach (var alignment in missing) CollectAlignment(alignment, doomed);
            var reused = doomed.OfType<IfcAlignment>().FirstOrDefault(a => wanted.Contains(a.GlobalId));
            if (reused != null)
                throw new NotSupportedException($"'{reused.Name}' ({reused.GlobalId}) is moved to another parent; moving objects in place is not supported yet.");

            foreach (var alignment in missing) Detach(alignment, doomed);
            DeleteSubtrees(missing);
            // Searched before the new placements.
            _productsByPlacement = null;
            _placementsByParent = null;
        }

        /// <summary>Gives the objects along an alignment that is deleted a local placement at their position.</summary>
        /// <param name="doomed">All alignments that are deleted, with their parts.</param>
        private void Detach(IfcAlignment alignment, HashSet<IIfcObjectDefinition> doomed)
        {
            var tree = new HashSet<IIfcObjectDefinition>();
            CollectAlignment(alignment, tree);
            // A child alignment shares the horizontal curve of its parent, which stays.
            var shared = new HashSet<int>(_ifc.Instances.OfType<IfcAlignment>().Where(a => !doomed.Contains(a)).SelectMany(Curves).Select(c => c.EntityLabel));
            var own = new HashSet<int>(tree.OfType<IfcAlignment>().SelectMany(Curves).Select(c => c.EntityLabel).Where(label => !shared.Contains(label)));

            var objects = _ifc.Instances.OfType<IfcProduct>()
                .Where(p => !doomed.Contains(p) && p.ObjectPlacement is IfcLinearPlacement linear && BasisOf(linear) is IfcCurve basis && DependsOn(basis, own)).ToList();
            // All positions first: an object can be placed relative to another one.
            var positions = new List<(IfcProduct Product, Placement World)>();
            foreach (var product in objects)
            {
                var placement = (IfcLinearPlacement)product.ObjectPlacement;
                if (Position(placement) != null) positions.Add((product, Builder.WorldOf(placement)));
                else _warnings.Add($"{((IPersistEntity)product).ExpressType.Name} '{product.Name}' stays placed along the curve of deleted alignment '{alignment.Name}', because its position cannot be evaluated.");
            }
            foreach (var (product, world) in positions)
            {
                var parent = Parent(product)?.ObjectPlacement as IfcLocalPlacement;
                var frame = parent == null ? Frame.Root : new Frame(parent, Builder.WorldOf(parent));
                ReplacePlacement(product, (IfcObjectPlacement)Builder.NewPlacement(frame, world));
                _unlinked.Add(product.EntityLabel);
            }
            if (positions.Count > 0)
                _warnings.Add($"{positions.Count} object(s) placed along deleted alignment '{alignment.Name}' keep their position, but no longer refer to an alignment.");
        }

        private static IfcProduct Parent(IfcProduct product) =>
            product.Decomposes.Select(r => r.RelatingObject).OfType<IfcProduct>().FirstOrDefault() ??
            (product as IfcElement)?.ContainedInStructure.Select(r => r.RelatingStructure).FirstOrDefault();

        /// <summary>The line of an alignment and the curves it is based on.</summary>
        private static IEnumerable<IfcCurve> Curves(IfcAlignment alignment)
        {
            for (var curve = XbimAlignmentReader.Curve(alignment); curve != null; curve = BaseOf(curve)) yield return curve;
        }
    }
}
