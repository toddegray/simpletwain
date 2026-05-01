// SPDX-License-Identifier: MIT
using System;
using Microsoft.Extensions.Logging;

namespace SimpleTwain;

/// <summary>Construction-time configuration for <see cref="TwainSession"/>.
/// Defaults are sensible -- most consumers only need to set
/// <see cref="ApplicationName"/>.</summary>
public sealed record TwainSessionOptions
{
    /// <summary>Identifies your app to the TWAIN driver. Some drivers gate
    /// behavior on this string. Don't lie.</summary>
    public string ApplicationName { get; init; } = "SimpleTwain App";

    public string Manufacturer { get; init; } = "SimpleTwain";

    public Version ApplicationVersion { get; init; } = new(1, 0);

    public TwainHostMode HostMode { get; init; } = TwainHostMode.Auto;

    /// <summary>How long <see cref="TwainSession.CreateAsync"/> waits for
    /// the out-of-process host to start and acknowledge the first
    /// heartbeat. 10s handles slow disks and AV scanners.</summary>
    public TimeSpan HostStartupTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Optional logger. When null, no logging happens (the host
    /// still writes its own rolling log to %LOCALAPPDATA%\SimpleTwain\logs).
    /// Library does not pull in a logging framework as a transitive
    /// dependency beyond Microsoft.Extensions.Logging.Abstractions.</summary>
    public ILogger? Logger { get; init; }

    /// <summary>When true, the session bypasses the real TWAIN DSM and
    /// produces synthetic test pages instead. The entire pipeline -- host
    /// process, IPC, memory-mapped file image transfer, ScannedPage
    /// delivery -- is exercised against real bytes; only the
    /// vendor-driver call is replaced. Useful for: smoke-testing a
    /// SimpleTwain integration before scanner hardware is plugged in,
    /// CI/headless test environments, and the SimpleTwain test suite
    /// itself. The synthetic scanner is named "SimpleTwain Synthetic
    /// Scanner" in <see cref="ScannerInfo"/>.</summary>
    public bool UseSyntheticScanner { get; init; }
}
