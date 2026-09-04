using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using KompasOS.UI.Services.Employees;
using KompasOS.UI.ViewModels.Employees;
using Microsoft.Extensions.DependencyInjection;

namespace KompasOS.UI.Views.Employees;

/// <summary>
/// <see cref="IEmployeeFormLauncher"/>-in WPF realizasiyası. Hər açılışda TƏZƏ ViewModel
/// götürür — modal ikinci dəfə açılanda əvvəlki forma qalıqları (ad, seçilmiş vəzifə,
/// köhnə xəta mətni) görünməməlidir.
/// </summary>
public sealed class EmployeeEditWindowLauncher : IEmployeeFormLauncher
{
    private readonly IServiceProvider _services;

    public EmployeeEditWindowLauncher(IServiceProvider services) => _services = services;

    public Task<string?> ShowCreateAsync(CancellationToken ct = default)
    {
        // Modal pəncərə YALNIZ UI thread-də yaradıla bilər. Çağıran (əmr) onsuz da orada
        // olur, amma bu marshaling Python-era donma sinfinə qarşı açıq qorumadır.
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            return dispatcher.Invoke(() => ShowCreateAsync(ct));

        var vm = _services.GetRequiredService<EmployeeEditViewModel>();
        var window = new EmployeeEditWindow(vm);
        var accepted = window.ShowDialog() == true;
        return Task.FromResult(accepted ? window.CreatedFullName : null);
    }
}
