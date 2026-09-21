using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KompasOS.Core.Interfaces;
using KompasOS.Core.UseCases;
using Xunit;

namespace KompasOS.Core.Tests;

/// <summary>
/// ÜZ QAPISININ QƏRARI BİR YERDƏDİR — <see cref="FaceControlUseCase.AllowsOperation"/>.
///
/// <para>
/// <b>Nə sınmışdı (QA iş günü ssenarisində ölçüldü, 2026-09-21).</b>
/// <c>MorningCheckInUseCase</c> qərarı ÖZ allow-list-i ilə təkrar yazmışdı və orada
/// <see cref="FaceGateOutcome.NotApplicable"/> YOX idi. Nəticə: model faylları
/// quraşdırılmamış hər sistemdə — yəni hazırkı buraxılışda — səhər girişi
/// <c>face_blocked:NotApplicable</c> ilə dayanırdı. Yeni işə götürülmüş işçi işə başlaya
/// bilmirdi, davamiyyət sistemi bütövlükdə ölü idi və ekranda səbəb görünmürdü.
/// </para>
///
/// <para>
/// <b><c>NotApplicable</c> «rədd» DEYİL.</b> O, «qapı tətbiq olunmur» deməkdir: işçinin
/// üz qeydiyyatı yoxdur, ya da ONNX modelləri yüklənməyib (CLAUDE.md §4 — deqradasiya
/// paterni). Qapının RƏDD etdiyi hallar <c>Retry</c>, <c>Blocked</c>, <c>Locked</c>-dır.
/// </para>
///
/// <para>
/// <b>Niyə həm davranış, həm MƏTN yoxlanılır:</b> davranış testi yalnız bu gün mövcud
/// olan çağırış yerini tutur. Mətn skanı isə YENİ yazılacaq təkrar siyahını tutur — qüsur
/// məhz belə yarandı: kod bazasında düzgün funksiya VAR idi, sadəcə çağırılmırdı.
/// </para>
/// </summary>
public class FaceGateDecisionHasOneSourceTests
{
    [Theory]
    [InlineData(FaceGateOutcome.Allowed, true)]
    [InlineData(FaceGateOutcome.AllowedLowConfidence, true)]
    // Modelsiz/qeydiyyatsız hal — ƏMƏLİYYAT DAVAM ETMƏLİDİR.
    [InlineData(FaceGateOutcome.NotApplicable, true)]
    [InlineData(FaceGateOutcome.Retry, false)]
    [InlineData(FaceGateOutcome.Blocked, false)]
    [InlineData(FaceGateOutcome.Locked, false)]
    [InlineData(FaceGateOutcome.ManualApprovalRequired, false)]
    [InlineData(FaceGateOutcome.DualControlRequired, false)]
    public void The_shared_decision_says_what_each_outcome_means(FaceGateOutcome outcome, bool allowed)
        => Assert.Equal(allowed, FaceControlUseCase.AllowsOperation(outcome));

    /// <summary>
    /// Üz qapısının nəticəsini oxuyan hər use-case ORTAQ qərarı çağırmalıdır.
    /// Öz siyahısını yazan fayl bu qapıdan keçmir.
    /// </summary>
    [Fact]
    public void No_use_case_writes_its_own_face_gate_allow_list()
    {
        var offenders = new List<string>();
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(UseCasesRoot(), "*.cs", SearchOption.AllDirectories))
        {
            // Qərarın ÖZÜ burada yaşayır.
            if (Path.GetFileName(file).Equals("FaceControlUseCase.cs", StringComparison.Ordinal)) continue;

            var text = StripComments(File.ReadAllText(file, Encoding.UTF8));
            scanned++;

            // Üz qapısının nəticəsi ilə ümumiyyətlə işləyirmi?
            if (!text.Contains("FaceGateOutcome.", StringComparison.Ordinal)) continue;

            // İcazə verən dəyərləri ƏL İLƏ sadalayırsa — təkrar qərardır.
            var listsAllowed = text.Contains("FaceGateOutcome.Allowed", StringComparison.Ordinal);
            if (!listsAllowed) continue;

            if (text.Contains("AllowsOperation", StringComparison.Ordinal)) continue;

            offenders.Add(Path.GetFileName(file));
        }

        Assert.True(offenders.Count == 0,
            "Üz qapısının icazə siyahısı təkrar yazılıb. Ortaq qərar "
            + "`FaceControlUseCase.AllowsOperation`-dadır; təkrar siyahı `NotApplicable`-ı "
            + "unudur və modelsiz quraşdırmada əməliyyatı tamamilə bloklayır:"
            + Environment.NewLine + string.Join(Environment.NewLine, offenders));

        // DÖŞƏMƏ: skan sınıb sıfır fayl oxumamalıdır.
        Assert.True(scanned >= 40, $"Yalnız {scanned} fayl oxundu — axtarış sınmış ola bilər.");
    }

    private static string StripComments(string source)
    {
        source = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(source, @"//[^\n]*", string.Empty);
    }

    private static string UseCasesRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "KompasOS.Core")))
            dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "KompasOS.Core");
    }
}
