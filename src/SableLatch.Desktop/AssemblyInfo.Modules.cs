using System.Runtime.CompilerServices;
[assembly: InternalsVisibleTo("SableLatch.ModuleTests")]
// Resolve native imports from System32 only, never from the writable app folder.
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
