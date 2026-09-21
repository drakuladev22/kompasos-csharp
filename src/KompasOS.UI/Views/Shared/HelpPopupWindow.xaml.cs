using System;
using System.Windows;
using System.Windows.Documents;
using KompasOS.UI.Services;

namespace KompasOS.UI.Views.Shared;

/// <summary>
/// SPEC bölmə 7 — Yardım popup-u. <see cref="HelpTopic"/> göstərir və <c>**qalın**</c>
/// markdown-lite işarələmələrini WPF <see cref="Bold"/> inline-larına çevirir.
/// </summary>
public partial class HelpPopupWindow : Window
{
    public HelpPopupWindow(HelpTopic topic)
    {
        InitializeComponent();
        if (topic is null) throw new ArgumentNullException(nameof(topic));

        Title = $"Yardım — {topic.Title}";
        TitleText.Text = topic.Title;
        RenderBody(topic.Body ?? string.Empty);
        KompasOS.UI.Services.WindowOwnerHelper.SetOwnerToMainWindow(this);
    }


    private void RenderBody(string body)
    {
        BodyText.Inlines.Clear();

        // Paraqrafları boş sətir üzrə ayırırıq.
        var paragraphs = body.Split(new[] { "\n\n" }, StringSplitOptions.None);
        for (int p = 0; p < paragraphs.Length; p++)
        {
            AppendMarkdownLite(paragraphs[p]);
            if (p < paragraphs.Length - 1)
            {
                BodyText.Inlines.Add(new LineBreak());
                BodyText.Inlines.Add(new LineBreak());
            }
        }
    }

    private void AppendMarkdownLite(string paragraph)
    {
        // Yalnız `**qalın**` dəstəklənir — daha mürəkkəb parser lazımsızdır.
        int i = 0;
        while (i < paragraph.Length)
        {
            var boldStart = paragraph.IndexOf("**", i, StringComparison.Ordinal);
            if (boldStart < 0)
            {
                BodyText.Inlines.Add(new Run(paragraph.Substring(i)));
                return;
            }
            if (boldStart > i)
                BodyText.Inlines.Add(new Run(paragraph.Substring(i, boldStart - i)));

            var boldEnd = paragraph.IndexOf("**", boldStart + 2, StringComparison.Ordinal);
            if (boldEnd < 0)
            {
                // Bağlanmamış `**` — düz mətn kimi göstər.
                BodyText.Inlines.Add(new Run(paragraph.Substring(boldStart)));
                return;
            }
            var bolded = paragraph.Substring(boldStart + 2, boldEnd - boldStart - 2);
            BodyText.Inlines.Add(new Bold(new Run(bolded)));
            i = boldEnd + 2;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Esc dialoqu ləğv edir.
    ///
    /// <para>
    /// <b>Niyə əl ilə yazılır:</b> pəncərə <c>WindowStyle="None"</c>-dur, yəni native «X»
    /// düyməsi yoxdur; kənara klikləyib bağlamaq da götürülüb (pəncərə artıq kart
    /// ölçüsündədir, «kənar» qalmayıb). Esc olmasaydı yeganə çıxış «Ləğv et» düyməsi
    /// olardı — klaviatura ilə işləyən istifadəçi üçün tələ.
    /// </para>
    ///
    /// <para>
    /// <b>Niyə <c>IsCancel="True"</c> deyil:</b> o, düymənin <c>Click</c>-ini atəşləyir və
    /// WPF ƏLAVƏ olaraq özü <c>DialogResult</c>-u qoyur. Mövcud <c>Cancel_Click</c>
    /// handler-lərimiz onu onsuz da qoyur — ikinci təyinat artıq bağlanmış pəncərədə
    /// <c>InvalidOperationException</c> atır. Bir yol seçilir, iki yol deyil.
    /// </para>
    /// </summary>
    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e is not null && e.Key == System.Windows.Input.Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }
        base.OnPreviewKeyDown(e!);
    }
}
