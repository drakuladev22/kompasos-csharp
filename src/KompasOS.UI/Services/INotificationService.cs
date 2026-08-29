using System;
using System.Threading.Tasks;

namespace KompasOS.UI.Services;

/// <summary>
/// Qısa müddətli istifadəçi bildirişləri (snackbar/toast). ViewModel-lər bunu
/// istifadə edir ki, MessageBox açmadan uğur/xəta/məlumatı bildirsin. Impl
/// (məs. <see cref="MaterialDesignSnackbarNotificationService"/>) UI thread-ə
/// marshaling-i özü idarə edir — çağıran ViewModel background thread-dən də
/// təhlükəsiz çağıra bilər.
/// </summary>
public interface INotificationService
{
    Task ShowSuccessAsync(string message, TimeSpan? duration = null);
    Task ShowErrorAsync(string message, TimeSpan? duration = null);
    Task ShowInfoAsync(string message, TimeSpan? duration = null);
}
