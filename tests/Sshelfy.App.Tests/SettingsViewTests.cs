using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Sshelfy.App.Services;
using Sshelfy.App.ViewModels.Tabs;
using Sshelfy.App.Views.Tabs;
using Sshelfy.Core.Settings;
using Sshelfy.Core.Terminal;

namespace Sshelfy.App.Tests;

public sealed class SettingsViewTests
{
    private static async Task<Window> OpenAsync()
    {
        var vm = new SettingsTabViewModel(new MemorySettings(), new FixedTheme(), new FakeVault(), new ScriptedDialogs(), new NoShell(),
            Path.GetTempPath(), new NoRecordings(), new NoFiles());
        var window = UiHelpers.Show(new SettingsTabView { DataContext = vm }, 1000, 3000);
        await UiHelpers.SettleAsync();
        return window;
    }

    [AvaloniaFact]
    public async Task Fields_in_rows_share_one_height_and_one_column()
    {
        var window = await OpenAsync();
        var rows = window.FindAll<Border>().Where(b => b.Classes.Contains("row")).ToList();
        var column = rows
            .SelectMany(r => r.FindAll<Control>())
            .Where(c => c is ComboBox or NumericUpDown || (c is TextBox && c.FindAncestorOfType<NumericUpDown>() is null) || c.Classes.Contains("segmented"))
            .Where(c => Math.Abs(c.Bounds.Width - 200) < 0.5)
            .ToList();

        Assert.True(column.Count >= 12, $"{column.Count} fields are 200 wide");
        Assert.All(column, f => Assert.Equal(30, f.Bounds.Height, 0.5));
        var right = column.Select(f => Math.Round(f.TranslatePoint(new Point(f.Bounds.Width, 0), window)!.Value.X)).Distinct().ToList();
        Assert.Single(right);
    }

    [AvaloniaFact]
    public async Task Choosing_top_in_the_path_bar_row_saves_the_setting()
    {
        var settings = new MemorySettings();
        var vm = new SettingsTabViewModel(settings, new FixedTheme(), new FakeVault(), new ScriptedDialogs(), new NoShell(),
            Path.GetTempPath(), new NoRecordings(), new NoFiles());
        var window = UiHelpers.Show(new SettingsTabView { DataContext = vm }, 1000, 3000);
        await UiHelpers.SettleAsync();

        window.Click(window.Find<RadioButton>(r => r.Content as string == "Top"));

        Assert.Equal(SftpPathBarPosition.Top, settings.Current.SftpPathBar);
    }

    private sealed class FixedTheme : IThemeService
    {
        public AppTheme Current => AppTheme.System;

        public bool IsDark => true;

        public event EventHandler? Changed { add { } remove { } }

        public void Apply(AppTheme theme)
        {
        }
    }

    private sealed class NoRecordings : ISessionLogStore
    {
        public string Directory => Path.GetTempPath();

        public Task<ISessionLogSink> CreateAsync(string hostName, SessionLogFormat format, bool encrypt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IReadOnlyList<SessionLogInfo> List() => [];

        public Task<string> ReadAllTextAsync(string filePath, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);

        public int DeleteOlderThan(int retentionDays) => 0;

        public void Delete(string filePath)
        {
        }
    }
}
