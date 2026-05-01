// SPDX-License-Identifier: MIT
// Net48 doesn't ship IsExternalInit (it was added with .NET 5). We use
// `init` setters in records throughout the public API; supply the marker
// type as a no-runtime-cost polyfill on the older TFM.
#if NETFRAMEWORK || NETSTANDARD2_0
namespace System.Runtime.CompilerServices
{
    using System.ComponentModel;
    [EditorBrowsable(EditorBrowsableState.Never)]
    internal static class IsExternalInit { }
}
#endif
