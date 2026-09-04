using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace KompasOS.UI.Tests;

/// <summary>
/// Y-17 — <c>async void</c> hadisə handler-i tutulmamış istisna ilə PROSESİ ÖLDÜRÜR.
///
/// <para>
/// <b>Tapılan hal.</b> <c>FlagGridWindow.Save_Click</c> — rol icazə matrisinin «Yadda saxla»
/// düyməsi — <c>async void</c> idi və yalnız <c>try/finally</c> daşıyırdı. Daxili
/// <c>catch</c> ancaq <c>GrantFlagAsync</c>/<c>RevokeFlagAsync</c> çağırışlarını əhatə
/// edirdi; <c>DialogResult</c> setter-i (pəncərə <c>ShowDialog</c> ilə açılmayıbsa
/// <see cref="InvalidOperationException"/> atır) və <c>MessageBox.Show</c> müdafiədən
/// KƏNARDA qalırdı. <c>async void</c>-dən sızan istisna birbaşa
/// <c>DispatcherUnhandledException</c>-a çıxır — <c>App.xaml.cs</c> onu <c>Handled=false</c>
/// ilə buraxır, yəni proses ölür və operatorun yadda saxlamamış icazə dəyişiklikləri itir.
/// </para>
///
/// <para>
/// <b>Niyə yoxlama fayl-fayl deyil, BÜTÜN <c>Views</c> üzrə.</b> Bu, tək bir səhv deyil,
/// bir SİNİFdir: eyni naxış beş ayrı handler-də vardı. Tək faylı düzəltmək sinfi öldürmür —
/// növbəti ekranda yenidən yaranır. Ona görə invariant strukturdur: <c>Views</c>-dəki HƏR
/// <c>async void</c> metodun gövdəsi bütövlükdə <c>try</c> ilə başlamalı və <c>catch</c>
/// daşımalıdır.
/// </para>
///
/// <para>
/// <b>Əhatə dairəsi.</b> Yalnız <c>src/KompasOS.UI/Views</c>. <c>Controls/HaulixShell</c>
/// başqa sahibin faylıdır (<c>AppHeader.CompanyButton_Click</c> və
/// <c>NotificationsButton_Click</c> eyni naxışı daşıyır və ona eskalasiya edilib) — onu
/// bu testdə SÜKUTLA örtmək əvəzinə açıq şəkildə kənarda saxlayırıq.
/// </para>
/// </summary>
public class AsyncVoidHandlerGuardTests
{
    [Fact]
    public void Every_async_void_handler_in_Views_wraps_its_whole_body_in_try_catch()
    {
        var offenders = new List<string>();

        foreach (var file in ViewFiles())
        {
            var text = Redact(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(text, @"\basync\s+void\s+(\w+)\s*\("))
            {
                var bodyStart = text.IndexOf('{', m.Index);
                if (bodyStart < 0) continue;

                var bodyEnd = MatchingBrace(text, bodyStart);
                if (bodyEnd < 0) continue;

                var body = text.Substring(bodyStart + 1, bodyEnd - bodyStart - 1);
                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                var where = $"{Path.GetFileName(file)}:{line} → {m.Groups[1].Value}";

                if (!StripLeadingComments(body).StartsWith("try", StringComparison.Ordinal))
                    offenders.Add($"{where} — gövdə `try` ilə başlamır");
                else if (!Regex.IsMatch(body, @"\bcatch\s*(\(|\{)"))
                    offenders.Add($"{where} — `try` var, `catch` yoxdur (yalnız `finally` istisnanı UDMUR)");
            }
        }

        Assert.True(offenders.Count == 0,
            "`async void` handler-dən sızan istisna WPF-də prosesi öldürür — gövdə tam "
            + "əhatə olunmalıdır (Y-17):\n  " + string.Join("\n  ", offenders));
    }

    /// <summary>
    /// Y-65-in birinci qüsuru: <c>Loaded += async (…)</c> də gizli <c>async void</c>-dir.
    /// O naxış <c>ViewLoadHook.LoadWhenAttached</c> ilə əvəz olunub və geri qayıtmamalıdır.
    /// </summary>
    [Fact]
    public void No_view_subscribes_to_an_event_with_an_async_lambda()
    {
        var offenders = new List<string>();

        foreach (var file in ViewFiles())
        {
            // Şərhlər boşaldılır: `KioskMainView` məhz bu naxışın NİYƏ yazılmadığını izah
            // edən şərh daşıyır və o, pozuntu deyil.
            var text = Redact(File.ReadAllText(file));
            foreach (Match m in Regex.Matches(text, @"\w+\s*\+=\s*async\s*\("))
            {
                var line = text.Take(m.Index).Count(ch => ch == '\n') + 1;
                offenders.Add($"{Path.GetFileName(file)}:{line}");
            }
        }

        Assert.True(offenders.Count == 0,
            "`hadisə += async (…)` gizli `async void`-dir və istisna sızsa proses ölür. "
            + "Yükləmə üçün `this.LoadWhenAttached(() => vm.LoadAsync())` işlədilməlidir "
            + "(təkrar-attach idarə olunur, şirkət keçidi qorunur):\n  "
            + string.Join("\n  ", offenders));
    }

    // ═══════════════════════════ qoşqu ═══════════════════════════

    private static IEnumerable<string> ViewFiles()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "KompasOS.UI")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);

        var views = Path.Combine(dir!, "src", "KompasOS.UI", "Views");
        return Directory.EnumerateFiles(views, "*.cs", SearchOption.AllDirectories);
    }

    /// <summary>Şərhlər və boşluqlar atılır — «gövdə `try` ilə başlayır» sualı kod haqqındadır.</summary>
    private static string StripLeadingComments(string body)
    {
        var i = 0;
        while (i < body.Length)
        {
            if (char.IsWhiteSpace(body[i])) { i++; continue; }
            if (body[i] == '/' && i + 1 < body.Length && body[i + 1] == '/')
            {
                var nl = body.IndexOf('\n', i);
                if (nl < 0) return string.Empty;
                i = nl + 1;
                continue;
            }
            if (body[i] == '/' && i + 1 < body.Length && body[i + 1] == '*')
            {
                var end = body.IndexOf("*/", i, StringComparison.Ordinal);
                if (end < 0) return string.Empty;
                i = end + 2;
                continue;
            }
            break;
        }
        return body[i..];
    }

    /// <summary>
    /// Şərhləri və sətir/simvol literallarının MƏZMUNUNU boşluqla əvəz edir; uzunluq və
    /// sətir sonları qorunur, ona görə tapılan mövqelərin sətir nömrələri düzgün qalır.
    /// <para>
    /// Bu olmasa iki cür yanlış nəticə yaranır: şərhdəki naxış «pozuntu» kimi görünür
    /// (məsələn <c>KioskMainView</c>-dəki izahat), literaldakı <c>{</c> isə mötərizə
    /// balansını sürüşdürür.
    /// </para>
    /// </summary>
    private static string Redact(string source)
    {
        var buffer = source.ToCharArray();
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') { buffer[i] = ' '; i++; }
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                while (i < source.Length && !(source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/'))
                {
                    if (source[i] != '\n') buffer[i] = ' ';
                    i++;
                }
                if (i < source.Length) { buffer[i] = ' '; buffer[i + 1] = ' '; i += 2; }
                continue;
            }
            if (c == '@' && i + 1 < source.Length && source[i + 1] == '"')
            {
                i += 2;
                while (i < source.Length)
                {
                    if (source[i] == '"' && (i + 1 >= source.Length || source[i + 1] != '"')) { i++; break; }
                    if (source[i] == '"') { buffer[i] = ' '; buffer[i + 1] = ' '; i += 2; continue; }
                    if (source[i] != '\n') buffer[i] = ' ';
                    i++;
                }
                continue;
            }
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                while (i < source.Length && source[i] != quote && source[i] != '\n')
                {
                    if (source[i] == '\\' && i + 1 < source.Length) { buffer[i] = ' '; buffer[i + 1] = ' '; i += 2; continue; }
                    buffer[i] = ' ';
                    i++;
                }
                if (i < source.Length && source[i] == quote) i++;
                continue;
            }

            i++;
        }
        return new string(buffer);
    }

    /// <summary>Sadə mötərizə balansı — literal və şərhlər <see cref="Redact"/>-də boşaldılıb.</summary>
    private static int MatchingBrace(string text, int openIndex)
    {
        var depth = 0;
        for (var i = openIndex; i < text.Length; i++)
        {
            if (text[i] == '{') depth++;
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }
}
