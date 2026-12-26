"""Profile outlines drawn by IfcOpenShell, as reference data for the IfcHopper profile tests.

The IFC specification defines most parameterized profiles only through figures, so IfcHopper.Core follows IfcOpenShell where a figure
leaves a choice open. This script draws each case with IfcOpenShell and writes the outline as line segments, in metres, to
IfcHopper.Tests/ProfileReference/ifcopenshell-outlines.txt. The tests build the same profiles with the Core constructors and check that
both outlines lie within a small distance of each other.

Run it again after changing the cases or updating IfcOpenShell (tested with 0.9.0):

    python -I tools/ProfileReference/generate.py

Attribute values are in metres and radians; each IFC file the script makes in memory has SI units (metre, radian).
"""

import math
import os
import sys

import ifcopenshell
import ifcopenshell.geom

DEG = math.pi / 180

# name: (schema, IFC type, attributes, position (x, y, angle) or None)
CASES = {
    "Rectangle": ("IFC4X3_ADD2", "IfcRectangleProfileDef", {"XDim": 0.2, "YDim": 0.3}, None),
    "RoundedRectangle": ("IFC4X3_ADD2", "IfcRoundedRectangleProfileDef", {"XDim": 0.2, "YDim": 0.3, "RoundingRadius": 0.03}, None),
    "RectangleHollow_Inner": ("IFC4X3_ADD2", "IfcRectangleHollowProfileDef", {"XDim": 0.2, "YDim": 0.3, "WallThickness": 0.01, "InnerFilletRadius": 0.008}, None),
    "RectangleHollow_Both": ("IFC4X3_ADD2", "IfcRectangleHollowProfileDef",
                             {"XDim": 0.2, "YDim": 0.3, "WallThickness": 0.01, "InnerFilletRadius": 0.008, "OuterFilletRadius": 0.018}, None),
    "CircleHollow": ("IFC4X3_ADD2", "IfcCircleHollowProfileDef", {"Radius": 0.05, "WallThickness": 0.005}, None),
    "Ellipse": ("IFC4X3_ADD2", "IfcEllipseProfileDef", {"SemiAxis1": 0.06, "SemiAxis2": 0.03}, None),
    "Trapezium": ("IFC4X3_ADD2", "IfcTrapeziumProfileDef", {"BottomXDim": 0.2, "TopXDim": 0.1, "YDim": 0.3, "TopXOffset": 0.03}, None),
    "Trapezium_NegativeOffset": ("IFC4X3_ADD2", "IfcTrapeziumProfileDef", {"BottomXDim": 0.2, "TopXDim": 0.1, "YDim": 0.3, "TopXOffset": -0.05}, None),
    "Trapezium_WideTop": ("IFC4X3_ADD2", "IfcTrapeziumProfileDef", {"BottomXDim": 0.1, "TopXDim": 0.2, "YDim": 0.3, "TopXOffset": 0.02}, None),
    "I": ("IFC4X3_ADD2", "IfcIShapeProfileDef", {"OverallWidth": 0.2, "OverallDepth": 0.3, "WebThickness": 0.01, "FlangeThickness": 0.02}, None),
    "I_All": ("IFC4X3_ADD2", "IfcIShapeProfileDef",
              {"OverallWidth": 0.2, "OverallDepth": 0.3, "WebThickness": 0.01, "FlangeThickness": 0.02, "FilletRadius": 0.012,
               "FlangeEdgeRadius": 0.004, "FlangeSlope": 8 * DEG}, None),
    "I_Positioned": ("IFC4X3_ADD2", "IfcIShapeProfileDef",
                     {"OverallWidth": 0.2, "OverallDepth": 0.3, "WebThickness": 0.01, "FlangeThickness": 0.02, "FilletRadius": 0.015},
                     (0.05, -0.02, 0.3)),
    "AsymmetricI_All": ("IFC4X3_ADD2", "IfcAsymmetricIShapeProfileDef",
                        {"BottomFlangeWidth": 0.2, "OverallDepth": 0.3, "WebThickness": 0.01, "BottomFlangeThickness": 0.02,
                         "BottomFlangeFilletRadius": 0.01, "TopFlangeWidth": 0.1, "TopFlangeThickness": 0.015, "TopFlangeFilletRadius": 0.008,
                         "BottomFlangeEdgeRadius": 0.004, "BottomFlangeSlope": 8 * DEG, "TopFlangeEdgeRadius": 0.003, "TopFlangeSlope": 4 * DEG}, None),
    "L": ("IFC4X3_ADD2", "IfcLShapeProfileDef", {"Depth": 0.3, "Width": 0.1, "Thickness": 0.01}, None),
    "L_All": ("IFC4X3_ADD2", "IfcLShapeProfileDef",
              {"Depth": 0.15, "Width": 0.1, "Thickness": 0.012, "FilletRadius": 0.012, "EdgeRadius": 0.005, "LegSlope": 3 * DEG}, None),
    "L_Equal": ("IFC4X3_ADD2", "IfcLShapeProfileDef", {"Depth": 0.1, "Thickness": 0.01, "FilletRadius": 0.01}, None),
    "T": ("IFC4X3_ADD2", "IfcTShapeProfileDef", {"Depth": 0.3, "FlangeWidth": 0.2, "WebThickness": 0.01, "FlangeThickness": 0.02}, None),
    # FlangeSlope is left out: IfcOpenShell 0.9 offsets it by the whole web thickness instead of half (see TShapeProfile), so the
    # tests check it against the IFC figure instead.
    "T_Radii_WebSlope": ("IFC4X3_ADD2", "IfcTShapeProfileDef",
                         {"Depth": 0.3, "FlangeWidth": 0.2, "WebThickness": 0.012, "FlangeThickness": 0.02, "FilletRadius": 0.012,
                          "FlangeEdgeRadius": 0.005, "WebEdgeRadius": 0.003, "WebSlope": 1 * DEG}, None),
    "U": ("IFC4X3_ADD2", "IfcUShapeProfileDef", {"Depth": 0.3, "FlangeWidth": 0.1, "WebThickness": 0.01, "FlangeThickness": 0.02}, None),
    "U_All": ("IFC4X3_ADD2", "IfcUShapeProfileDef",
              {"Depth": 0.3, "FlangeWidth": 0.1, "WebThickness": 0.01, "FlangeThickness": 0.016, "FilletRadius": 0.012, "EdgeRadius": 0.005,
               "FlangeSlope": 8 * DEG}, None),
    "C": ("IFC4X3_ADD2", "IfcCShapeProfileDef", {"Depth": 0.3, "Width": 0.1, "WallThickness": 0.01, "Girth": 0.03}, None),
    "C_Fillet": ("IFC4X3_ADD2", "IfcCShapeProfileDef", {"Depth": 0.3, "Width": 0.1, "WallThickness": 0.01, "Girth": 0.03, "InternalFilletRadius": 0.008}, None),
    "Z": ("IFC4X3_ADD2", "IfcZShapeProfileDef", {"Depth": 0.3, "FlangeWidth": 0.1, "WebThickness": 0.01, "FlangeThickness": 0.02}, None),
    "Z_Radii": ("IFC4X3_ADD2", "IfcZShapeProfileDef",
                {"Depth": 0.3, "FlangeWidth": 0.1, "WebThickness": 0.01, "FlangeThickness": 0.02, "FilletRadius": 0.012, "EdgeRadius": 0.005}, None),
    "CraneRailA": ("IFC2X3", "IfcCraneRailAShapeProfileDef",
                   {"OverallHeight": 0.15, "BaseWidth2": 0.15, "Radius": 0.005, "HeadWidth": 0.07, "HeadDepth2": 0.045, "HeadDepth3": 0.03,
                    "WebThickness": 0.03, "BaseWidth4": 0.1, "BaseDepth1": 0.01, "BaseDepth2": 0.04, "BaseDepth3": 0.02}, None),
}


def new_file(schema):
    f = ifcopenshell.file(schema=schema)
    units = [f.createIfcSIUnit(None, "LENGTHUNIT", None, "METRE"), f.createIfcSIUnit(None, "PLANEANGLEUNIT", None, "RADIAN")]
    f.createIfcProject(ifcopenshell.guid.new(), None, "Profiles", None, None, None, None, None, f.createIfcUnitAssignment(units))
    return f


def position(f, value):
    if value is None:
        if f.schema == "IFC2X3":  # Position is mandatory in IFC2X3.
            return f.createIfcAxis2Placement2D(f.createIfcCartesianPoint((0.0, 0.0)), None)
        return None
    x, y, angle = value
    return f.createIfcAxis2Placement2D(f.createIfcCartesianPoint((x, y)), f.createIfcDirection((math.cos(angle), math.sin(angle))))


def outline(schema, ifc_type, attributes, placement):
    """Boundary segments (pairs of XY points) of the bottom cap of a unit extrusion of the profile."""
    f = new_file(schema)
    profile = f.create_entity(ifc_type, ProfileType="AREA", Position=position(f, placement), **attributes)
    solid = f.createIfcExtrudedAreaSolid(profile, f.createIfcAxis2Placement3D(f.createIfcCartesianPoint((0.0, 0.0, 0.0)), None, None),
                                         f.createIfcDirection((0.0, 0.0, 1.0)), 1.0)
    shape = ifcopenshell.geom.create_shape(ifcopenshell.geom.settings(), solid)
    verts, faces = shape.verts, shape.faces
    points = [(verts[i], verts[i + 1], verts[i + 2]) for i in range(0, len(verts), 3)]
    count = {}
    for i in range(0, len(faces), 3):
        triangle = faces[i:i + 3]
        if any(abs(points[v][2]) > 1e-9 for v in triangle):
            continue
        for a, b in ((triangle[0], triangle[1]), (triangle[1], triangle[2]), (triangle[2], triangle[0])):
            key = (min(a, b), max(a, b))
            count[key] = count.get(key, 0) + 1
    edges = [key for key, n in count.items() if n == 1]
    if not edges:
        raise RuntimeError("IfcOpenShell drew no outline")
    return [[round(points[a][0], 9), round(points[a][1], 9), round(points[b][0], 9), round(points[b][1], 9)] for a, b in sorted(edges)]


def main():
    root = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    target = os.path.join(root, "IfcHopper.Tests", "ProfileReference", "ifcopenshell-outlines.txt")
    # A line format, so the tests need no JSON library on .NET Framework 4.8:
    #   case <name> <schema> <IFC type>
    #   position <x> <y> <angle>        (only when the profile has a Position)
    #   attribute <name> <value>
    #   segment <x1> <y1> <x2> <y2>
    lines = [
        "# Generated by tools/ProfileReference/generate.py; do not edit.",
        f"# IfcOpenShell {ifcopenshell.version}. Metres and radians.",
    ]
    for name, (schema, ifc_type, attributes, placement) in CASES.items():
        lines.append(f"case {name} {schema} {ifc_type}")
        if placement:
            lines.append("position " + " ".join(repr(v) for v in placement))
        lines.extend(f"attribute {key} {value!r}" for key, value in attributes.items())
        lines.extend("segment " + " ".join(repr(c) for c in segment) for segment in outline(schema, ifc_type, attributes, placement))
    with open(target, "w", encoding="utf-8", newline="\n") as stream:
        stream.write("\n".join(lines) + "\n")
    print(f"{len(CASES)} cases written to {target}")


if __name__ == "__main__":
    sys.exit(main())
