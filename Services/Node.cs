using System;

namespace Scout.Services;

public sealed record Node(string Id, string Kind, string Name, string? Layer = null,
                          string? ProjectPath = null, string? Namespace = null);
