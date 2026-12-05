using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using FgoAuto.Controls;
using FgoAuto.ViewModels;

namespace FgoAuto.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _boundViewModel;

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnWindowOpened;
        DataContextChanged += OnDataContextChanged;
        Closed += OnWindowClosed;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.ReplaySplashRequested -= OnReplaySplashRequested;
        _boundViewModel = DataContext as MainViewModel;
        if (_boundViewModel is not null)
            _boundViewModel.ReplaySplashRequested += OnReplaySplashRequested;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel { ShowSplashAnimation: true })
            Splash.Play();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.ReplaySplashRequested -= OnReplaySplashRequested;
    }

    private void OnReplaySplashRequested()
    {
        SettingsButton.Flyout?.Hide();
        Splash.Play();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && DataContext is MainViewModel viewModel)
            viewModel.SetPreviewSuspended(WindowState == WindowState.Minimized);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Splash.IsVisible && e.Key is Key.Escape or Key.Space or Key.Enter)
        {
            Splash.Skip();
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void OnPreviewSelectionUpdated(object? sender, SelectionRegionEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
            viewModel.UpdateTemplateSelectionHint(e.Left, e.Top, e.Width, e.Height);
    }

    private void OnPreviewSelectionCompleted(object? sender, SelectionRegionEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.CreateTemplateFromSelection(e.Left, e.Top, e.Width, e.Height);
            if (viewModel.HasPendingSelection)
                PendingTargetNameBox.Focus();
        }
    }

    private void OnPreviewOverlayDismissed(object? sender, EventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
            viewModel.ClearMatchOverlayCommand.Execute(null);
    }

    private void OnRuleTargetNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is MainViewModel viewModel && e.Key == Key.Enter)
        {
            viewModel.RenameSelectedRuleTargetCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPendingTargetNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
            return;
        if (e.Key == Key.Enter)
        {
            viewModel.ConfirmPendingSelectionAddRuleCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.CancelPendingSelectionCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnRuleSetNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
            return;
        if (e.Key == Key.Enter)
        {
            viewModel.RenameRuleSetCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.CancelRenameRuleSetCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnTargetNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel viewModel)
            return;
        if (e.Key == Key.Enter)
        {
            viewModel.RenameSelectedImageTargetCommand.Execute(null);
            e.Handled = true;
        }
    }
}
