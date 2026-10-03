using System.Reflection;
using System.Text.RegularExpressions;
using KompasOS.Core.Domain.Exceptions;
using Xunit;

namespace KompasOS.Infrastructure.Tests;

/// <summary>
/// HƏR İSTİSNA QAYDASININ MƏNBƏ KODU KATALOQDADIR (canlı QA, 2026-10-03).
///
/// <para>
/// <b>Nə sınmışdı:</b> <c>exceptions.source</c> <c>exception_sources(code)</c>-a xarici açardır
/// (qəsdən — bax <c>SupabaseExceptionRepository</c> başlığı), lakin
/// <see cref="OverdueFaceEnrollmentRule.SourceCode"/> heç bir miqrasiyada kataloqa yazılmamışdı.
/// Real şirkətdə qayda üz qeydiyyatı gecikmiş işçi tapanda yazı <c>23503 exceptions_source_fkey</c>
/// ilə rədd olunurdu — menecer heç bir xəbərdarlıq görmürdü, jurnala isə hər gecə ERROR düşürdü.
/// </para>
/// <para>
/// Qapı gələcək qaydaları da tutur: yeni qayda <c>public const string SourceCode</c> daşımalı və
/// kodu hansısa miqrasiyada <c>INSERT INTO kompasos.exception_sources</c> ilə qeydə alınmalıdır.
/// </para>
/// </summary>
public sealed class ExceptionSourcesAreSeededTests
{
    [Fact]
    public void Every_exception_rule_source_is_registered_in_a_migration()
    {
        var rules = typeof(OverdueFaceEnrollmentRule).Assembly.GetTypes()
            .Where(t => !t.IsAbstract && t.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IExceptionRule<>)))
            .ToList();
        Assert.NotEmpty(rules);

        var inserts = Directory.GetFiles(MigrationsDir(), "*.sql")
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"INSERT INTO kompasos\.exception_sources[^;]*;").Select(m => m.Value))
            .ToList();

        foreach (var rule in rules)
        {
            var field = rule.GetField("SourceCode", BindingFlags.Public | BindingFlags.Static);
            Assert.True(field is { IsLiteral: true }, $"{rule.Name}: `public const string SourceCode` yoxdur.");
            var code = (string)field!.GetRawConstantValue()!;
            Assert.True(inserts.Any(sql => sql.Contains($"'{code}'", StringComparison.Ordinal)),
                $"{rule.Name}: «{code}» exception_sources kataloquna heç bir miqrasiyada yazılmayıb — yazı 23503 ilə rədd olunacaq.");
        }
    }

    private static string MigrationsDir()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "installer", "migrations")))
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "installer", "migrations");
    }
}
