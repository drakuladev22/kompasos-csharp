using System.Threading;
using System.Threading.Tasks;

namespace KompasOS.Core.Interfaces;

/// <summary>
/// SPEC Faza 7 — Telegram texniki dəstək bot-u. Token + Chat ID Supabase-in
/// <c>system_limits</c>-dən oxunur (KODDA HARDCODE DEYİL). Yalnız "Texniki Dəstək"
/// tipli mesajlar Telegram-a gedir; "Daxili Sorğu" tipli mesajlar app-daxili qalır.
/// Format: filial, işçi adı, vəzifə, server vaxtı, `#msg_XXXX`.
/// </summary>
public interface ITelegramSupportBot
{
    Task<string?> SendAsync(string messageText, string storeName, string employeeName, string position, System.DateTimeOffset serverTime, CancellationToken cancellationToken = default);
}
