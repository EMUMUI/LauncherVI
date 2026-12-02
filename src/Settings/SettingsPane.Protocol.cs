using System;

namespace LauncherVI;

public sealed partial class SettingsPane
{
    internal void SelectAccountCategory() => SelectCategory(Array.IndexOf(_categories, AccountButton));
}
