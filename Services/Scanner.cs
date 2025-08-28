using Scout.Services;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Concurrent;

namespace Scout;

public sealed class Scanner
{
    public async Task<ScanGraph> ScanAsync(ScanOptions options, CancellationToken ct = default)
    {
        if (!MSBuildLocator.IsRegistered) MSBuildLocator.RegisterDefaults();

        using var workspace = MSBuildWorkspace.Create();
        workspace.LoadMetadataForReferencedProjects = true;

        Solution solution = options.SolutionOrProjectPath.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            ? await workspace.OpenSolutionAsync(options.SolutionOrProjectPath)
            : (await workspace.OpenProjectAsync(options.SolutionOrProjectPath)).Solution;

        var graph = new ScanGraph();
        var projectIdToNodeId = new Dictionary<ProjectId, string>();

        // Project nodes
        foreach (var proj in solution.Projects)
        {
            var layer = InferLayerFromProjectName(proj.Name);
            var node = new Node(Id: $"proj:{proj.Id.Id}", Kind: "project", Name: proj.Name, Layer: layer, ProjectPath: proj.FilePath);
            graph.Nodes.Add(node);
            projectIdToNodeId[proj.Id] = node.Id;
        }

        // Project reference edges
        foreach (var proj in solution.Projects)
        {
            var from = projectIdToNodeId[proj.Id];
            foreach (var pr in proj.ProjectReferences)
            {
                if (projectIdToNodeId.TryGetValue(pr.ProjectId, out var to))
                    graph.Edges.Add(new Edge(from, to, "project-ref"));
            }
        }

        // Namespace/type coupling
        var edges = new ConcurrentBag<Edge>();
        var parallel = options.Parallelize;
        var projects = solution.Projects.ToList();

        var action = async (Project proj) =>
        {
            var compilation = await proj.GetCompilationAsync(ct);
            if (compilation is null) return;

            // Identify UI/Data/Domain by heuristics within the project
            var layer = graph.Nodes.First(n => n.Id == projectIdToNodeId[proj.Id]).Layer
                        ?? InferLayerFromCompilation(compilation);

            foreach (var doc in proj.Documents.Where(d => d.SourceCodeKind == SourceCodeKind.Regular))
            {
                var syntax = await doc.GetSyntaxRootAsync(ct);
                var model = await doc.GetSemanticModelAsync(ct);
                if (syntax is null || model is null) continue;

                var idNames = syntax.DescendantNodes().OfType<IdentifierNameSyntax>();
                var localEdges = new Dictionary<string, int>();
                var localTypeNodes = new HashSet<string>();     // to avoid dup node adds
                var localTypeEdges = new List<Edge>();          // buffer type edges

                foreach (var id in idNames)
                {
                    // 1) Resolve a symbol; skip locals/params
                    var raw = model.GetSymbolInfo(id).Symbol;
                    if (raw is ILocalSymbol || raw is IParameterSymbol) continue;

                    // 2) Get a named type symbol either from raw or TypeInfo
                    var typeSymbol =
                        raw as INamedTypeSymbol ??
                        model.GetTypeInfo(id).Type as INamedTypeSymbol;

                    if (typeSymbol is null) continue; // not a type reference

                    // 3) Use the TYPE symbol for assembly/name (raw can be null!)
                    var targetAsm = typeSymbol.ContainingAssembly?.Name;
                    if (string.IsNullOrEmpty(targetAsm)) continue;

                    // 4) Get the containing (source) type for the current identifier
                    var containingType = model.GetEnclosingSymbol(id.SpanStart) as INamedTypeSymbol;
                    if (containingType is null) continue;

                    // 5) Project-to-project coupling (skip self)
                    var targetProjectNode = graph
                        .Nodes
                        .FirstOrDefault(n => n.Kind == "project" &&
                                             string.Equals(n.Name, targetAsm, StringComparison.OrdinalIgnoreCase));
                    if (targetProjectNode is null) continue;

                    var fromId = projectIdToNodeId[proj.Id];
                    var toId = targetProjectNode.Id;
                    if (fromId != toId)
                    {
                        var key = $"{fromId}->{toId}";
                        if (!localEdges.TryAdd(key, 1)) localEdges[key]++;
                    }

                    // 6) Optional: type-level edges
                    if (options.IncludeTypeLevelEdges)
                    {
                        var sourceName = containingType.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                        var targetName = typeSymbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);

                        var sourceNodeId = $"type:{sourceName}";
                        var targetNodeId = $"type:{targetName}";

                        // Buffer nodes/edge locally (no global writes yet)
                        localTypeNodes.Add(sourceNodeId);
                        localTypeNodes.Add(targetNodeId);
                        localTypeEdges.Add(new Edge(sourceNodeId, targetNodeId, "type-usage"));
                    }
                }
                // merge buffered results safely
                if (options.IncludeTypeLevelEdges && (localTypeNodes.Count > 0 || localTypeEdges.Count > 0))
                {
                    lock (graph)
                    {
                        // add nodes if not present
                        foreach (var nodeId in localTypeNodes)
                        {
                            // quick existence check
                            if (!graph.Nodes.Any(n => n.Id == nodeId))
                            {
                                // recover display + namespace from the id ("type:Full.Name")
                                var display = nodeId.AsSpan().Slice("type:".Length).ToString();
                                var lastDot = display.LastIndexOf('.');
                                var ns = lastDot > 0 ? display.Substring(0, lastDot) : null;

                                graph.Nodes.Add(new Node(nodeId, "type", display, Namespace: ns));
                            }
                        }
                        // add edges
                        graph.Edges.AddRange(localTypeEdges);
                    }
                }
                // finally add namespace-coupling edges
                foreach (var kvp in localEdges.Take(options.MaxEdgesPerNode))
                {
                    var parts = kvp.Key.Split("->", 2);
                    edges.Add(new Edge(parts[0], parts[1], "namespace-coupling", kvp.Value));
                }
            }
        };

        if (parallel)
            await Parallel.ForEachAsync(projects, ct, async (p, token) => await action(p));
        else
            foreach (var p in projects) await action(p);

        foreach (var e in edges) graph.Edges.Add(e);

        // Basic metrics
        graph.Metrics["ProjectCount"] = graph.Nodes.Count(n => n.Kind == "project");
        graph.Metrics["EdgeCount"] = graph.Edges.Count;

        return graph;
    }

    private static string? InferLayerFromProjectName(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("web") || n.Contains("api") || n.Contains("ui") || n.Contains("presentation")) return "UI";
        if (n.Contains("data") || n.Contains("infra") || n.Contains("repository")) return "Data";
        if (n.Contains("domain") || n.Contains("core") || n.Contains("application")) return "Domain";
        return null;
    }

    private static string? InferLayerFromCompilation(Compilation c)
    {
        // Lightweight heuristic: presence of known base types
        var hasController = c.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase") is not null;
        if (hasController) return "UI";
        var hasDbContext = c.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext") is not null;
        if (hasDbContext) return "Data";
        return null;
    }
}