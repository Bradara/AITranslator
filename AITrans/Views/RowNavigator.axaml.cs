using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AITrans.ViewModels;

namespace AITrans.Views;

/// <summary>Shows the current row; typing another number and Enter goes to it.</summary>
public partial class RowNavigator : UserControl
{
    /// <summary>The user is done with the box (Enter or Esc); the view should take the focus back.</summary>
    public event EventHandler? Closed;

    public RowNavigator() => InitializeComponent();

    public void FocusBox()
    {
        Box.Focus();
        Box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.SelectAll();
    }

    private void OnBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TranslationGridViewModel vm) return;
        if (e.Key == Key.Enter)
            vm.GoToRowCommand.Execute(null); // the box has already committed the typed number
        else if (e.Key != Key.Escape)
            return;
        Closed?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    // A number typed but not confirmed with Enter: show the current row again.
    private void OnBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TranslationGridViewModel vm)
            vm.GoToRowNumber = vm.CurrentRowNumber;
    }
}
