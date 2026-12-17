using Avalonia.Controls;
using Avalonia.Interactivity;
using Folio.Printing;
using Folio.ViewModels;

namespace Folio.Views;

public partial class PrintDialog : Window
{
    public PrintDialog()
    {
        InitializeComponent();
    }

    public PrintDialog(PrintDialogViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    private void OnPrintClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is PrintDialogViewModel vm && vm.BuildOptions() is { } options)
            Close(options);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);
}
