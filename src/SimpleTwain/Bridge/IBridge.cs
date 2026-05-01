// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleTwain.Bridge;

/// <summary>Internal interface every TWAIN driving strategy implements.
/// Two real implementations: <see cref="InProcessBridge"/> for x86
/// consumers, <see cref="OutOfProcessBridge"/> for x64 consumers (and as a
/// crash boundary on x86). A third "fake" implementation lives in tests.</summary>
internal interface IBridge : IAsyncDisposable
{
    Task ConnectAsync(CancellationToken ct);

    Task<IReadOnlyList<ScannerInfo>> ListScannersAsync(CancellationToken ct);

    Task<ScannerInfo?> GetDefaultScannerAsync(CancellationToken ct);

    IAsyncEnumerable<ScannedPage> ScanStreamAsync(ScanRequest request, CancellationToken ct);

    Task ShowConfigDialogAsync(IntPtr ownerHwnd, CancellationToken ct);
}
