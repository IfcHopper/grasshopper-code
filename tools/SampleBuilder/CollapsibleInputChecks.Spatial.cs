using System;
using System.Linq;
using Grasshopper;
using Grasshopper.Kernel;

using static SampleBuilder.HostCheck;

namespace SampleBuilder
{
    internal static partial class CollapsibleInputChecks
    {
        private static void CheckSpatialContracts()
        {
            // Saved definitions use the component GUID and the registered parameter order.
            var contracts = new[]
            {
                ("e2d5f8a3-91c6-4b7e-8a20-3f6d1c9b5e74", "Name|Description|Sites|Facilities|Contexts|Units|Georeference|Property Sets|Classifications|GlobalId|Alignments", "Project", 1),
                ("7c5d2a9e-0f64-4b18-a3c7-d8e1f6b4029a", "Name|Description|Sites|Facilities|Spaces|Elements|Property Sets|Classifications|Placement|GlobalId", "Site", -1),
                ("a6c3d9e2-4b81-4f57-9d0e-28f5b7c1a4d6", "Name|Description|Elevation|Spaces|Elements|Property Sets|Classifications|GlobalId", "Storey", -1),
                ("e7113307-9566-4c50-8150-a5f8f24551a2", "Name|Description|Type|Spaces|Elements|Property Sets|Classifications|Placement|GlobalId", "Space", -1),
                ("4b1e6c8a-f37d-4a95-9e2b-d6c0a8f5e914", "Name|Description|Type|Usage|Parts|Spaces|Elements|Property Sets|Classifications|Placement|GlobalId|Alignments", "Facility Part", -1),
                ("5d1c8e3a-b7f2-4964-a0d5-e9c3f6b2a871", "Class|Name|Description|Type|Geometry|Colour|Parts|Openings|Material|Property Sets|Classifications|Element Type|Placement|GlobalId|Tag|Attribute Names|Attribute Values", "Object", 2),
                ("c0b82889-5602-4fca-abdc-cb533267cdce", "Class|Name|Description|Type|Geometry|Colour|Parts|Openings|Material|Property Sets|Classifications|Element Type|Placement|GlobalId|Tag|Attribute Names|Attribute Values|Axis|Footprint", "Object", 2),
                ("3e7a1d9c-b2f6-48c5-a1e3-6b9f0d4c7e28", "Object|Name|Description|Type|Geometry|Colour|Parts|Openings|Material|Property Sets|Classifications|Element Type|Placement|Tag|Attribute Names|Attribute Values", "Object", 1),
                ("07779e72-aab2-46e7-9fc1-fca88c27f7ea", "Object|Name|Description|Type|Geometry|Colour|Parts|Openings|Material|Property Sets|Classifications|Element Type|Placement|Tag|Attribute Names|Attribute Values|Axis|Footprint", "Object", 1),
                ("0c7e3a95-f218-4b6d-a4e9-b5d1c8f2a637", "Project|Name|Description|Sites|Facilities|Contexts|Units|Georeference|Property Sets|Classifications|Alignments", "Project", 1),
                ("8b4d1f6e-2a93-4c75-9e08-d7c3b5a1f264", "Site|Name|Description|Sites|Facilities|Spaces|Elements|Property Sets|Classifications|Placement", "Site", 1),
                ("d3a96f2b-5e17-4c08-b4d2-1f8e7a6c9b45", "Facility|Name|Description|Type|Storeys|Parts|Spaces|Elements|Property Sets|Classifications|Placement|Alignments", "Facility", 1),
                ("a85e2c7d-4f9b-46e1-b3a0-9d6c1e8f4b72", "Part|Name|Description|Type|Usage|Parts|Spaces|Elements|Property Sets|Classifications|Placement|Alignments", "Part", 1),
                ("2d4598b0-4d8b-431a-b491-76cb62797204", "Space|Name|Description|Type|Spaces|Elements|Property Sets|Classifications|Placement", "Space", 1),
                ("6f2b8c4e-a175-4d39-8e6a-c0b4d9f3e218", "Storey|Name|Description|Elevation|Spaces|Elements|Property Sets|Classifications", "Storey", 1),
                ("8f3668e6-90a2-4806-95b6-bb840425564a", "Start|Types|Lengths|Start Radii|End Radii|Curve|Gravity Heights", "Layout", 0),
                ("bed987ea-1580-4872-bdad-0804c381959f", "Start Height|Types|Lengths|Start Gradients|End Gradients|Radii|Curve|End Radii", "Layout", 0),
                ("a97433a9-86da-40d3-9feb-2fbfb37891cb", "Types|Lengths|Start Cant Left|End Cant Left|Start Cant Right|End Cant Right|Rail Head Distance", "Layout", -1),
                ("8cc28d3c-9137-4103-bc05-1d9c37bfcc95", "Name|Description|Type|Horizontal|Vertical|Cant|Start Station|Property Sets|Classifications|GlobalId|Referents|Alignments", "Alignment", -1),
                ("5f0e2b7a-c814-4d69-a3f5-96b1d7e8402c", "Alignment|Name|Description|Type|Horizontal|Vertical|Cant|Start Station|Referents|Property Sets|Classifications|Alignments", "Alignment", 1),
                ("c4b07d1e-58f3-4a92-9e6d-2f71a80b3c65", "Name|Description|Type|Distance|Station|Property Sets|Classifications|GlobalId", "Referent", -1),
                ("ab24b0e4-e401-4f9b-94fc-7da73fbb06bf", "Curve|Tolerance|Transition|Min Length", "Layout|Deviation", -1),
                ("7ee84710-9572-42c0-a937-8d4982e9fda0", "Name|Description|Distance|Side|Width|Transition|Station|Property Sets|Classifications|GlobalId", "Referent", -1),
                ("371a6fc9-9bb8-453e-84b1-710887343697", "Name|Description|Distance|Side|Superelevation|Station|Property Sets|Classifications|GlobalId", "Referent", -1),
                ("e9b13ad0-c8d3-43a8-ab23-b94d49428b8e", "Referents|Left Name|Right Name|Type", "Left|Right", 3),
                ("be08d73b-ccd1-40bc-a0f4-c70d9bb23311", "Name|Description|Type|Distances|Lateral|Vertical|Property Sets|Classifications|GlobalId|Referents|Perpendicular", "Alignment", -1),
                ("a2f7d5c8-1e93-4b6a-8d4f-07b3e9c1a586", "Project", "Name|Description|GlobalId|Sites|Facilities|Contexts|Units|Georeference|Property Sets|Classifications|Alignments", 1),
                ("3c9e1f6b-a4d8-4275-9b3e-e6a0c2d7f491", "Site", "Name|Description|GlobalId|Sites|Facilities|Spaces|Elements|Property Sets|Classifications|Placement|Linear Placement", 1),
                ("f6b0a3d9-7c25-4e18-a9d1-5e2c8b4f7036", "Facility", "Name|Description|GlobalId|Class|Type|Storeys|Parts|Spaces|Elements|Property Sets|Classifications|Placement|Linear Placement|Alignments", 1),
                ("1b5f8d2e-c63a-4f97-8e0b-d4a9c7e2f158", "Part", "Name|Description|GlobalId|Class|Type|Usage|Parts|Spaces|Elements|Property Sets|Classifications|Placement|Linear Placement|Alignments", 1),
                ("1b5e45b5-8342-40c4-acf0-c6453d5725b2", "Space", "Name|Description|GlobalId|Type|Spaces|Elements|Property Sets|Classifications|Placement|Linear Placement", 1),
                ("8e2d6b1c-f94a-4307-b5e8-a1c7d3f9e264", "Storey", "Name|Description|GlobalId|Elevation|Spaces|Elements|Property Sets|Classifications|Placement", 1)
            };

            foreach (var (id, inputs, outputs, required) in contracts)
            {
                var proxy = Instances.ComponentServer.ObjectProxies.Single(p => p.Guid == new Guid(id));
                var component = (GH_Component)proxy.CreateInstance();
                Require(component.Params.Input.Select(p => p.Name).SequenceEqual(inputs.Split('|')), $"{component.Name} input layout changed.");
                Require(component.Params.Output.Select(p => p.Name).SequenceEqual(outputs.Split('|')), $"{component.Name} output layout changed.");
                if (required >= 0)
                    Require(component.Params.Input.Select((p, index) => p.Optional == (index >= required)).All(matches => matches),
                        $"{component.Name} input optionality changed.");
            }
        }
    }
}
