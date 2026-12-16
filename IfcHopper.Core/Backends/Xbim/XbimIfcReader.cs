using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IfcHopper.Core.IO;
using IfcHopper.Core.Model;
using Xbim.Common;
using Xbim.Common.Configuration;
using Xbim.Common.Model;
using Xbim.Common.Step21;
using Xbim.Ifc4.Interfaces;
using IfcAlignment = Xbim.Ifc4x3.ProductExtension.IfcAlignment;
using Xbim.IO.Parser;
using Xbim.IO.Step21.Parser;

namespace IfcHopper.Core.Backends.Xbim
{
    public class XbimIfcReader : IIfcReader
    {
        private readonly ISchemaInfo _schema;

        public XbimIfcReader() : this(new XbimSchemaInfo()) { }

        public XbimIfcReader(ISchemaInfo schema) => _schema = schema ?? throw new ArgumentNullException(nameof(schema));

        public IfcHeader ReadHeader(string path)
        {
            using var stream = File.OpenRead(path);
            XbimDocumentCache.CheckStepTerminator(stream, Path.GetFileName(path));
            var header = StepModel.LoadStep21Header(stream);
            if (header.FileSchema.Schemas.Count == 0) throw new InvalidDataException("The IFC file has no FILE_SCHEMA declaration.");
            stream.Position = 0;
            var fileName = header.FileName;
            return new IfcHeader
            {
                Description = header.FileDescription.Description.ToList(),
                ImplementationLevel = header.FileDescription.ImplementationLevel,
                Name = fileName.Name,
                TimeStamp = fileName.TimeStamp,
                Author = fileName.AuthorName.ToList(),
                Organization = fileName.Organization.ToList(),
                PreprocessorVersion = fileName.PreprocessorVersion,
                OriginatingSystem = fileName.OriginatingSystem,
                Authorization = fileName.AuthorizationName,
                Schemas = header.FileSchema.Schemas.ToList(),
                ProjectName = ReadProjectName(stream),
            };
        }

        private static string ReadProjectName(Stream stream)
        {
            // IfcProject.Name is the third attribute in each supported schema. The lexer handles
            // comments, multiline declarations and STEP string encoding without building entities.
            var scanner = new Scanner(stream, XbimServices.Current.GetLoggerFactory());
            for (int token = scanner.yylex(); token != (int)Tokens.EOF; token = scanner.yylex())
            {
                if (token != (int)Tokens.ENTITY) continue;
                token = scanner.yylex();
                if (token == '=') token = scanner.yylex();
                if (token != (int)Tokens.TYPE || !string.Equals(scanner.yylval.strVal, "IFCPROJECT", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (scanner.yylex() != '(') return null;
                token = scanner.yylex();
                for (int attribute = 0; attribute < 2; attribute++)
                {
                    if (token == (int)Tokens.EOF || scanner.yylex() != ',') return null;
                    token = scanner.yylex();
                }
                if (token != (int)Tokens.STRING && token != (int)Tokens.MLSTRING && token != (int)Tokens.INVALIDSTRING) return null;
                var name = new PropertyValue();
                name.Init(scanner.yylval.strVal, StepParserType.String);
                return name.StringVal;
            }
            return null;
        }

        public IfcHopperModel Read(string path)
        {
            var model = XbimDocumentCache.Open(path);
            var project = FindProject(model) ?? throw new InvalidDataException("The IFC file has no IfcProject.");
            var fileName = model.Header.FileName;
            var loader = new XbimModelLoader(model, _schema);
            return new IfcHopperModel(loader.LoadProject(project))
            {
                SourcePath = Path.GetFullPath(path),
                SourceSchemas = Array.AsReadOnly(model.Header.FileSchema.Schemas.ToArray()),
                ReadWarnings = XbimDocumentCache.ReadWarnings(model, source => XbimCoordinateChecks.Warnings(model)
                    .Concat(AlignmentWarnings(project)).Concat(ProductWarnings(project)).Concat(XbimAbstractProductChecks.Warnings(model, source))
                    .Concat(loader.PlacementWarnings(model.Instances.OfType<IIfcProduct>())).ToArray()),
                Author = fileName.AuthorName.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a)),
                Organization = fileName.Organization.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o)),
            };
        }

        public IReadOnlyList<string> GetAncestorIds(ModelObject obj)
        {
            if (!(obj?.Source is IIfcObjectDefinition entity)) return null;

            var ancestors = new List<string>();
            for (var parent = Parent(entity); parent != null; parent = Parent(parent))
                ancestors.Insert(0, parent.GlobalId);
            return ancestors;
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetTranslationLimitations(IfcHopperModel model)
        {
            if (!(model.Project.Source is IIfcProject project)) return System.Array.Empty<string>();
            var conversions = project.Model.Instances.OfType<IIfcMapConversion>().ToList();
            if (conversions.Count > 1 || conversions.Any(c => c.ExpressType.Name != "IfcMapConversion"))
                return new[] { "Whole-model translation supports one uniform IfcMapConversion; multiple or scaled map conversions are not supported." };
            var reached = new HashSet<IIfcObjectDefinition>();
            var pending = new Stack<IIfcObjectDefinition>();
            pending.Push(project);
            while (pending.Count > 0)
            {
                var item = pending.Pop();
                if (!reached.Add(item))
                    return new[] { $"'{item.Name}' occurs more than once in the source hierarchy. Whole-model translation requires a tree without cycles or repeated children." };
                foreach (var child in XbimModelLoader.MappedChildren(item)) pending.Push(child);
                if (item is IIfcElement element)
                    foreach (var relation in element.HasOpenings)
                        if (relation.RelatedOpeningElement != null) pending.Push(relation.RelatedOpeningElement);
            }
            if (reached.Any(e => e is IfcAlignment)) return new[] { "Whole-model translation does not support alignments yet." };
            var issues = new List<string>();
            var usedPlacements = new HashSet<IIfcObjectPlacement>();
            foreach (var product in project.Model.Instances.OfType<IIfcProduct>())
            {
                if (!reached.Contains(product))
                {
                    issues.Add($"{product.ExpressType.Name} '{product.Name}' is outside the supported project tree. Whole-model translation is not supported for this file.");
                    break;
                }
                var chain = new HashSet<IIfcObjectPlacement>();
                var placement = product.ObjectPlacement;
                if (placement == null)
                {
                    issues.Add($"{product.ExpressType.Name} '{product.Name}' has no placement. Whole-model translation requires local placements.");
                    break;
                }
                if (!usedPlacements.Add(placement))
                {
                    issues.Add($"'{product.Name}' shares its placement entity with another product. Whole-model translation of shared placements is not supported.");
                    break;
                }
                while (placement is IIfcLocalPlacement local && chain.Add(placement)) placement = local.PlacementRelTo;
                if (placement != null)
                {
                    issues.Add($"{product.ExpressType.Name} '{product.Name}' uses a non-local or cyclic placement chain. Whole-model translation requires local placements.");
                    break;
                }
            }
            return issues;
        }

        /// <summary>The aggregating object, or for elements the containing spatial structure.</summary>
        private static IIfcObjectDefinition Parent(IIfcObjectDefinition entity) =>
            (entity as IIfcFeatureElementSubtraction)?.VoidsElements?.RelatingBuildingElement ??
            (entity is IfcAlignment alignment && XbimModelLoader.IsMisplaced(alignment) ? FindProject(entity.Model) : null) ??
            (IIfcObjectDefinition)entity.Decomposes.FirstOrDefault()?.RelatingObject ??
            (entity as IIfcElement)?.ContainedInStructure.FirstOrDefault()?.RelatingStructure;

        private static IIfcProject FindProject(IModel model) => model.Instances.FirstOrDefault<IIfcProject>();

        private static IEnumerable<string> AlignmentWarnings(IIfcProject project)
        {
            var misplaced = XbimModelLoader.MisplacedAlignments(project).ToList();
            if (misplaced.Count == 0) yield break;
            string Where(IfcAlignment alignment)
            {
                var parent = alignment.ContainedInStructure.Select(r => r.RelatingStructure as IIfcRoot).Concat(alignment.Decomposes.Select(r => r.RelatingObject)).FirstOrDefault(p => p != null);
                return parent == null ? $"'{alignment.Name}' (no parent)" : $"'{alignment.Name}' (in {parent.ExpressType.Name} '{parent.Name}')";
            }
            yield return $"IfcAlignment: {misplaced.Count} alignment(s) are not aggregated to the project, as IFC 4.3 requires: " +
                string.Join(", ", misplaced.Take(5).Select(Where)) + (misplaced.Count > 5 ? ", …" : "") + ". They are read as alignments of the project.";
        }

        // Inspect backend relationships only: do not materialize the lazy Core tree or geometry.
        private static IEnumerable<string> ProductWarnings(IIfcProject project)
        {
            var reached = new HashSet<IIfcObjectDefinition>();
            var pending = new Stack<IIfcObjectDefinition>();
            pending.Push(project);
            while (pending.Count > 0)
            {
                var entity = pending.Pop();
                if (!reached.Add(entity)) continue;
                foreach (var child in XbimModelLoader.MappedChildren(entity)) pending.Push(child);
                if (entity is IfcAlignment) ReachNested(entity);
                if (entity is IIfcElement element)
                    foreach (var relation in element.HasOpenings)
                        if (relation.RelatedOpeningElement != null) pending.Push(relation.RelatedOpeningElement);
            }

            // Layouts, segments and referents belong to their alignment; they are not children in the tree.
            void ReachNested(IIfcObjectDefinition parent)
            {
                foreach (var nested in parent.IsNestedBy.SelectMany(r => r.RelatedObjects))
                    if (reached.Add(nested)) ReachNested(nested);
            }

            foreach (var group in project.Model.Instances.OfType<IIfcProduct>().Where(p => !reached.Contains(p))
                .GroupBy(p => p.ExpressType.Name).OrderBy(g => g.Key, System.StringComparer.Ordinal))
                yield return $"{group.Key}: {group.Count()} product(s) omitted from the IfcHopper model " +
                    "because their class or position in the project hierarchy is unsupported. " +
                    "Check the IFC classification and project relationships in the authoring application and re-export. " +
                    "These products are unavailable for preview, search and schema rebuild export.";
        }
    }
}
