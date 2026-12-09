using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Installer.Core;
using Installer.Core.Platform;

namespace Installer.App.ViewModels;

/// <summary>"Đổi hãng ký số": the new signer is read from a picked installer of the vendor (never run, never added to the vault).
/// Đổi needs a valid signature, a signer other than the current one, and the admin's tick.</summary>
public sealed partial class ChangeSignerViewModel(string? current, Func<string?> pickFile, Func<string, SignerInfo?> read) : DialogViewModel
{
    public const string NotSigned = "Tệp này không có chữ ký số hợp lệ — không dùng để đổi hãng được.";

    public string CurrentText => "Hãng ký hiện tại: " + (current ?? Strings.ImportUnverified);
    [ObservableProperty] private string? _path;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NewSignerText)), NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private string? _newSigner;
    public string? NewSignerText => NewSigner is null ? null : $"Hãng ký mới: {NewSigner}  ✓ chữ ký hợp lệ";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConfirmCommand))] private bool _verified;
    protected override IEnumerable<ITickRow> Shown => Array.Empty<ITickRow>();

    [RelayCommand]
    private void Pick()
    {
        if (pickFile() is not { } p) return;
        Path = p;
        Verified = false;   // a tick given for one file never carries over to another
        NewSigner = read(p) is { Valid: true } s ? s.Name : null;
        Error = NewSigner is null ? NotSigned : null;
    }

    private bool CanConfirm() => Verified && NewSigner is { } s && s != current;
    [RelayCommand(CanExecute = nameof(CanConfirm))] private void Confirm() => Close?.Invoke(true);
}
