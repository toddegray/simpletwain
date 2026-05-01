// SPDX-License-Identifier: MIT
// Minimal WinForms sample: list scanners, scan one page, show it.
using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using SimpleTwain;

namespace SimpleTwain.Samples.WinForms;

public sealed class MainForm : Form
{
    private readonly ComboBox _scanners = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
    private readonly Button _refresh = new() { Text = "Refresh scanners", Dock = DockStyle.Top };
    private readonly Button _scan = new() { Text = "Scan one page", Dock = DockStyle.Top };
    private readonly PictureBox _preview = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle };
    private readonly StatusStrip _status = new() { Dock = DockStyle.Bottom };
    private readonly ToolStripStatusLabel _statusLabel = new() { Text = "Ready" };

    private TwainSession? _session;

    public MainForm()
    {
        Text = "SimpleTwain WinForms Sample";
        Width = 800;
        Height = 600;
        Controls.Add(_preview);
        _status.Items.Add(_statusLabel);
        Controls.Add(_status);
        Controls.Add(_scan);
        Controls.Add(_refresh);
        Controls.Add(_scanners);

        _refresh.Click += async (_, _) => await RefreshAsync();
        _scan.Click += async (_, _) => await ScanAsync();

        Load += async (_, _) =>
        {
            try
            {
                _session = await TwainSession.CreateAsync(new TwainSessionOptions
                {
                    ApplicationName = "SimpleTwain WinForms Sample",
                });
                await RefreshAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.ToString(), "Failed to start TWAIN session",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };

        FormClosed += async (_, _) =>
        {
            if (_session is not null) await _session.DisposeAsync();
        };
    }

    private async Task RefreshAsync()
    {
        if (_session is null) return;
        try
        {
            _scanners.Items.Clear();
            var list = await _session.ListScannersAsync();
            foreach (var s in list) _scanners.Items.Add(new ScannerItem(s));
            if (_scanners.Items.Count > 0) _scanners.SelectedIndex = 0;
            _statusLabel.Text = $"{list.Count} scanner(s) found";
        }
        catch (Exception ex) { _statusLabel.Text = $"Error: {ex.Message}"; }
    }

    private async Task ScanAsync()
    {
        if (_session is null) return;
        var picked = _scanners.SelectedItem as ScannerItem;
        try
        {
            _statusLabel.Text = "Scanning...";
            var result = await _session.ScanAsync(new ScanRequest
            {
                ScannerId = picked?.Info.Id,
                ColorMode = ColorMode.Color,
                Resolution = 200,
                MaxPages = 1,
                ShowScannerUI = false,
                OwnerHwnd = Handle,
            });

            if (result.Pages.Count == 0)
            {
                _statusLabel.Text = "Scan returned no pages.";
                return;
            }

            var first = result.Pages[0];
            using var ms = new MemoryStream(first.ImageData.ToArray());
            try { _preview.Image = Image.FromStream(ms); }
            catch
            {
                // Format we can't render directly. Save to disk and open.
                var ext = first.Format.ToString().ToLowerInvariant();
                var tmp = Path.Combine(Path.GetTempPath(), $"simpletwain_{Guid.NewGuid():N}.{ext}");
                File.WriteAllBytes(tmp, first.ImageData.ToArray());
                _statusLabel.Text = $"Scanned {result.Pages.Count} page(s); saved to {tmp}";
                return;
            }

            _statusLabel.Text = $"Scanned {result.Pages.Count} page(s) in {result.Elapsed.TotalSeconds:0.0}s";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.ToString(), "Scan failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            _statusLabel.Text = $"Error: {ex.Message}";
        }
    }

    private sealed record ScannerItem(ScannerInfo Info)
    {
        public override string ToString() => Info.Name + (Info.IsDefault ? " (default)" : "");
    }
}
