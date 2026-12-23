using Sshelfy.Core.Hosts;

namespace Sshelfy.App.ViewModels;

/// <summary>A row that can stand for a saved host. The shared host tile style (Border.hostTile) reads the host's color through it.</summary>
public interface IHostRow
{
    HostProfile? Host { get; }
}
