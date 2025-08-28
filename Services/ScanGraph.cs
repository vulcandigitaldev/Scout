using System;

namespace Scout.Services;

public sealed class ScanGraph
{
    public List<Node> Nodes { get; } = [];
    public List<Edge> Edges { get; } = [];
    public Dictionary<string, object> Metrics { get; } = new();
}
