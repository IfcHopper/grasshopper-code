#if NETFRAMEWORK
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;

namespace IfcHopper
{
    /// <summary>
    /// Binds shared libraries to the single copy Rhino 8 provides when it runs on .NET Framework (#37).
    /// </summary>
    /// <remarks>
    /// In .NET Framework mode every plugin shares one AppDomain, and Rhino.exe.config has no binding redirects. xBIM and
    /// Microsoft.Extensions reference several versions of the libraries below; only a request for the exact version in
    /// Rhino's System folder binds there directly. This handler answers the other requests with the already loaded copy,
    /// or else Rhino's, as a binding redirect would, so no second copy can break type identity. The net48 build does not
    /// ship these libraries (see RhinoProvidedFrameworkAssemblies in IfcHopper.csproj, kept in sync with
    /// <see cref="Names"/>), so no resolver can pick an IfcHopper copy instead. Rhino's copies may be older than the
    /// requested version; Rhino 8.37 passed the IFC read/write samples with them. Rhino's own resolver runs first and
    /// searches plugin folders by name, so another package that ships one of these libraries still takes precedence.
    /// The handler stays registered for the AppDomain's lifetime, as Grasshopper never unloads plugins, and answers
    /// only these names. Remove it, and the build exclusion, if the plugin no longer targets .NET Framework.
    /// </remarks>
    public sealed class RhinoFrameworkAssemblies : GH_AssemblyPriority
    {
        internal static readonly string[] Names =
        {
            "Microsoft.Bcl.AsyncInterfaces", "System.Buffers", "System.Collections.Immutable", "System.Memory",
            "System.Numerics.Vectors", "System.Reflection.Metadata", "System.Runtime.CompilerServices.Unsafe",
            "System.Threading.Tasks.Extensions",
        };

        private static readonly object Sync = new object();
        private static bool _registered;

        /// <summary>Registers the resolver once, before Grasshopper creates IfcHopper's components or icons.</summary>
        public override GH_LoadingInstruction PriorityLoad()
        {
            lock (Sync)
            {
                if (!_registered)
                {
                    AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                    _registered = true;
                }
            }
            return GH_LoadingInstruction.Proceed;
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            string name;
            try { name = new AssemblyName(args.Name).Name; }
            catch (ArgumentException) { return null; }
            catch (FileLoadException) { return null; }
            if (!Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return null;

            var loaded = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));
            if (loaded != null) return loaded;
            // Rhino's System folder is the application base of Rhino.exe. Returning null lets the load fail as before,
            // for example in a host that ships no copy.
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}
#endif
