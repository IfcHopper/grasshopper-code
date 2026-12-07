using System.Collections.Generic;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;

namespace IfcHopper.Tests
{
    internal static class TestModel
    {
        public static IEnumerable<ModelObject> Descendants(ModelObject parent) =>
            parent.Children.SelectMany(child => new[] { child }.Concat(Descendants(child)));

        public static Storey FirstStorey(IfcHopperModel model) => FirstStorey(model.Project);

        public static Storey FirstStorey(Project project) => ((Building)project.Sites[0].Facilities[0]).Storeys[0];

        public static Dictionary<string, Element> ElementsByName(IfcHopperModel model) =>
            FirstStorey(model).Elements.ToDictionary(element => element.Name);

        public static Dictionary<string, Element> ElementsByName(string path) => ElementsByName(IfcBackend.Reader.Read(path));

        public static IfcHopperModel WithElements(params Element[] elements)
        {
            var model = IfcHopperModel.CreateDefault();
            FirstStorey(model).Elements.AddRange(elements);
            return model;
        }
    }
}
