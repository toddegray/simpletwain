// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using SimpleTwain;

namespace SimpleTwain.Samples.Wpf;

public partial class MainWindow : Window
{
    private TwainSession? _session;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartupAsync();
        Closed += async (_, _) => { if (_session is not null) await _session.DisposeAsync(); };
    }

    private async Task StartupAsync()
    {
        try
        {
            _session = await TwainSession.CreateAsync(new TwainSessionOptions
            {
                ApplicationName = "SimpleTwain WPF Sample",
            });
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.ToString(), "Failed to start", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task RefreshAsync()
    {
        if (_session is null) return;
        ScannerCombo.Items.Clear();
        var list = await _session.ListScannersAsync();
        foreach (var s in list) ScannerCombo.Items.Add(s);
        ScannerCombo.DisplayMemberPath = nameof(ScannerInfo.Name);
        if (ScannerCombo.Items.Count > 0) ScannerCombo.SelectedIndex = 0;
        StatusText.Text = $"{list.Count} scanner(s) found";
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        try { await RefreshAsync(); }
        catch (Exception ex) { StatusText.Text = $"Error: {ex.Message}"; }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var picked = ScannerCombo.SelectedItem as ScannerInfo;
        try
        {
            StatusText.Text = "Scanning...";
            var helper = new WindowInteropHelper(this);
            var result = await _session.ScanAsync(new ScanRequest
            {
                ScannerId = picked?.Id,
                ColorMode = ColorMode.Color,
                Resolution = 200,
                MaxPages = 1,
                ShowScannerUI = false,
                OwnerHwnd = helper.Handle,
            });
            if (result.Pages.Count == 0)
            {
                StatusText.Text = "Scan returned no pages.";
                return;
            }
            var first = result.Pages[0];
            using var ms = new MemoryStream(first.ImageData.ToArray());
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                PreviewImage.Source = bmp;
            }
            catch { /* opaque format -- ignore preview */ }
            StatusText.Text = $"Scanned {result.Pages.Count} page(s) in {result.Elapsed.TotalSeconds:0.0}s";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.ToString(), "Scan failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = $"Error: {ex.Message}";
        }
    }
}
