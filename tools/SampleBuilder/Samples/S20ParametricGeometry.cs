using System;
using System.Drawing;
using System.Linq;
using Grasshopper.Kernel;
using Rhino.Geometry;

namespace SampleBuilder.Samples
{
    /// <summary>
    /// A pavilion of parametric solids (1.2): profiles, extrusions, a CSG wall with a round window, a wall clipped by a half space, a revolved
    /// planter, a sweep and a swept disk, a kerb along an alignment, axis and footprint curves, and the model written as solids and as meshes only.
    /// </summary>
    internal sealed class S20ParametricGeometry : Sample
    {
        public override int Number => 20;
        public override string Title => "Parametric geometry";
        public override string Summary =>
            "Solids stay solids in IFC: extrusions of profiles, a block less a cylinder, a block clipped by a half space, a revolution, a sweep, a swept disk\n" +
            "and a kerb swept along an alignment. The back wall also has its axis and footprint. The model is written twice: as solids, and with Meshes Only for viewers that read nothing else.";

        protected override void BuildBody(Canvas c)
        {
            const float objects = 900;
            var hidden = new System.Collections.Generic.List<IGH_DocumentObject>();

            // 1. Profiles.
            var columnProfile = Rectangle(c, 0, Top, 0.3, 0.3);
            var beamY = Canvas.Below(columnProfile);
            var beamProfile = (IGH_Component)c.Ifc("Profile", 0, beamY);
            ProfileChecks.ChooseType(beamProfile, "I");
            Canvas.Anchor(beamProfile, 0, beamY);
            Canvas.Set(beamProfile, "Overall Width", 0.15);
            Canvas.Set(beamProfile, "Overall Depth", 0.3);
            Canvas.Set(beamProfile, "Web Thickness", 0.0071);
            Canvas.Set(beamProfile, "Flange Thickness", 0.0107);
            Canvas.Set(beamProfile, "Name", "IPE 300");
            var roofProfile = Rectangle(c, 0, Canvas.Below(beamProfile), 8.3, 6.3);
            c.Group("1. Profiles: a 30 cm square column, an IPE 300 beam and the roof outline", Canvas.Colours.Geometry, columnProfile, beamProfile, roofProfile);

            // 2. Extrusions: four columns, two beams and the roof.
            var x = Canvas.RightOf(beamProfile, 80);
            var columns = Extrusion(c, x, Top, columnProfile, 3, new[] { P(0, 0, 0), P(8, 0, 0), P(0, 6, 0), P(8, 6, 0) }.Select(p => new Plane(p, Vector3d.ZAxis)).ToArray());
            // Across the beam: its X along world Y and its Y up, so the beam runs along X.
            var beams = Extrusion(c, x, Canvas.Below(columns), beamProfile, 8, new[] { 0.0, 6 }.Select(y => new Plane(P(0, y, 2.85), Vector3d.YAxis, Vector3d.ZAxis)).ToArray());
            var roof = Extrusion(c, x, Canvas.Below(beams), roofProfile, 0.2, new Plane(P(4, 3, 3), Vector3d.ZAxis));
            hidden.AddRange(new[] { columns, beams, roof });
            var column = Object(c, objects, Top, columns, "IfcColumn", "Column", "COLUMN");
            var beam = Object(c, objects, Canvas.Below(column), beams, "IfcBeam", "Beam", "BEAM");
            // One object per column and per beam.
            foreach (var o in new[] { column, beam }) Canvas.Input(o, "Geometry").DataMapping = GH_DataMapping.Graft;
            var slab = Object(c, objects, Canvas.Below(beam), roof, "IfcSlab", "Roof", "ROOF");
            Canvas.Set(slab, "Placement", new Plane(P(0, 0, 3), Vector3d.ZAxis));
            Canvas.Set(slab, "Footprint", Outline(-0.15, -0.15, 8.15, 6.15, 3));
            c.Group("2. Extrusions of the profiles: columns and beams (one object each, grafted) and the roof, with its outline as footprint", Canvas.Colours.Ifc,
                columns, beams, roof, column, beam, slab);

            // 3. CSG: the back wall less a cylinder through it.
            var y0 = Canvas.Below(new[] { slab, roof, roofProfile }, 80);
            var block = c.Ifc("Block", 0, y0);
            Canvas.Set(block, "Position", new Plane(P(0, 6, 0), Vector3d.ZAxis));
            Canvas.Set(block, "X", new Interval(0.15, 7.85));
            Canvas.Set(block, "Y", new Interval(-0.1, 0.1));
            Canvas.Set(block, "Z", new Interval(0, 2.85));
            var cylinder = c.Ifc("Cylinder", 0, Canvas.Below(block));
            Canvas.Set(cylinder, "Position", new Plane(P(4, 5.8, 1.5), Vector3d.YAxis));
            Canvas.Set(cylinder, "Height", 0.4);
            Canvas.Set(cylinder, "Radius", 0.6);
            var difference = c.Ifc("Solid Boolean", Canvas.RightOf(block, 80), y0);
            c.Wire(block, difference, "A", "Solid");
            c.Wire(cylinder, difference, "B", "Solid");
            Canvas.Set(difference, "Operation", 1);
            hidden.AddRange(new[] { block, cylinder, difference });
            var wall = Object(c, objects, y0, null, "IfcWall", "Back wall", "SOLIDWALL");
            c.Wire(difference, wall, "Geometry", "Solid");
            Canvas.Set(wall, "Colour", Color.FromArgb(255, 220, 210, 190));
            Canvas.Set(wall, "Axis", new LineCurve(P(0.15, 6, 0), P(7.85, 6, 0)));
            Canvas.Set(wall, "Footprint", Outline(0.15, 5.9, 7.85, 6.1, 0));
            var solid = c.Ifc("Deconstruct Solid", Canvas.RightOf(wall, 60), y0);
            c.Wire(difference, solid, "Solid", "Solid");
            var kind = Show(c, solid, "Kind", Canvas.RightOf(solid, 30), y0, 160);
            var operation = Show(c, solid, "Operation", Canvas.RightOf(solid, 30), Canvas.Below(kind), 160);
            c.Group("3. CSG: a block less a cylinder (Solid Boolean, difference) is the back wall with a round window; its axis and footprint are curves on the floor",
                Canvas.Colours.Ifc, block, cylinder, difference, wall, solid, kind, operation);

            // 4. Clip: a garden wall whose top slopes from 2 m to 1 m.
            y0 = Canvas.Below(new[] { wall, operation, cylinder }, 80);
            var gardenBlock = c.Ifc("Block", 0, y0);
            Canvas.Set(gardenBlock, "Position", new Plane(P(10, 0, 0), Vector3d.ZAxis));
            Canvas.Set(gardenBlock, "X", new Interval(0, 6));
            Canvas.Set(gardenBlock, "Y", new Interval(-0.1, 0.1));
            Canvas.Set(gardenBlock, "Z", new Interval(0, 2));
            var slope = c.Ifc("Half Space", 0, Canvas.Below(gardenBlock));
            Canvas.Set(slope, "Plane", new Plane(P(10, 0, 2), new Vector3d(1 / 6.0, 0, 1)));
            var clip = c.Ifc("Clip", Canvas.RightOf(gardenBlock, 80), y0);
            c.Wire(gardenBlock, clip, "Solid", "Solid");
            c.Wire(slope, clip, "Half Spaces", "Half Space");
            hidden.AddRange(new[] { gardenBlock, clip });
            var gardenWall = Object(c, objects, y0, null, "IfcWall", "Garden wall");
            c.Wire(clip, gardenWall, "Geometry", "Solid");
            c.Group("4. Clipping: what lies on the side the plane's normal points to is cut away (Flip keeps it instead)", Canvas.Colours.Ifc, gardenBlock, slope, clip, gardenWall);

            // 5. Revolution, sweep and swept disk.
            y0 = Canvas.Below(new[] { slope, gardenWall }, 80);
            var planterProfile = c.Ifc("Profile", 0, y0);
            Canvas.Set(planterProfile, "XDim", 0.1);
            Canvas.Set(planterProfile, "YDim", 0.6);
            Canvas.Set(planterProfile, "Position", new Plane(P(0.45, 0.3, 0), Vector3d.ZAxis));
            var revolution = c.Ifc("Revolution", Canvas.RightOf(planterProfile, 80), y0);
            c.Wire(planterProfile, revolution, "Profile");
            // The profile stands in the XZ plane at (12, 3); the axis is the vertical through that point.
            Canvas.Set(revolution, "Position", new Plane(P(12, 3, 0), Vector3d.XAxis, Vector3d.ZAxis));
            Canvas.Set(revolution, "Axis", new Line(P(12, 3, 0), P(12, 3, 1)));
            var planter = Object(c, objects, y0, revolution, "IfcBuildingElementProxy", "Planter");

            var seatProfile = Rectangle(c, 0, Canvas.Below(planterProfile, 40), 0.05, 0.4);
            var sweep = c.Ifc("Sweep", Canvas.RightOf(seatProfile, 80), seatProfile.Attributes.Bounds.Y);
            c.Wire(seatProfile, sweep, "Profile");
            Canvas.Set(sweep, "Directrix", new ArcCurve(new Arc(P(2.5, -2, 0.45), P(4, -2.6, 0.45), P(5.5, -2, 0.45))));
            var bench = Object(c, objects, Canvas.Below(planter), sweep, "IfcFurniture", "Bench");

            var disk = c.Ifc("Swept Disk", Canvas.RightOf(seatProfile, 80), Canvas.Below(sweep, 40));
            Canvas.Set(disk, "Directrix", new PolylineCurve(new[] { P(10, -0.5, 0), P(10, -0.5, 1), P(16, -0.5, 1), P(16, -0.5, 0) }));
            Canvas.Set(disk, "Radius", 0.025);
            Canvas.Set(disk, "Fillet Radius", 0.15);
            var rail = Object(c, objects, Canvas.Below(bench), disk, "IfcRailing", "Handrail", "HANDRAIL");
            hidden.AddRange(new[] { revolution, sweep, disk });
            c.Group("5. A planter revolved about a vertical axis, a bench seat swept along an arc, a handrail as a disk along a polyline with rounded corners",
                Canvas.Colours.Ifc, planterProfile, revolution, planter, seatProfile, sweep, bench, disk, rail);

            // 6. A kerb along an alignment.
            y0 = Canvas.Below(new[] { disk, rail }, 80);
            var layout = c.Ifc("Horizontal Layout", 0, y0);
            Canvas.Set(layout, "Curve", new LineCurve(P(-5, -5, 0), P(25, -5, 0)));
            // Level: in the XY plane, X is the distance along and Y the height.
            var level = c.Ifc("Vertical Layout", 0, Canvas.Below(layout));
            Canvas.Set(level, "Curve", new LineCurve(P(0, 0, 0), P(30, 0, 0)));
            var footway = c.Ifc("Alignment", Canvas.RightOf(layout, 60), y0);
            Canvas.Set(footway, "Name", "Footway");
            c.Wire(layout, footway, "Horizontal");
            c.Wire(level, footway, "Vertical");
            var kerbProfile = Rectangle(c, 0, Canvas.Below(level), 0.15, 0.3);
            Canvas.Set(kerbProfile, "Position", new Plane(P(0, 0.15, 0), Vector3d.ZAxis));
            var along = c.Ifc("Alignment Sweep", Canvas.RightOf(footway, 60), y0);
            c.Wire(footway, along, "Alignment");
            c.Wire(kerbProfile, along, "Profile");
            hidden.Add(along);
            var kerb = Object(c, objects, y0, along, "IfcKerb", "Kerb");
            c.Group("6. A kerb swept along a level alignment: the profile is across it, X to the right, Y up (written along the alignment in IFC 4.3)", Canvas.Colours.Ifc,
                layout, level, footway, kerbProfile, along, kerb);

            // 7. Spatial structure and the two files.
            x = Canvas.RightOf(kind, 120);
            var storey = c.Ifc("Storey", x, Top);
            Canvas.Set(storey, "Name", "Ground floor");
            foreach (var element in new[] { column, beam, slab, wall, gardenWall, planter, bench, rail }) c.Wire(element, storey, "Elements");
            Canvas.Input(storey, "Elements").DataMapping = GH_DataMapping.Flatten;
            var building = c.Ifc("Building", Canvas.RightOf(storey), Top);
            Canvas.Set(building, "Name", "Pavilion");
            c.Wire(storey, building, "Storeys");
            var site = c.Ifc("Site", Canvas.RightOf(building), Top);
            c.Wire(building, site, "Facilities");
            c.Wire(kerb, site, "Elements");
            var project = c.Ifc("Project", Canvas.RightOf(site), Top);
            Canvas.Set(project, "Name", "Parametric geometry");
            c.Wire(site, project, "Sites");
            c.Wire(footway, project, "Alignments");
            c.Group("7. The pavilion in a storey (flattened), the kerb on the site, the alignment in the project", Canvas.Colours.Ifc, storey, building, site, project);

            var solids = WriteFile(c, Canvas.RightOf(project, 80), Top, project, IfcName, group: false);
            var meshes = WriteFile(c, Canvas.RightOf(project, 80), Canvas.Below(solids, 160), project, IfcName + " meshes only", group: false);
            Canvas.Set(meshes, "Meshes Only", true);
            c.Group("8. Written as solids, and again with Meshes Only: every body faceted, as 1.1 wrote it; boxes, axes and footprints as before", Canvas.Colours.Output,
                solids, meshes);

            // The objects show the solids; the components that make them are hidden.
            foreach (var o in hidden) ((IGH_PreviewObject)o).Hidden = true;
        }

        private static Point3d P(double x, double y, double z) => new Point3d(x, y, z);

        /// <summary>A rectangle profile.</summary>
        private static IGH_DocumentObject Rectangle(Canvas c, float x, float y, double width, double height)
        {
            var profile = c.Ifc("Profile", x, y);
            Canvas.Set(profile, "XDim", width);
            Canvas.Set(profile, "YDim", height);
            return profile;
        }

        /// <summary>An Extrusion of the profile from each of the positions.</summary>
        private static IGH_DocumentObject Extrusion(Canvas c, float x, float y, IGH_DocumentObject profile, double depth, params Plane[] positions)
        {
            var extrusion = c.Ifc("Extrusion", x, y);
            c.Wire(profile, extrusion, "Profile");
            Canvas.Set(extrusion, "Position", positions.Cast<object>().ToArray());
            Canvas.Set(extrusion, "Depth", depth);
            return extrusion;
        }

        /// <summary>A closed rectangle at height <paramref name="z"/>.</summary>
        private static Curve Outline(double x0, double y0, double x1, double y1, double z) =>
            new PolylineCurve(new[] { P(x0, y0, z), P(x1, y0, z), P(x1, y1, z), P(x0, y1, z), P(x0, y0, z) });
    }
}
