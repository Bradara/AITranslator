using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AITrans.Views;

/// <summary>
/// Text box for a category: any text is allowed, and the categories already in use
/// (<see cref="AutoCompleteBox.ItemsSource"/>) are listed as soon as it gets the focus.
/// </summary>
public class CategoryBox : AutoCompleteBox
{
    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    // Below zero the base class offers no suggestions. It has to stay so while the box isn't in use:
    // otherwise text set through the binding opens the list and gets replaced by the previous search.
    private const int NoSuggestions = -1;

    public CategoryBox()
    {
        MinimumPrefixLength = NoSuggestions;
        MinimumPopulateDelay = TimeSpan.Zero;
        TextFilter = Matches;
    }

    /// <summary>A complete category name doesn't narrow the list, so another one can be picked right away.</summary>
    private bool Matches(string? search, string? item) =>
        string.IsNullOrWhiteSpace(search)
        || item?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true
        || ItemsSource?.OfType<string>().Any(n => string.Equals(n, search.Trim(), StringComparison.OrdinalIgnoreCase)) == true;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // The click that closes the list should also reach the button it was aimed at
        if (e.NameScope.Find<Popup>("PART_Popup") is { } popup)
            popup.OverlayDismissEventPassThrough = true;
    }

    protected override void OnGotFocus(GotFocusEventArgs e)
    {
        MinimumPrefixLength = 0;
        base.OnGotFocus(e);
        if (e.NavigationMethod is NavigationMethod.Pointer or NavigationMethod.Tab && e.Source is TextBox)
            IsDropDownOpen = true;
    }

    protected override void OnLostFocus(RoutedEventArgs e)
    {
        base.OnLostFocus(e);
        if (!IsKeyboardFocusWithin)
            MinimumPrefixLength = NoSuggestions;
    }
}
