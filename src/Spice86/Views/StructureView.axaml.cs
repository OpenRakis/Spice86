namespace Spice86.Views;

using Avalonia;
using Avalonia.Controls;

using Spice86.ViewModels;
using Spice86.ViewModels.Messages;

public partial class StructureView : Window {
    public StructureView() {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Closed += (_, _) => (DataContext as StructureViewModel)?.Dispose();
    }

    private void OnDataContextChanged(object? sender, EventArgs e) {
        if (DataContext is StructureViewModel viewModel) {
            viewModel.RequestScrollToAddress += ViewModel_RequestScrollToAddress;
        }
    }

    private void ViewModel_RequestScrollToAddress(object? sender, AddressChangedMessage e) {
        var scrollOffset = new Vector(0.0, (double)e.Address / StructureHexEditor.HexView.ActualBytesPerLine);
        StructureHexEditor.Caret.HexView.ScrollOffset = scrollOffset;
    }
}