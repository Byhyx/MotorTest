using System.Collections.ObjectModel;

namespace MotorTester.Wpf.ViewModels;

public interface INodeWorkspaceManager
{
    ObservableCollection<NodeWorkspaceViewModel> Workspaces { get; }
    NodeWorkspaceViewModel GetOrAdd(byte nodeId);
    bool TryGet(byte nodeId, out NodeWorkspaceViewModel workspace);
    void SetNodeOnlineStatus(byte nodeId, bool isOnline);
    void SaveAllMileage();
    Task StopNodeAsync(byte nodeId);
    Task StopAllAsync();
}
