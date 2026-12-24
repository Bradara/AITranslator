using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AITrans.ViewModels;

/// <summary>One row of the local voices in Settings: a language and the voice that speaks it.</summary>
public partial class LocalVoiceChoice(string language, ObservableCollection<string> options, Action changed) : ObservableObject
{
    public string Language { get; } = language;

    /// <summary>The voices to choose from, shared by all rows.</summary>
    public ObservableCollection<string> Options { get; } = options;

    /// <summary>Null for a moment while the list of options is being reloaded.</summary>
    [ObservableProperty]
    private string? _voice = SettingsViewModel.AutoVoiceLabel;

    partial void OnVoiceChanged(string? value) => changed();
}
