using System;
using GH_IO.Serialization;
using Grasshopper.Kernel;

namespace IfcHopper.Components
{
    /// <summary>
    /// Replaces a hidden old version of a component with its new version in an open definition (Grasshopper's Solution &gt; Upgrade
    /// Components), as docs/DEVELOPMENT.md (Compatibility after 1.0) asks for components whose inputs or outputs change meaning.
    /// </summary>
    /// <remarks>
    /// Both versions have the same inputs and outputs in the same order, so the new one reads what the old one writes: values, names,
    /// shown inputs and other saved choices come along. The wires are then moved from the old parameters to the new ones.
    /// </remarks>
    public abstract class ComponentUpgrade<TOld, TNew> : IGH_UpgradeObject
        where TOld : IGH_Component, new()
        where TNew : IGH_Component, new()
    {
        public Guid UpgradeFrom => new TOld().ComponentGuid;

        public Guid UpgradeTo => new TNew().ComponentGuid;

        /// <summary>The date of the 1.2 versions.</summary>
        public DateTime Version => new DateTime(2026, 12, 22);

        public IGH_DocumentObject Upgrade(IGH_DocumentObject target, GH_Document document)
        {
            if (!(target is IGH_Component old) || old.ComponentGuid != UpgradeFrom) return null;
            var upgraded = Replace(old);
            if (upgraded == null) return null;
            document.AddObject(upgraded, false);
            document.RemoveObject(old, false);
            return upgraded;
        }

        /// <summary>The new version of <paramref name="old"/>, with its saved state and wires; <paramref name="old"/> keeps its parameters until removed.</summary>
        internal static IGH_Component Replace(IGH_Component old)
        {
            var upgraded = new TNew();
            upgraded.CreateAttributes();
            var archive = new GH_LooseChunk("Upgrade");
            if (!old.Write(archive)) return null;
            if (!upgraded.Read(archive)) return null;
            // Read restored the old identity; the old component is removed afterwards, but a fresh one avoids any clash meanwhile.
            upgraded.NewInstanceGuid();
            upgraded.Attributes.Pivot = old.Attributes.Pivot;
            for (int i = 0; i < Math.Min(old.Params.Input.Count, upgraded.Params.Input.Count); i++)
            {
                upgraded.Params.Input[i].NewInstanceGuid();
                upgraded.Params.Input[i].RemoveAllSources();
                GH_UpgradeUtil.MigrateSources(old.Params.Input[i], upgraded.Params.Input[i]);
            }
            for (int i = 0; i < Math.Min(old.Params.Output.Count, upgraded.Params.Output.Count); i++)
            {
                upgraded.Params.Output[i].NewInstanceGuid();
                GH_UpgradeUtil.MigrateRecipients(old.Params.Output[i], upgraded.Params.Output[i]);
            }
            upgraded.Attributes.ExpireLayout();
            return upgraded;
        }
    }
}
