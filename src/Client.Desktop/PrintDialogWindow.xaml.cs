using System.Windows;
using Client.Desktop.ViewModels;
using Client.Service;
using Shared.Contracts;

namespace Client.Desktop;

public partial class PrintDialogWindow : Window
{
    private bool _completedOrCancelledExplicitly;

    public PrintDialogWindow(ClientRuntimeEngine engine, CapturedJobMetadataDto captured)
    {
        InitializeComponent();
        var vm = new PrintDialogViewModel(engine, captured, _ =>
        {
            _completedOrCancelledExplicitly = true;
            Close();
        });
        DataContext = vm;
        Loaded += async (_, _) =>
        {
            Topmost = true;
            Activate();
            Focus();
            Topmost = false;
            await vm.InitializeAsync();
        };
        Closing += async (_, _) =>
        {
            if (!_completedOrCancelledExplicitly)
            {
                await engine.CancelCapturedOrOfflineJobAsync(captured.JobId);
            }
        };
    }
}
