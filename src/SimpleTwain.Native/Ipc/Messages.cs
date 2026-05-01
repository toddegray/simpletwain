// SPDX-License-Identifier: MIT
// Internal IPC contract between the AnyCPU bridge and the x86 host.
// Format is JSON now, reserved to switch to MemoryPack later. None of these
// types are public.
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SimpleTwain.Ipc;

internal enum IpcOp
{
    Hello,
    HelloAck,
    Heartbeat,
    HeartbeatAck,
    ListScanners,
    ListScannersResult,
    GetDefaultScanner,
    GetDefaultScannerResult,
    BeginScan,
    PageReady,
    PageAck,
    ScanComplete,
    ShowConfigDialog,
    ConfigDialogClosed,
    Cancel,
    Error,
    Shutdown,
    Goodbye,
}

internal sealed class IpcEnvelope
{
    [JsonPropertyName("id")] public Guid Id { get; set; } = Guid.NewGuid();
    [JsonPropertyName("correlationId")] public Guid? CorrelationId { get; set; }
    [JsonPropertyName("op")] public IpcOp Op { get; set; }
    [JsonPropertyName("payload")] public object? Payload { get; set; }
}

internal sealed class HelloRequest
{
    public string ApplicationName { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string ApplicationVersion { get; set; } = "1.0";
    public int ProtocolVersion { get; set; } = 1;
    public bool UseSyntheticScanner { get; set; }
}

internal sealed class HelloAck
{
    public int ProtocolVersion { get; set; } = 1;
    public string HostVersion { get; set; } = "";
    public int HostProcessId { get; set; }
}

internal sealed class ScannerInfoDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string ProductFamily { get; set; } = "";
    public string DriverVersion { get; set; } = "0.0";
    public bool IsDefault { get; set; }
}

internal sealed class ListScannersResult
{
    public List<ScannerInfoDto> Scanners { get; set; } = new();
}

internal sealed class GetDefaultScannerResult
{
    public ScannerInfoDto? Scanner { get; set; }
}

internal sealed class BeginScanRequest
{
    public string? ScannerId { get; set; }
    public string ColorMode { get; set; } = "BlackAndWhite";
    public int Resolution { get; set; } = 200;
    public string PaperSource { get; set; } = "Auto";
    public bool Duplex { get; set; }
    public double? PageWidthInches { get; set; }
    public double? PageHeightInches { get; set; }
    public bool ShowScannerUI { get; set; }
    public int? MaxPages { get; set; }
    public long OwnerHwnd { get; set; }
    public string? PreferredFormat { get; set; }
}

internal sealed class PageReady
{
    public int PageNumber { get; set; }
    public bool IsBackSide { get; set; }
    public int WidthPixels { get; set; }
    public int HeightPixels { get; set; }
    public int Dpi { get; set; }
    public string ColorMode { get; set; } = "BlackAndWhite";
    public string Format { get; set; } = "Tiff";
    /// <summary>Memory-mapped file name carrying the page bytes.</summary>
    public string MmfName { get; set; } = "";
    public int Length { get; set; }
}

internal sealed class ScanComplete
{
    public int PageCount { get; set; }
    public string ScannerName { get; set; } = "";
    public long ElapsedTicks { get; set; }
}

internal sealed class ShowConfigDialogRequest
{
    public long OwnerHwnd { get; set; }
}

internal sealed class IpcError
{
    public string Type { get; set; } = "TwainException";
    public string Message { get; set; } = "";
    public string? Detail { get; set; }
    /// <summary>If TwainException, optional TWAIN condition code (TWCC_xxx).</summary>
    public int? ConditionCode { get; set; }
}
