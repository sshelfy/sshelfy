using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Sshelfy.App.ViewModels;
using Sshelfy.App.Views;
using Sshelfy.Core.Hosts;
using Sshelfy.Core.Settings;

namespace Sshelfy.App.Tests;

public sealed class CommandPaletteTests
{
    [AvaloniaFact]
    public async Task Host_rows_carry_the_production_flag_and_color()
    {
        var (shell, _) = await OpenPaletteAsync("palette-flags");
        var palette = shell.CommandPalette;

        var production = palette.Items.Single(i => i.Title == "palette-flags-prod");
        Assert.Equal((true, true, false), (production.IsHost, production.IsProduction, production.HasColor));
        var colored = palette.Items.Single(i => i.Title == "palette-flags-colored");
        Assert.Equal((true, false, true), (colored.IsHost, colored.IsProduction, colored.HasColor));

        palette.Query = ">";
        Assert.NotEmpty(palette.Items);
        Assert.All(palette.Items, i => Assert.Equal((false, false, false), (i.IsHost, i.IsProduction, i.HasColor)));
    }

    [AvaloniaFact]
    public async Task A_production_host_has_the_red_tile_and_says_so_in_text()
    {
        var (shell, window) = await OpenPaletteAsync("palette-look");

        var production = Row(window, "palette-look-prod");
        Assert.Contains("production", Tile(production).Classes);
        Assert.True(Marker(production).IsVisible);

        var colored = Row(window, "palette-look-colored");
        Assert.DoesNotContain("production", Tile(colored).Classes);
        Assert.Equal(Color.Parse("#22A06B"), Assert.IsAssignableFrom<ISolidColorBrush>(Tile(colored).Background).Color);
        Assert.False(Marker(colored).IsVisible);

        shell.CommandPalette.Query = ">";
        await UiHelpers.SettleAsync();
        Assert.All(window.FindAll<ListBoxItem>().Where(i => i.DataContext is PaletteItem), row =>
        {
            Assert.False(Tile(row).IsVisible);
            Assert.False(Marker(row).IsVisible);
        });
    }

    [AvaloniaFact]
    public async Task Text_on_the_selected_row_is_as_readable_as_its_title()
    {
        var (shell, window) = await OpenPaletteAsync("palette-selected");
        shell.CommandPalette.SelectedItem = shell.CommandPalette.Items.Single(i => i.Title == "palette-selected-prod");
        await UiHelpers.SettleAsync();

        var selected = Row(window, "palette-selected-prod");
        var primary = Brush(window, "Brush.Text.Primary");
        Assert.All(selected.FindAll<TextBlock>().Where(t => t.Classes.Contains("caption")), t => Assert.Equal(primary, ColorOf(t)));
        // Solid, because the translucent red of the sidebar turns purple on the accent fill.
        Assert.Equal(Brush(window, "Brush.Danger"), Assert.IsAssignableFrom<ISolidColorBrush>(Tile(selected).Background).Color);

        var other = Row(window, "palette-selected-colored");
        Assert.Equal(Brush(window, "Brush.Text.Tertiary"), ColorOf(other.Find<TextBlock>(t => t.Text == "me@colored.example.com")));
    }

    private static async Task<(ShellViewModel Shell, ShellWindow Window)> OpenPaletteAsync(string prefix)
    {
        var services = Bootstrapper.BuildServices();
        var catalog = services.GetRequiredService<IHostCatalog>();
        await catalog.InitializeAsync();
        await catalog.SaveHostAsync(new HostProfile { Name = prefix + "-prod", Address = "prod.example.com", Username = "me", IsProduction = true }, null);
        await catalog.SaveHostAsync(new HostProfile { Name = prefix + "-colored", Address = "colored.example.com", Username = "me", Color = LabelColor.Green }, null);
        var shell = services.GetRequiredService<ShellViewModel>();
        var window = new ShellWindow { DataContext = shell };
        window.Show();
        shell.CommandPalette.Open();
        shell.CommandPalette.Query = prefix; // the data folder is shared with the other tests
        await UiHelpers.SettleAsync();
        return (shell, window);
    }

    private static ListBoxItem Row(ShellWindow window, string title) =>
        window.Find<ListBoxItem>(i => i.DataContext is PaletteItem item && item.Title == title);

    private static Border Tile(ListBoxItem row) => row.Find<Border>(b => b.Classes.Contains("hostTile"));

    private static TextBlock Marker(ListBoxItem row) => row.Find<TextBlock>(t => t.Text == "Production server");

    private static Color ColorOf(TextBlock text) => Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color;

    private static Color Brush(ShellWindow window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush));
        return Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;
    }
}
