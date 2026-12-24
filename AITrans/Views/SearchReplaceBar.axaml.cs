using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using AITrans.ViewModels;

namespace AITrans.Views;

/// <summary>The search and replace row of the Markdown and Subtitles tabs.</summary>
public partial class SearchReplaceBar : UserControl
{
    /// <summary>The user closed the bar; the view should take the focus back.</summary>
    public event EventHandler? Closed;

    public SearchReplaceBar() => InitializeComponent();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // Posted at Background, so a closing menu doesn't take the focus back.
        if (change.Property == IsVisibleProperty && change.GetNewValue<bool>())
            Dispatcher.UIThread.Post(FocusSearch, DispatcherPriority.Background);
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void Close()
    {
        if (DataContext is TranslationGridViewModel vm) vm.IsSearchVisible = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }
}
