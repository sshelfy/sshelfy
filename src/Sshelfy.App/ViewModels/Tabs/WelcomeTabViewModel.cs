using Sshelfy.App.Localization;
using System.Windows.Input;

namespace Sshelfy.App.ViewModels.Tabs;

public sealed class WelcomeTabViewModel : TabViewModel
{
    public WelcomeTabViewModel(ICommand newHostCommand, ICommand quickConnectCommand, ICommand? aboutCommand = null)
    {
        Title = Loc.T("Start");
        NewHostCommand = newHostCommand;
        QuickConnectCommand = quickConnectCommand;
        AboutCommand = aboutCommand;
    }

    public override AppIcon Icon => AppIcon.House;

    public ICommand NewHostCommand { get; }

    public ICommand QuickConnectCommand { get; }

    public ICommand? AboutCommand { get; }

    public string VersionText => Loc.F("{0}  ·  About", Loc.F("Version {0}", Services.AppInfo.Version));
}
