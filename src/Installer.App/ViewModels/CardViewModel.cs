using CommunityToolkit.Mvvm.ComponentModel;
using Installer.Core;

namespace Installer.App.ViewModels;

/// <summary>One line of the login card. <see cref="Spoken"/> is what a screen reader says.</summary>
public sealed record CardStep(string Text, bool IsDone, bool IsCurrent)
{
    public string Spoken => IsDone ? string.Format(Strings.StepDone, Text) : IsCurrent ? string.Format(Strings.StepRunning, Text) : Text;
}

/// <summary>The centred progress card (StartupView): the install and the update before the login, and the steps after "Đăng nhập".</summary>
public partial class CardViewModel : ObservableObject
{
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Spoken))] private string _title = "SecureInstaller";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private double _percent;
    /// <summary>Nothing to measure yet: the bar only moves.</summary>
    [ObservableProperty] private bool _isWaiting = true;
    [ObservableProperty] private bool _isFailed;
    /// <summary>Null on the install and update cards.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Spoken))] private IReadOnlyList<CardStep>? _steps;

    /// <summary>The title and the step under way; StartupView announces every change of it.</summary>
    public string Spoken => Steps?.FirstOrDefault(s => s.IsCurrent) is { } s ? $"{Title} {s.Spoken}" : Title;

    /// <summary>The steps before <paramref name="current"/> are done; the bar stands in the middle of the current one.</summary>
    internal void ShowSteps(string[] texts, int current)
    {
        IsWaiting = false;
        Percent = (current + 0.5) / texts.Length * 100;
        Steps = texts.Select((t, i) => new CardStep(t, i < current, i == current)).ToList();
    }
}
