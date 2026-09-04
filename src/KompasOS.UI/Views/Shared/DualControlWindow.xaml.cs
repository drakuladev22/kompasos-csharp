using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// İKİ ŞƏXS TƏSDİQİ (dual control) dialoqu — «kim tələb etdi» + «kim təsdiqlədi» +
/// «niyə» üçlüyünü BİR addımda toplayır.
///
/// <para>
/// <b>Niyə ayrıca pəncərə:</b> əks halda hər override axını öz ad-hoc dialoqunu qurardı
/// və biri PIN soruşmağı unudanda fərq gözə dəyməzdi. Layihədə override tələb edən yerlər
/// artıq var (tabelin geri açılması, vaxt override-ı); hamısı eyni müqavilədən keçməlidir.
/// </para>
///
/// <para>
/// <b>Bu pəncərə səlahiyyət YOXLAMIR.</b> Seçilən şəxsin <c>can_approve_dual_control_override</c>
/// flag-i olub-olmaması use case qatında yoxlanılır — ekranı yan keçən çağırış da eyni
/// qapıdan keçsin deyə. Burada toplanan yeganə TƏHLÜKƏSİZLİK faktı PIN-dir: o, ikinci
/// şəxsin HƏQİQƏTƏN klaviaturanın önündə olduğunu sübut edir (siyahıdan ad seçmək bunu
/// sübut etmir). PIN-in yoxlanması çağıranın öhdəsindədir — dialoq onu yalnız GƏTİRİR.
/// </para>
/// </summary>
public partial class DualControlWindow : Window
{
    private readonly IReadOnlyList<(Guid Id, string Name)> _approvers;
    private readonly int _minReasonLength;

    /// <summary>Seçilmiş ikinci şəxs.</summary>
    public Guid ApproverId { get; private set; }
    /// <summary>Onun daxil etdiyi PIN — çağıran YOXLAMALIDIR.</summary>
    public string Pin { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;

    private DualControlWindow(
        string title, string message, string reasonLabel,
        IReadOnlyList<(Guid Id, string Name)> approvers, int minReasonLength)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ReasonLabel.Text = $"{reasonLabel} (minimum {minReasonLength} simvol)";
        _approvers = approvers;
        _minReasonLength = minReasonLength;
        ApproverBox.ItemsSource = approvers.Select(a => a.Name).ToList();
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }

    private void Scrim_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => DialogResult = false;

    /// <summary>Üç sahənin HAMISI dolmayınca təsdiq düyməsi bağlıdır.</summary>
    private void Input_Changed(object sender, EventArgs e)
    {
        OkButton.IsEnabled =
            ApproverBox.SelectedIndex >= 0 &&
            PinBox.Password.Length > 0 &&
            ReasonBox.Text.Trim().Length >= _minReasonLength;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var index = ApproverBox.SelectedIndex;
        if (index < 0 || index >= _approvers.Count) return;
        ApproverId = _approvers[index].Id;
        Pin = PinBox.Password;
        Reason = ReasonBox.Text.Trim();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>Toplanmış üçlük; ləğv edilibsə <c>null</c>.</summary>
    public sealed record DualControlResult(Guid ApproverId, string Pin, string Reason);

    /// <summary>
    /// Modal göstərir. Təsdiqləyən namizəd siyahısı BOŞ olarsa dialoq açılmır və <c>null</c>
    /// qayıdır — çağıran bunu «ikinci şəxs tapılmadı» kimi izah etməlidir.
    /// </summary>
    public static DualControlResult? Prompt(
        string title, string message, string reasonLabel,
        IReadOnlyList<(Guid Id, string Name)> approvers, int minReasonLength)
    {
        if (approvers is null || approvers.Count == 0) return null;

        var win = new DualControlWindow(title, message, reasonLabel, approvers, minReasonLength);
        if (win.ShowDialog() != true) return null;
        return new DualControlResult(win.ApproverId, win.Pin, win.Reason);
    }
}
