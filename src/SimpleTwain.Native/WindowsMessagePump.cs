// SPDX-License-Identifier: MIT
// Hidden window + Windows message pump used by the TWAIN file-xfer loop.
// TWAIN drivers signal events to the application via Windows messages,
// so a real HWND is required even when the consumer doesn't want a UI.
using System;
using System.Runtime.InteropServices;

namespace SimpleTwain.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct WinMSG
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public int pt_x;
    public int pt_y;
}

internal static class MessagePump
{
    public const uint PM_REMOVE = 0x0001;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PeekMessageW(out WinMSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(ref WinMSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DispatchMessageW(ref WinMSG lpMsg);
}

/// <summary>A hidden WinForms window owned by the current STA thread,
/// suitable for parenting TWAIN UI and receiving driver-posted messages.
/// Using <see cref="Form"/> (instead of a hand-rolled CreateWindowEx)
/// means <see cref="Application.DoEvents"/> can pump messages destined
/// for it -- and Application.DoEvents already handles the driver-dialog
/// quirks (Qt 4, MFC, ...) that a from-scratch PeekMessage/DispatchMessage
/// loop trips over.</summary>
internal sealed class HiddenScannerWindow : IDisposable
{
    private readonly System.Windows.Forms.Form _form;
    public IntPtr Handle { get; }

    public HiddenScannerWindow()
    {
        _form = new System.Windows.Forms.Form
        {
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = System.Windows.Forms.FormStartPosition.Manual,
            Location = new System.Drawing.Point(-32000, -32000),
            Size = new System.Drawing.Size(1, 1),
            Opacity = 0,
        };
        // Force handle creation without showing the form.
        _ = _form.Handle;
        Handle = _form.Handle;
    }

    public void Dispose()
    {
        try { _form.Dispose(); } catch { }
    }
}
