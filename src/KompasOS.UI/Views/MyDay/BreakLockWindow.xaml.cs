using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KompasOS.UI.ViewModels.MyDay;

namespace KompasOS.UI.Views.MyDay;

/// <summary>
/// Fasilə ekranı. Code-behind yalnız pəncərəyə aid üç işi görür: saniyəlik taymer,
/// klaviatura ilə PIN və bağlanmanın bloklanması. Qalan hər şey
/// <see cref="BreakLockViewModel"/>-dədir.
/// </summary>
public partial class BreakLockWindow : Window
{
    private readonly BreakLockViewModel _vm;
    private readonly DispatcherTimer _timer;

    /// <param name="now">
    /// Server vaxtına yaxınlaşdırılmış «indi». Çağıran onu açılış anındakı server fərqi ilə
    /// qurur — geri sayım terminalın saatından asılı olmasın (cərimə server vaxtı ilə
    /// hesablanır, ekran başqa rəqəm göstərməməlidir).
    /// </param>
    public BreakLockWindow(BreakLockViewModel vm, Func<DateTimeOffset> now)
    {
        InitializeComponent();
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        ArgumentNullException.ThrowIfNull(now);
        DataContext = vm;
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);

        // Görüntü taymeri — biznes qərarı vermir, yalnız rəqəmi yeniləyir (CLAUDE.md §4
        // istisnası: UI saatı). Qərar anları (qayıdış) server vaxtı ilə möhürlənir.
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += (_, _) => _vm.Tick(now());
        _vm.Tick(now());
        _timer.Start();

        _vm.CloseRequested += (_, _) => Dispatcher.BeginInvoke(new Action(Close));
        Closing += OnClosing;
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>
    /// Alt+F4 və s. qəbul edilmir: fasilədən çıxmağın yeganə yolu PIN + üz təsdiqidir.
    /// İstisna — sessiya bitəndə ViewModel özü <see cref="BreakLockViewModel.Abort"/> edir.
    /// </summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.CanClose) e.Cancel = true;
    }

    /// <summary>
    /// Fiziki klaviatura ilə PIN. Esc pəncərəni BAĞLAMIR — bu dialoq deyil, kilid ekranıdır;
    /// Esc yalnız yazılmış rəqəmləri silir.
    /// </summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var pad = _vm.Pad;
        if (e.Key is >= Key.D0 and <= Key.D9)
        {
            pad.AppendDigitCommand.Execute((e.Key - Key.D0).ToString());
            e.Handled = true;
        }
        else if (e.Key is >= Key.NumPad0 and <= Key.NumPad9)
        {
            pad.AppendDigitCommand.Execute((e.Key - Key.NumPad0).ToString());
            e.Handled = true;
        }
        else if (e.Key is Key.Back)
        {
            pad.BackspaceCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key is Key.Enter)
        {
            if (pad.SubmitCommand.CanExecute(null)) pad.SubmitCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key is Key.Escape)
        {
            pad.ClearCommand.Execute(null);
            e.Handled = true;
        }
        else
        {
            base.OnPreviewKeyDown(e);
        }
    }
}
