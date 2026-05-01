// SPDX-License-Identifier: MIT
using System;

namespace SimpleTwain;

/// <summary>Base class for every exception SimpleTwain raises.</summary>
public class TwainException : Exception
{
    public TwainException() { }
    public TwainException(string message) : base(message) { }
    public TwainException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The out-of-process host died, never started, or stopped
/// responding to heartbeats. Always wraps an underlying cause; the host's
/// log file in %LOCALAPPDATA%\SimpleTwain\logs\ has full detail.</summary>
public class TwainHostException : TwainException
{
    public TwainHostException(string message) : base(message) { }
    public TwainHostException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>The requested scanner ID isn't registered with the TWAIN DSM.
/// <see cref="TwainSession.ListScannersAsync"/> returns the live list.</summary>
public class ScannerNotFoundException : TwainException
{
    public ScannerNotFoundException(string scannerId)
        : base($"No scanner found with id '{scannerId}'.") { }
}

/// <summary>The scan was cancelled before any pages were captured. If at
/// least one page was captured before cancellation,
/// <see cref="TwainSession.ScanAsync"/> returns those pages instead of
/// throwing.</summary>
public class ScanCancelledException : TwainException
{
    public ScanCancelledException() : base("Scan was cancelled before any pages were captured.") { }
}

/// <summary>The scanner reported a paper jam (TWCC_PAPERJAM).</summary>
public class PaperJamException : TwainException
{
    public PaperJamException() : base("Paper jam reported by scanner.") { }
}

/// <summary>The scanner reported an empty feeder/flatbed (TWCC_NOMEDIA).</summary>
public class NoPaperException : TwainException
{
    public NoPaperException() : base("No paper detected by scanner.") { }
}
