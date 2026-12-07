using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Grasshopper;
using Grasshopper.Kernel;
using IfcHopper.Types;
using Rhino;

namespace IfcHopper.Components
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
        private static double _metresPerUnit;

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
            _metresPerUnit = DocumentUnits.MetresPerUnit();
            RhinoDoc.DocumentPropertiesChanged += OnDocumentPropertiesChanged;
        }

        private static void OnDocumentPropertiesChanged(object sender, DocumentEventArgs e)
        {
            // Conversions use the active document (#33 tracks resolving units from the owning document).
            if (e.Document != RhinoDoc.ActiveDoc) return;
            var scale = DocumentUnits.MetresPerUnit();
            if (scale == _metresPerUnit) return;
            _metresPerUnit = scale;
            var server = Instances.DocumentServer;
            if (server == null) return;
            foreach (GH_Document document in server)
                foreach (var obj in document.Objects)
                    foreach (var parameter in ElementParams(obj))
                        parameter.PrepareMeshes();
        }

        private static IEnumerable<ElementParam> ElementParams(IGH_DocumentObject obj) =>
            obj is ElementParam parameter ? new[] { parameter }
            : obj is IGH_Component component ? component.Params.Output.OfType<ElementParam>()
            : Enumerable.Empty<ElementParam>();
    }
}
