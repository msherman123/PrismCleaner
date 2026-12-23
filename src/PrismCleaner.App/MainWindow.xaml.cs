using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PrismCleaner.App;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    readonly ViewModel _vm = new();
    IInputElement? _before;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        SizeChanged += (_, e) => _vm.Narrow = e.NewSize.Width < 820;
        SourceInitialized += (_, _) => PaintTitleBar();
        _vm.PropertyChanged += OnChanged;
        Closed += (_, _) => _vm.Dispose();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.Section)) PaintTitleBar();
        if (e.PropertyName != nameof(ViewModel.IsScanning)) return;
        // People can turn animations off in Windows
        var spin = _vm.IsScanning && SystemParameters.ClientAreaAnimation;
        Spin.BeginAnimation(RotateTransform.AngleProperty, spin ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    void PaintTitleBar()
    {
        var c = (Color)ColorConverter.ConvertFromString(_vm.Section.From);
        int color = c.R | c.G << 8 | c.B << 16, white = 0xFFFFFF;
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        _ = DwmSetWindowAttribute(h, 35, ref color, 4);
        _ = DwmSetWindowAttribute(h, 36, ref white, 4);
    }

    async void Scan_Click(object sender, RoutedEventArgs e) => await _vm.ScanAsync();
    void Stop_Click(object sender, RoutedEventArgs e) => _vm.StopScan();
    void Review_Click(object sender, RoutedEventArgs e) => _vm.Section = _vm.Sections[1];

    void Files_Click(object sender, RoutedEventArgs e)
    {
        _before = (IInputElement)sender;
        _vm.ShowFiles((ItemRow)((FrameworkElement)sender).DataContext);
        Dispatcher.BeginInvoke(() => FilterBox.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    void Close_Click(object sender, RoutedEventArgs e) { _vm.ShowFiles(null); _before?.Focus(); }

    void File_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is FileRow f && File.Exists(f.Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{f.Path}\""));
    }
}
