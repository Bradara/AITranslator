using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AITrans.Models;

public partial class WordListEntry : ObservableObject
{
    public int Id { get; set; }

    [ObservableProperty]
    private string _word = "";

    public string SourceFile { get; set; } = "";
    public DateTime AddedAt { get; set; }

    /// <summary>True while the word is being edited in place in the word list (UI only, not stored).</summary>
    [ObservableProperty]
    private bool _isEditing;

    /// <summary>The text being typed during an in-place edit; copied to <see cref="Word"/> on commit.</summary>
    [ObservableProperty]
    private string _editText = "";
}
