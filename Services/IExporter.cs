using System;

namespace Scout.Services;

public interface IArchExporter { string Export(ScanGraph graph); }