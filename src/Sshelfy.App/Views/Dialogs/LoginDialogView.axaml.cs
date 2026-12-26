using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Sshelfy.App.Controls;
using Sshelfy.App.ViewModels.Dialogs;

namespace Sshelfy.App.Views.Dialogs;

public partial class LoginDialogView : UserControl
{
    public LoginDialogView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        MessageFirst.Content = MessageLast.Content = null;
        if (DataContext is LoginDialogViewModel dialog)
            (dialog.HasCode ? MessageLast : MessageFirst).Content = CreateMessage(dialog);
    }

    /// <summary>The server's own words, with links that open.</summary>
    private LinkTextBlock CreateMessage(LoginDialogViewModel dialog)
    {
        var text = new LinkTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = dialog.HasCode ? 12 : 14,
            OpenLink = url => dialog.Links.First(l => l.Address == url).OpenPage(),
        };
        if (dialog.HasCode)
            text.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Brush.Text.Secondary"));

        var rest = 0;
        foreach (var (start, address) in dialog.Links.Select(l => (dialog.Message.IndexOf(l.Address, StringComparison.Ordinal), l.Address)).OrderBy(l => l.Item1))
        {
            // One address can be the beginning of another.
            if (start < rest)
                continue;
            text.Inlines!.Add(new Run(dialog.Message[rest..start]));
            var link = new Run(address);
            link.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Brush.Accent.Text"));
            text.Inlines.Add(link);
            text.Links.Add(new(start, address.Length, address));
            rest = start + address.Length;
        }

        text.Inlines!.Add(new Run(dialog.Message[rest..]));
        return text;
    }
}
