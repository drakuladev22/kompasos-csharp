using System;
using System.Windows;
using System.Windows.Input;

namespace KompasOS.UI.Controls;

/// <summary>
/// DİALOQ PƏNCƏRƏSİNİ PROQRAMIN İÇİNƏ GƏTİRİR — nativ Windows başlıq zolağı olmadan.
///
/// <para>
/// <b>Niyə ortaq davranış, hər pəncərədə təkrar kod deyil.</b> Sahibin tələbi birdir:
/// «proqram içində popup, əlavə Windows ekranı yox». Bu tələb 16 dialoq pəncərəsinə
/// aiddir və onu hər faylda əl ilə yazmaq bir neçə dəfə unuduldu — «server əlavə et»
/// ekranı məhz belə qaldı. Davranış TƏK yerdədir, pəncərə isə bir atributla qoşulur:
/// </para>
/// <code>ctl:InAppDialogChrome.Enable="True"</code>
///
/// <para>
/// <b>Nə edir:</b> Esc ilə bağlanma və başlıqsız pəncərəni sürükləmək. Nativ çərçivənin
/// götürülməsi (<c>WindowStyle="None"</c>) XAML-də qalır, çünki o, pəncərənin ÖZ
/// xassəsidir və dizayn vaxtı da görünməlidir.
/// </para>
///
/// <para>
/// <b><c>AllowsTransparency</c> TƏYİN EDİLMİR.</b> WPF-də onu açmaq ClearType-ı tamamilə
/// söndürür (subpiksel əvəzinə boz antialias) və mətn «yayılmış» görünür — istifadəçinin
/// «hər şey piksel-pikseldir» qeydinin ölçülmüş səbəbi məhz bu idi.
/// </para>
/// </summary>
public static class InAppDialogChrome
{
    public static readonly DependencyProperty EnableProperty =
        DependencyProperty.RegisterAttached(
            "Enable", typeof(bool), typeof(InAppDialogChrome),
            new PropertyMetadata(false, OnEnableChanged));

    public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);
    public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window) return;

        window.PreviewKeyDown -= OnPreviewKeyDown;
        window.MouseLeftButtonDown -= OnMouseLeftButtonDown;

        if (e.NewValue is not true) return;

        window.PreviewKeyDown += OnPreviewKeyDown;
        window.MouseLeftButtonDown += OnMouseLeftButtonDown;
    }

    /// <summary>
    /// Esc bağlayır.
    ///
    /// <para>
    /// <c>IsCancel="True"</c> QƏSDƏN işlədilmir: o, həm də <c>DialogResult</c> təyin edir
    /// və artıq bağlanmış pəncərədə <see cref="InvalidOperationException"/> verir —
    /// layihədə bu, bir dəfə baş verib.
    /// </para>
    /// </summary>
    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || sender is not Window window) return;

        e.Handled = true;
        TryClose(window);
    }

    /// <summary>
    /// Başlıqsız pəncərəni sürükləmək. Nativ başlıq yoxdur — onsuz pəncərə yerindən
    /// tərpədilə bilməzdi.
    ///
    /// <para>
    /// <b>Yalnız boş sahədən:</b> hadisə köpüklənən <c>MouseLeftButtonDown</c>-dur, yəni
    /// düymə/mətn xanası onu artıq <c>Handled</c> edibsə bura çatmır. Ona görə xanaya
    /// klik mətn seçimini pozmur.
    /// </para>
    /// </summary>
    private static void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Window window) return;
        if (e.ButtonState != MouseButtonState.Pressed) return;

        try { window.DragMove(); }
        catch (InvalidOperationException ex)
        {
            // Düymə buraxılıbsa `DragMove` atır — pəncərəni sürükləmək cəhdi proqramı
            // öldürməməlidir.
            System.Diagnostics.Trace.WriteLine($"[InAppDialogChrome.DragMove] {ex}");
        }
    }

    private static void TryClose(Window window)
    {
        try
        {
            // `ShowDialog` ilə açılmayıbsa `DialogResult` setter-i istisna atır.
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) window.DialogResult = false;
            else window.Close();
        }
        catch (InvalidOperationException)
        {
            try { window.Close(); } catch { /* pəncərə artıq bağlanıb */ }
        }
    }
}
