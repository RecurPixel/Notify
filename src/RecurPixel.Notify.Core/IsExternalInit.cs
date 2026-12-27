#if !NET5_0_OR_GREATER
// This shim is required to use 'init' setters in netstandard2.1.
// The type is built into .NET 5+ and must not be duplicated on net8.0/net10.0.

namespace System.Runtime.CompilerServices;

internal static class IsExternalInit { }
#endif