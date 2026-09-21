﻿using System.Windows.Controls;

namespace KompasOS.UI.Views.Profile;

/// <summary>
/// İşçi profilinin gövdəsi. Özü VM qəbul ETMİR — <c>DataContext</c> valideyndən
/// miras alınır, çünki hər iki işlədici (Profil ekranı və İşçilər panelinin sağ
/// şübəsi) onsuz da eyni <c>EmployeeProfileViewModel</c> nüsxəsini idarə edir.
/// </summary>
public partial class EmployeeProfileCard : UserControl
{
    public EmployeeProfileCard() => InitializeComponent();
}
