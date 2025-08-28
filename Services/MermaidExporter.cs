using System;

namespace Scout.Services;

public sealed class MermaidExporter : IArchExporter
{
    public string Export(ScanGraph g)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("flowchart LR");
        foreach (var n in g.Nodes)
        {
            var badge = n.Layer is null ? n.Kind : $"{n.Kind}|{n.Layer}";
            sb.AppendLine($"  {San(n.Id)}[\"{n.Name}<br/>{badge}\"]");
        }
        foreach (var e in g.Edges)
            sb.AppendLine($"  {San(e.From)} -->|{e.Kind}:{e.Weight}| {San(e.To)}");
        return sb.ToString();

        static string San(string s) => s.Replace(":", "_").Replace("-", "_");
    }
}