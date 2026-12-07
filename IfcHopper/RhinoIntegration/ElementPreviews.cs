using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Grasshopper;
using Grasshopper.Kernel;
using IfcHopper.Types;
using Rhino;

using IfcHopper.Components;

namespace IfcHopper
{
    /// <summary>
    /// Prepares element preview meshes outside the display pipeline when a preview becomes visible after its solve (#55):
    /// when the user turns a preview on, and when the document units change (the cached meshes are in document units).
    /// </summary>
    /// <remarks>
    /// Undoing a preview change does not raise Grasshopper's preview event, and parameters that are not IfcHopper's are not
    /// reached; those draws compute their missing meshes as a fallback (<see cref="CutBodies"/>).
    /// </remarks>
    internal static class ElementPreviews
    {
        private static int _watching;
        private static readonly ConditionalWeakTable<GH_Document, UnitUsage> Usage = new ConditionalWeakTable<GH_Document, UnitUsage>();

        private sealed class UnitUsage
        {
            public readonly ConditionalWeakTable<IfcComponent, object> Components = new ConditionalWeakTable<IfcComponent, object>();
            public double Scale;
        }

        public static void TrackUnits(IfcComponent component, GH_Document definition, DocumentUnits units)
        {
            WatchUnits();
            var usage = Usage.GetValue(definition, _ => new UnitUsage { Scale = units.MetresPerUnit });
            usage.Components.GetValue(component, _ => new object());
        }

        /// <summary>
        /// Prepares the visible element previews of a component or parameter whose preview flag changed. Wire to
        /// <see cref="IGH_DocumentObject.ObjectChanged"/>; Grasshopper raises <see cref="GH_ObjectEventType.Preview"/>
        /// after setting the flag and before redrawing (Grasshopper 8 SDK, GH_ActiveObject preview menu and
        /// GH_Document.SetPreviewFlags/TogglePreviewFlags).
        /// </summary>
        public static void OnObjectChanged(IGH_DocumentObject sender, GH_ObjectChangedEventArgs e)
        {
            if (e.Type != GH_ObjectEventType.Preview) return;
            foreach (var parameter in ElementParams(sender)) parameter.PrepareMeshes();
        }

        /// <summary>
        /// Starts watching document unit changes, once per process. The handler holds no document; it lives as long as the
        /// plugin, like Grasshopper's own document server.
        /// </summary>
        public static void WatchUnits()
        {
            if (Interlocked.Exchange(ref _watching, 1) == 1) return;
            RhinoDoc.DocumentPropertiesChanged += OnDocumentPropertiesChanged;
        }

        private static void OnDocumentPropertiesChanged(object sender, DocumentEventArgs e)
        {
            var server = Instances.DocumentServer;
            if (server == null) return;
            foreach (GH_Document definition in server)
                RefreshUnits(definition, e.Document);
        }

        private static void RefreshUnits(GH_Document definition, RhinoDoc document)
        {
            var units = DocumentUnits.ForDocument(definition);
            if (units.Document?.RuntimeSerialNumber != document.RuntimeSerialNumber) return;
            var usage = Usage.GetValue(definition, _ => new UnitUsage());
            if (usage.Scale == units.MetresPerUnit) return;
            usage.Scale = units.MetresPerUnit;
            foreach (var obj in definition.Objects)
                foreach (var parameter in ElementParams(obj))
                    parameter.PrepareMeshes();

            var components = definition.Objects.OfType<IfcComponent>().Where(component => usage.Components.TryGetValue(component, out _)).ToArray();
            foreach (var component in components) component.ExpireSolution(false);
            if (components.Length > 0) definition.ScheduleSolution(1);
        }

        private static IEnumerable<ElementParam> ElementParams(IGH_DocumentObject obj) =>
            obj is ElementParam parameter ? new[] { parameter }
            : obj is IGH_Component component ? component.Params.Output.OfType<ElementParam>()
            : Enumerable.Empty<ElementParam>();
    }
}
