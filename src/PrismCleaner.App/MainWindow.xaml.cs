using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PrismCleaner.App;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    readonly ViewModel _vm;
    public bool IsBusy => _vm.IsBusy;
    IInputElement? _before;
    bool _spinning;
    Section? _painted;

    public MainWindow(Machine pc, Background background)
    {
        _vm = new(pc, background);
        InitializeComponent();
        DataContext = _vm;
        SizeChanged += (_, e) => _vm.Narrow = e.NewSize.Width < 820;
        SourceInitialized += (_, _) => PaintTitleBar();
        _vm.PropertyChanged += OnChanged;
        PreviewKeyDown += OnKey;
        Closed += (_, _) => _vm.Dispose();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_painted != _vm.Section) PaintTitleBar();
        if (e.PropertyName == nameof(ViewModel.HasDialog)) Focus(_vm.HasDialog, () => _vm.Dialog!.HasNo ? NoButton : YesButton);
        if (e.PropertyName == nameof(ViewModel.HasFiles)) Focus(_vm.HasFiles, () => FilterBox);
        if (_spinning == _vm.IsBusy) return;
        _spinning = _vm.IsBusy;
        // People can turn animations off in Windows
        Spin.BeginAnimation(RotateTransform.AngleProperty, _spinning && SystemParameters.ClientAreaAnimation ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    /// <summary>Moves the keyboard into something that opened on top, and back again when it closes.</summary>
    void Focus(bool opened, Func<IInputElement> target)
    {
        if (opened) { _before ??= Keyboard.FocusedElement; Dispatcher.BeginInvoke(() => { if (_vm.HasDialog || _vm.HasFiles) target().Focus(); }, DispatcherPriority.Input); }
        else if (!_vm.HasDialog && !_vm.HasFiles) { _before?.Focus(); _before = null; }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_vm.Dialog is { } d) d.Answer.TrySetResult(false); else if (_vm.HasFiles) _vm.CloseFiles(); else return;
        e.Handled = true;
    }

    void PaintTitleBar()
    {
        _painted = _vm.Section;
        var c = (Color)ColorConverter.ConvertFromString(_vm.Section.From);
        int color = c.R | c.G << 8 | c.B << 16, white = 0xFFFFFF;
        var h = new WindowInteropHelper(this).Handle;
        if (h == 0) return;
        _ = DwmSetWindowAttribute(h, 35, ref color, 4);
        _ = DwmSetWindowAttribute(h, 36, ref white, 4);
    }

    static T Of<T>(object sender) => (T)((FrameworkElement)sender).DataContext;
    async void Scan_Click(object sender, RoutedEventArgs e) => await _vm.ScanAsync();
    void Stop_Click(object sender, RoutedEventArgs e) => _vm.Stop();
    void Up_Click(object sender, RoutedEventArgs e) => _vm.Up();
    async void Main_Click(object sender, RoutedEventArgs e) => await Of<Row>(sender).Main!.Run();
    async void Act_Click(object sender, RoutedEventArgs e) => await Of<Act>(sender).Run();
    async void Find_Click(object sender, RoutedEventArgs e) { if (_vm.Section.Page?.Find is { } f) await f.Run(); }
    async void Primary_Click(object sender, RoutedEventArgs e) { if (_vm.Section.Page is { Primary: { } run } p) await run(p.Ticked); }
    void Yes_Click(object sender, RoutedEventArgs e) => _vm.Dialog?.Answer.TrySetResult(true);
    void No_Click(object sender, RoutedEventArgs e) => _vm.Dialog?.Answer.TrySetResult(false);
    void Close_Click(object sender, RoutedEventArgs e) => _vm.CloseFiles();

    void More_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var a in Of<Row>(sender).More) { var item = new MenuItem { Header = a.Label }; item.Click += async (_, _) => await a.Run(); menu.Items.Add(item); }
        menu.IsOpen = true;
    }

    void File_DoubleClick(object sender, MouseButtonEventArgs e) { if (FileList.SelectedItem is FileRow f && File.Exists(f.Path)) ViewModel.OpenFolder(f.Path); }
}
