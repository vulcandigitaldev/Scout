using System;

namespace Scout.Services;

public sealed class ScanOptions
{
    public string SolutionOrProjectPath { get; init; } = default!;
    public bool IncludeTypeLevelEdges { get; init; } = false;
    public bool IncludePackageReferences { get; init; } = true;
    public bool Parallelize { get; init; } = true;
    public int MaxEdgesPerNode { get; init; } = 500; // guardrails
}