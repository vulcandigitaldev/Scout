using System;

namespace Scout.Services;

public sealed record Edge(string From, string To, string Kind, int Weight = 1);
