using System.Windows;
using BookHub.App.ViewModels;
using BookHub.Core.Models;

namespace BookHub.App.Views;

public partial class AutoClassificationPreviewWindow : Window
{
    private readonly AutoClassificationPreviewViewModel _viewModel;
    private readonly CancellationTokenSource _cts = new();

    public AutoClassificationPreviewWindow(AutoClassificationPreviewViewModel viewModel, bool autoStartAnalysis = true)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.RequestClose += () =>
        {
            if (_viewModel.WasApplied)
            {
                RestartCountdownDialogWindow.PromptAndRestartIfConfirmed(this, 30);
            }

            DialogResult = _viewModel.WasApplied;
            Close();
        };

        if (autoStartAnalysis)
        {
            Loaded += async (_, _) => await _viewModel.RunAnalysisAsync(useLocalAi: false, ct: _cts.Token);
        }

        Closed += (_, _) =>
        {
            _cts.Cancel();
            _viewModel.StopAiRefinementCommand.Execute(null);
        };
    }

    private void StagingTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is StagingTreeNode node)
        {
            _viewModel.SelectedNode = node;
            if (!_viewModel.IsTabAllTree)
            {
                _viewModel.ActiveFilterTab = "AllTree";
            }
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        DialogResult = false;
        Close();
    }
}
