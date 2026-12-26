using System.Windows.Media.Imaging;

using BookHub.Core.Ocr;

using BookHub.Core.Pdf;

using System.Windows.Threading;

using System.Diagnostics;

using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BookHub.App.ViewModels;
using BookHub.Core.Models;
using BookHub.Core.Services;

namespace BookHub.App.Views;

public partial class ReaderWindow : Window
{

    // PDF Links and Marquee Snipping OCR
    private readonly HashSet<Canvas> _loadedLinkCanvases = [];
    private readonly DispatcherTimer _linkHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private PdfPageLinkInfo? _hoveredLink;
    private Border? _hoveredLinkBorder;

    private bool _isSnippingDragging;
    private Point _snipStartPoint;
    private int _lastSnippedPageNumber = 1;
    private PdfNormalizedRect _lastSnippedNormRegion;
    private BitmapSource? _lastSnippedBitmap;

    private readonly ReaderViewModel _viewModel;
    private readonly UserSettingsService _settingsService;
    private readonly Func<Task>? _onClosedCallback;
    private DocumentTabViewModel? _observedTab;

    // Snapshot before entering Fullscreen (F11)
    private WindowState _previousWindowState = WindowState.Normal;
    private WindowStyle _previousWindowStyle = WindowStyle.SingleBorderWindow;
    private ResizeMode _previousResizeMode = ResizeMode.CanResize;
    private Rect _previousNormalBounds = new(120, 80, 1360, 880);

    public ReaderWindow(ReaderViewModel viewModel, UserSettingsService settingsService, Func<Task>? onClosedCallback = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settingsService = settingsService;
        _onClosedCallback = onClosedCallback;
        _linkHoverTimer.Tick += OnLinkHoverTimer_Tick;

        DataContext = _viewModel;
        _viewModel.OpenTabs.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(new Action(UpdateTabOverflowIndicators));
        ObserveActiveTab(_viewModel.ActiveTab);

        RestoreReaderWindowGeometry();
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.FocusViewportRequested += FocusReadingViewport;

        Loaded += async (_, _) =>
        {
            if (PrimaryViewportHost.ActualWidth > 80 && PrimaryViewportHost.ActualHeight > 80)
            {
                _viewModel.UpdateViewportDimensions(PrimaryViewportHost.ActualWidth, PrimaryViewportHost.ActualHeight);
            }
            await _viewModel.InitializeAllTabsAsync();
            UpdateTabOverflowIndicators();
            RestoreActiveTabScrollPosition();
        };
        Closing += OnWindowClosing;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.IsTocVisible))
        {
            ApplyTocColumnCollapseState(_viewModel.IsTocVisible);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.IsAnnotationsVisible))
        {
            ApplyNotesColumnCollapseState(_viewModel.IsAnnotationsVisible);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.IsFullScreen))
        {
            ApplyFullScreenWindowState(_viewModel.IsFullScreen);
        }
        else if (e.PropertyName == nameof(ReaderViewModel.ActiveTab))
        {
            ObserveActiveTab(_viewModel.ActiveTab);
            Dispatcher.BeginInvoke(new Action(RestoreActiveTabScrollPosition));
        }
    }

    private void ObserveActiveTab(DocumentTabViewModel? tab)
    {
        if (_observedTab != null)
            _observedTab.PropertyChanged -= OnActiveTabPropertyChanged;

        _observedTab = tab;
        if (_observedTab != null)
            _observedTab.PropertyChanged += OnActiveTabPropertyChanged;
    }

    private void OnActiveTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentTabViewModel.CurrentPage) ||
            e.PropertyName == nameof(DocumentTabViewModel.ViewMode) ||
            (e.PropertyName == nameof(DocumentTabViewModel.IsLoading) && sender is DocumentTabViewModel { IsLoading: false }))
        {
            Dispatcher.BeginInvoke(new Action(RestoreActiveTabScrollPosition));
        }
    }

    private void ApplyTocColumnCollapseState(bool isTocVisible)
    {
        if (isTocVisible)
        {
            double restoredWidth = Math.Clamp(_settingsService.Current.ReaderTocWidth, 180, 500);
            TocSidebarColumn.MinWidth = 180;
            TocSidebarColumn.MaxWidth = 500;
            TocSidebarColumn.Width = new GridLength(restoredWidth);
            TocSplitterColumn.Width = new GridLength(5);
        }
        else
        {
            if (TocSidebarColumn.ActualWidth >= 180)
            {
                _settingsService.Current.ReaderTocWidth = Math.Clamp(TocSidebarColumn.ActualWidth, 180, 500);
            }
            TocSidebarColumn.MinWidth = 0;
            TocSidebarColumn.MaxWidth = 0;
            TocSidebarColumn.Width = new GridLength(0);
            TocSplitterColumn.Width = new GridLength(0);
        }
    }

    private void ApplyNotesColumnCollapseState(bool isNotesVisible)
    {
        if (isNotesVisible)
        {
            double restoredWidth = Math.Clamp(_settingsService.Current.ReaderNotesWidth, 200, 600);
            NotesSidebarColumn.MinWidth = 200;
            NotesSidebarColumn.MaxWidth = 600;
            NotesSidebarColumn.Width = new GridLength(restoredWidth);
            NotesSplitterColumn.Width = new GridLength(5);
        }
        else
        {
            if (NotesSidebarColumn.ActualWidth >= 200)
            {
                _settingsService.Current.ReaderNotesWidth = Math.Clamp(NotesSidebarColumn.ActualWidth, 200, 600);
            }
            NotesSidebarColumn.MinWidth = 0;
            NotesSidebarColumn.MaxWidth = 0;
            NotesSidebarColumn.Width = new GridLength(0);
            NotesSplitterColumn.Width = new GridLength(0);
        }
    }

    private void PrimaryViewportHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 80 && e.NewSize.Height > 80)
        {
            _viewModel.UpdateViewportDimensions(e.NewSize.Width, e.NewSize.Height);
        }

        if (_viewModel.IsTocVisible && TocSidebarColumn.ActualWidth >= 180)
        {
            _settingsService.Current.ReaderTocWidth = Math.Clamp(TocSidebarColumn.ActualWidth, 180, 500);
        }
    }

    private void RestoreReaderWindowGeometry()
    {
        var workArea = SystemParameters.WorkArea;
        MaxHeight = workArea.Height + 14;
        MaxWidth = workArea.Width + 14;

        var s = _settingsService.Current;

        // Restore TOC Sidebar Width (clamped to [180, 500])
        double tocWidth = Math.Clamp(s.ReaderTocWidth, 180, 500);
        TocSidebarColumn.MinWidth = 180;
        TocSidebarColumn.MaxWidth = 500;
        TocSidebarColumn.Width = new GridLength(tocWidth);

        // Restore Notes Sidebar Width (clamped to [200, 600])
        double notesWidth = Math.Clamp(s.ReaderNotesWidth, 200, 600);
        NotesSidebarColumn.MinWidth = 200;
        NotesSidebarColumn.MaxWidth = 600;
        NotesSidebarColumn.Width = new GridLength(notesWidth);
        ApplyNotesColumnCollapseState(_viewModel.IsAnnotationsVisible);

        if (s.ReaderWindowWidth >= 700 && s.ReaderWindowHeight >= 500)
        {
            Width = Math.Min(s.ReaderWindowWidth, workArea.Width);
            Height = Math.Min(s.ReaderWindowHeight, workArea.Height);
        }

        // Off-screen protection (handles disconnected monitors or resolution changes)
        bool hasValidPosition = !double.IsNaN(s.ReaderWindowLeft) &&
                                !double.IsNaN(s.ReaderWindowTop) &&
                                s.ReaderWindowLeft >= SystemParameters.VirtualScreenLeft - 50 &&
                                s.ReaderWindowTop >= SystemParameters.VirtualScreenTop - 50 &&
                                s.ReaderWindowLeft + 200 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
                                s.ReaderWindowTop + 200 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

        if (hasValidPosition)
        {
            Left = Math.Clamp(s.ReaderWindowLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
            Top = Math.Clamp(s.ReaderWindowTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
        }
        else
        {
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
        }

        _previousNormalBounds = new Rect(Left, Top, Width, Height);
        WindowState = s.ReaderWindowState == "Maximized" ? WindowState.Maximized : WindowState.Normal;
        _previousWindowState = WindowState;
    }

    private void ApplyFullScreenWindowState(bool isFullScreen)
    {
        if (isFullScreen)
        {
            _previousWindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _previousWindowStyle = WindowStyle;
            _previousResizeMode = ResizeMode;
            if (WindowState == WindowState.Normal)
            {
                _previousNormalBounds = new Rect(Left, Top, Width, Height);
            }

            MaxHeight = double.PositiveInfinity;
            MaxWidth = double.PositiveInfinity;

            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            var workArea = SystemParameters.WorkArea;
            MaxHeight = workArea.Height + 14;
            MaxWidth = workArea.Width + 14;

            WindowStyle = _previousWindowStyle;
            ResizeMode = _previousResizeMode;

            if (_previousWindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
                if (_previousNormalBounds.Width >= 700 && _previousNormalBounds.Height >= 500)
                {
                    Left = _previousNormalBounds.Left;
                    Top = _previousNormalBounds.Top;
                    Width = _previousNormalBounds.Width;
                    Height = _previousNormalBounds.Height;
                }
            }
        }

        FocusReadingViewport();
    }

    private void SaveReaderWindowGeometry()
    {
        if (_viewModel.IsFullScreen)
        {
            _viewModel.ToggleFullScreenCommand.Execute(null);
        }

        var s = _settingsService.Current;
        s.ReaderWindowState = WindowState == WindowState.Maximized ? "Maximized" : "Normal";
        if (WindowState == WindowState.Normal)
        {
            s.ReaderWindowWidth = Width;
            s.ReaderWindowHeight = Height;
            s.ReaderWindowLeft = Left;
            s.ReaderWindowTop = Top;
        }

        if (_viewModel.IsTocVisible && TocSidebarColumn.ActualWidth >= 180)
        {
            s.ReaderTocWidth = Math.Clamp(TocSidebarColumn.ActualWidth, 180, 500);
        }

        if (_viewModel.IsAnnotationsVisible && NotesSidebarColumn.ActualWidth >= 200)
        {
            s.ReaderNotesWidth = Math.Clamp(NotesSidebarColumn.ActualWidth, 200, 600);
        }

        _settingsService.Save();
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        try
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            SaveReaderWindowGeometry();
            await _viewModel.SaveAllTabsProgressAsync();
            _viewModel.Dispose();
            if (_onClosedCallback != null)
            {
                await _onClosedCallback();
            }
        }
        catch (Exception logEx)
        {
            BookHub.Core.Reliability.AppLogger.Debug(logEx, "ReaderWindow.xaml.cs catch fallback.");
            // Ignore shutdown errors
        }
    }

    private async void TocTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is TocItem tocItem && tocItem.PageNumber > 0 && _viewModel.ActiveTab != null)
        {
            await _viewModel.ActiveTab.GoToPageAsync(tocItem.PageNumber);
            ScrollReaderToCurrentPage();
        }
    }

    private async void AnnotationsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is AnnotationRecord ann && _viewModel.ActiveTab != null)
        {
            await _viewModel.ActiveTab.GoToPageAsync(ann.PageNumber);
            ScrollReaderToCurrentPage();
        }
    }

    private void ReaderTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && !string.IsNullOrWhiteSpace(tb.SelectedText) && tb.SelectedText.Length >= 2)
        {
            var text = tb.SelectedText.Trim();
            _viewModel.NewQuoteInput = text;
            _viewModel.IsAnnotationsVisible = true;
            try
            {
                Clipboard.SetText(text);
            }
            catch { /* Ignore transient clipboard access lock */ }
        }
    }

    private async void PageJumpTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await _viewModel.JumpToInputPageCommand.ExecuteAsync(null);
            ScrollReaderToCurrentPage();
            FocusReadingViewport();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FocusReadingViewport();
        }
    }

    private void PageSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SliderPreviewText != null)
        {
            SliderPreviewText.Text = $"Стор. {(int)Math.Round(e.NewValue)}";
        }
    }

    private async void PageSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.ActiveTab != null)
        {
            int target = (int)Math.Round(PageSlider.Value);
            await _viewModel.ActiveTab.GoToPageAsync(target);
            ScrollReaderToCurrentPage();
            FocusReadingViewport();
        }
    }

    private void PdfScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (e.Delta > 0)
                _viewModel.ZoomInCommand.Execute(null);
            else
                _viewModel.ZoomOutCommand.Execute(null);
        }
    }

    private void TabStripScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        UpdateTabOverflowIndicators();

    private void TabStripScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateTabOverflowIndicators();

    private void TabStripScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TabStripScrollViewer.ScrollableWidth <= 0)
            return;

        e.Handled = true;
        TabStripScrollViewer.ScrollToHorizontalOffset(
            Math.Clamp(TabStripScrollViewer.HorizontalOffset - e.Delta, 0, TabStripScrollViewer.ScrollableWidth));
    }

    private void UpdateTabOverflowIndicators()
    {
        if (TabStripScrollViewer == null || TabListBox == null || !TabStripScrollViewer.IsLoaded)
            return;

        int hiddenLeft = 0;
        int hiddenRight = 0;
        double viewportWidth = TabStripScrollViewer.ViewportWidth;
        for (int i = 0; i < _viewModel.OpenTabs.Count; i++)
        {
            if (TabListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                continue;

            Rect bounds = item.TransformToAncestor(TabStripScrollViewer)
                .TransformBounds(new Rect(new Point(), item.RenderSize));
            if (bounds.Right <= 0)
                hiddenLeft++;
            else if (bounds.Left >= viewportWidth)
                hiddenRight++;
        }

        LeftTabOverflowButton.Content = $"◀ {hiddenLeft}";
        RightTabOverflowButton.Content = $"{hiddenRight} ▶";
        LeftTabOverflowButton.Visibility = hiddenLeft > 0 ? Visibility.Visible : Visibility.Collapsed;
        RightTabOverflowButton.Visibility = hiddenRight > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void LeftTabOverflowButton_Click(object sender, RoutedEventArgs e) =>
        await ScrollTabStripToHiddenTabAsync(left: true);

    private async void RightTabOverflowButton_Click(object sender, RoutedEventArgs e) =>
        await ScrollTabStripToHiddenTabAsync(left: false);

    private async Task ScrollTabStripToHiddenTabAsync(bool left)
    {
        double distance = 0;
        for (int i = 0; i < _viewModel.OpenTabs.Count; i++)
        {
            if (TabListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                continue;

            Rect bounds = item.TransformToAncestor(TabStripScrollViewer)
                .TransformBounds(new Rect(new Point(), item.RenderSize));
            if (left && bounds.Right <= 0)
                distance = item.ActualWidth;
            else if (!left && bounds.Left >= TabStripScrollViewer.ViewportWidth)
            {
                distance = item.ActualWidth;
                break;
            }
        }

        if (distance <= 0)
            return;

        double from = TabStripScrollViewer.HorizontalOffset;
        double to = Math.Clamp(from + (left ? -distance : distance), 0, TabStripScrollViewer.ScrollableWidth);
        const int steps = 10;
        for (int step = 1; step <= steps; step++)
        {
            TabStripScrollViewer.ScrollToHorizontalOffset(from + (to - from) * step / steps);
            await Task.Delay(12);
        }
    }

    private void ContinuousListBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ListBox listBox || listBox.DataContext is not DocumentTabViewModel tab ||
            FindVisualChild<ScrollViewer>(listBox) is not { } scrollViewer || e.ExtentHeightChange == 0 && e.VerticalChange == 0)
            return;

        tab.SavedScrollOffset = scrollViewer.VerticalOffset;
        double stride = Math.Max(1, tab.ContinuousPageItemHeight);
        int firstVisible = Math.Clamp((int)(scrollViewer.VerticalOffset / stride) + 1, 1, tab.TotalPages);
        int lastVisible = Math.Clamp((int)Math.Ceiling((scrollViewer.VerticalOffset + scrollViewer.ViewportHeight) / stride) + 1, firstVisible, tab.TotalPages);
        _ = tab.RenderContinuousPagesAsync(firstVisible, lastVisible);
    }

    private void PagedScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer scrollViewer &&
            scrollViewer.DataContext is DocumentTabViewModel tab &&
            e.VerticalChange != 0)
        {
            tab.SavedScrollOffset = scrollViewer.VerticalOffset;
        }
    }

    private void RestoreActiveTabScrollPosition()
    {
        if (_viewModel.ActiveTab is not { } tab)
            return;

        if (tab.IsContinuousVerticalMode)
        {
            ListBox listBox = tab.IsPdfMode ? PdfContinuousListBox : TextContinuousListBox;
            if (tab.CurrentPage > 0 && tab.CurrentPage <= tab.ContinuousWindowPages.Count)
                listBox.ScrollIntoView(tab.ContinuousWindowPages[tab.CurrentPage - 1]);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (FindVisualChild<ScrollViewer>(listBox) is { } scrollViewer)
                    scrollViewer.ScrollToVerticalOffset(tab.SavedScrollOffset);
            }));
        }
        else if (tab.IsPdfMode)
        {
            PdfScrollViewer.ScrollToVerticalOffset(tab.SavedScrollOffset);
        }
        else
        {
            TextScrollViewer.ScrollToVerticalOffset(tab.SavedScrollOffset);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            if (FindVisualChild<T>(child) is { } descendant)
                return descendant;
        }

        return null;
    }

    private static bool IsEditableInputFocused() =>
        Keyboard.FocusedElement is TextBox { IsReadOnly: false };

    private ScrollViewer? GetActiveReadingScrollViewer()
    {
        if (_viewModel.ActiveTab is not { } tab)
            return null;

        if (tab.IsContinuousVerticalMode)
        {
            ListBox listBox = tab.IsPdfMode ? PdfContinuousListBox : TextContinuousListBox;
            return FindVisualChild<ScrollViewer>(listBox);
        }

        return tab.IsPdfMode ? PdfScrollViewer : TextScrollViewer;
    }

    private FrameworkElement GetActiveReadingControl()
    {
        if (_viewModel.ActiveTab is { } tab)
        {
            if (tab.IsContinuousVerticalMode)
            {
                return tab.IsPdfMode ? PdfContinuousListBox : TextContinuousListBox;
            }

            return tab.IsPdfMode ? PdfScrollViewer : TextScrollViewer;
        }

        return PrimaryViewportHost;
    }

    public void FocusReadingViewport()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(FocusReadingViewport));
            return;
        }

        Keyboard.ClearFocus();
        FrameworkElement target = GetActiveReadingControl();
        target.Focus();
        Keyboard.Focus(target);

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            FrameworkElement deferredTarget = GetActiveReadingControl();
            deferredTarget.Focus();
            Keyboard.Focus(deferredTarget);
        }));
    }

    private void ReadingViewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsEditableInputFocused())
        {
            Keyboard.ClearFocus();
            FrameworkElement target = GetActiveReadingControl();
            target.Focus();
            Keyboard.Focus(target);
        }
        else if (Keyboard.FocusedElement is not ScrollViewer and not ListBox)
        {
            FrameworkElement target = GetActiveReadingControl();
            target.Focus();
            Keyboard.Focus(target);
        }
    }

    private void ReadingViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        FocusReadingViewport();
    }

    private async Task ScrollOrStepVerticalAsync(double deltaPixels)
    {
        if (_viewModel.ActiveTab is not { } tab)
            return;

        ScrollViewer? sv = GetActiveReadingScrollViewer();
        if (sv != null && sv.ScrollableHeight > 1.0)
        {
            double current = sv.VerticalOffset;
            double target = Math.Clamp(current + deltaPixels, 0.0, sv.ScrollableHeight);
            if (Math.Abs(target - current) > 0.5)
            {
                sv.ScrollToVerticalOffset(target);
                return;
            }
        }

        if (!tab.IsContinuousVerticalMode)
        {
            if (deltaPixels > 0)
            {
                await _viewModel.NextPageCommand.ExecuteAsync(null);
                ScrollReaderToCurrentPage();
            }
            else if (deltaPixels < 0)
            {
                await _viewModel.PreviousPageCommand.ExecuteAsync(null);
                ScrollReaderToCurrentPage();
            }
        }
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {

        if ((e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.None) ||
            (e.Key == Key.S && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            e.Handled = true;
            _viewModel.ToggleSnippingToolCommand.Execute(null);
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_viewModel.IsSnippingToolActive)
            {
                e.Handled = true;
                _viewModel.IsSnippingToolActive = false;
                SnipSelectionRect.Visibility = Visibility.Collapsed;
                return;
            }
            if (OcrResultPopup != null && OcrResultPopup.IsOpen)
            {
                e.Handled = true;
                OcrResultPopup.IsOpen = false;
                return;
            }
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            e.Handled = true;
            FocusSearchBox();
            return;
        }

        if (e.Key == Key.F3)
        {
            e.Handled = true;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                await _viewModel.PreviousSearchMatchCommand.ExecuteAsync(null);
            }
            else
            {
                await _viewModel.NextSearchMatchCommand.ExecuteAsync(null);
            }
            ScrollReaderToCurrentPage();
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.P)
        {
            e.Handled = true;
            _viewModel.PrintCurrentPageCommand.Execute(null);
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            e.Handled = true;
            await _viewModel.OpenAnotherFileInTabCommand.ExecuteAsync(null);
            return;
        }

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.W)
        {
            e.Handled = true;
            await _viewModel.CloseTabCommand.ExecuteAsync(_viewModel.ActiveTab);
            return;
        }

        if (IsEditableInputFocused())
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                FocusReadingViewport();
            }
            return;
        }

        if (e.Key is Key.S or Key.V ||
            (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S))
        {
            e.Handled = true;
            if (_viewModel.CanSelectText)
            {
                _viewModel.ToggleTextSelectionMode();
            }
            else
            {
                _viewModel.IsTextSelectionMode = false;
            }
            return;
        }

        if (e.Key is Key.F11 or Key.F)
        {
            e.Handled = true;
            _viewModel.ToggleFullScreenCommand.Execute(null);
            return;
        }

        if (e.Key == Key.Escape && _viewModel.IsFullScreen)
        {
            e.Handled = true;
            _viewModel.ToggleFullScreenCommand.Execute(null);
            return;
        }

        if (e.Key == Key.Down)
        {
            e.Handled = true;
            await ScrollOrStepVerticalAsync(84.0);
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            await ScrollOrStepVerticalAsync(-84.0);
        }
        else if (e.Key == Key.Space)
        {
            e.Handled = true;
            double viewportStep = Math.Max(260.0, PrimaryViewportHost.ActualHeight * 0.85);
            double direction = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1.0 : 1.0;
            await ScrollOrStepVerticalAsync(direction * viewportStep);
        }
        else if (e.Key is Key.Right or Key.PageDown)
        {
            e.Handled = true;
            await _viewModel.NextPageCommand.ExecuteAsync(null);
            ScrollReaderToCurrentPage();
        }
        else if (e.Key is Key.Left or Key.PageUp)
        {
            e.Handled = true;
            await _viewModel.PreviousPageCommand.ExecuteAsync(null);
            ScrollReaderToCurrentPage();
        }
        else if (e.Key == Key.Home)
        {
            e.Handled = true;
            await _viewModel.FirstPageCommand.ExecuteAsync(null);
            ScrollReaderToCurrentPage();
        }
        else if (e.Key == Key.End)
        {
            e.Handled = true;
            await _viewModel.LastPageCommand.ExecuteAsync(null);
            ScrollReaderToCurrentPage();
        }
    }

    private void ScrollReaderToCurrentPage()
    {
        if (_viewModel.ActiveTab is not { } tab)
            return;

        if (tab.IsContinuousVerticalMode)
        {
            ListBox listBox = tab.IsPdfMode ? PdfContinuousListBox : TextContinuousListBox;
            if (tab.CurrentPage > 0 && tab.CurrentPage <= tab.ContinuousWindowPages.Count)
                listBox.ScrollIntoView(tab.ContinuousWindowPages[tab.CurrentPage - 1]);
        }
        else if (tab.IsPdfMode)
        {
            PdfScrollViewer.ScrollToTop();
        }
        else
        {
            TextScrollViewer.ScrollToTop();
        }
    }

    private async void TocItemRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TocItem tocItem } element)
        {
            if (FindVisualAncestor<TreeViewItem>(element) is { } treeViewItem)
            {
                treeViewItem.IsSelected = true;
            }

            e.Handled = true;
            if (_viewModel.ActiveTab != null)
            {
                await _viewModel.ActiveTab.GoToPageAsync(tocItem.PageNumber);
            }
            ScrollReaderToCurrentPage();
            FocusReadingViewport();
        }
    }

    private async void DocumentSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                await _viewModel.PreviousSearchMatchCommand.ExecuteAsync(null);
            }
            else
            {
                await _viewModel.NextSearchMatchCommand.ExecuteAsync(null);
            }
            ScrollReaderToCurrentPage();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _viewModel.ClearSearchCommand.Execute(null);
            FocusReadingViewport();
        }
    }

    private void FocusSearchBox()
    {
        DocumentSearchTextBox.Focus();
        Keyboard.Focus(DocumentSearchTextBox);
        DocumentSearchTextBox.SelectAll();
    }

    private void OpenRecentDropDownButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        PopulateRecentFilesDropDownMenu(menu);
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void PopulateRecentFilesDropDownMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        _viewModel.RefreshRecentFilesValidation();

        var recentItems = _viewModel.RecentFiles;
        if (recentItems.Count == 0)
        {
            var emptyItem = new MenuItem
            {
                Header = "Історія порожня",
                IsEnabled = false
            };
            menu.Items.Add(emptyItem);
            return;
        }

        foreach (var recentItem in recentItems)
        {
            bool fileExists = File.Exists(recentItem.FilePath);
            string fileName = !string.IsNullOrWhiteSpace(recentItem.FileName)
                ? recentItem.FileName
                : Path.GetFileName(recentItem.FilePath);

            var menuItem = new MenuItem
            {
                Header = fileExists ? fileName : $"{fileName} (недоступний)",
                ToolTip = recentItem.FilePath,
                IsEnabled = fileExists,
                Icon = new TextBlock
                {
                    Text = "📄",
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };

            if (fileExists)
            {
                var capturedEntry = recentItem;
                menuItem.Click += async (_, _) =>
                {
                    await _viewModel.OpenRecentFileFromToolbarCommand.ExecuteAsync(capturedEntry);
                };
            }

            menu.Items.Add(menuItem);
        }

        var separator = new Separator();
        if (Application.Current.TryFindResource("ThemedMenuSeparatorStyle") is Style separatorStyle)
        {
            separator.Style = separatorStyle;
        }
        menu.Items.Add(separator);

        var clearHistoryItem = new MenuItem
        {
            Header = "Очистити історію",
            Icon = new TextBlock
            {
                Text = "🗑",
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        clearHistoryItem.Click += (_, _) =>
        {
            _viewModel.ClearRecentFilesCommand.Execute(null);
        };
        menu.Items.Add(clearHistoryItem);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    // ==========================================
    // PDF Interactive Links Handlers
    // ==========================================

    private void PdfPageImage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Image { Parent: Panel parentPanel })
        {
            foreach (UIElement child in parentPanel.Children)
            {
                if (child is Canvas canvas && _loadedLinkCanvases.Contains(canvas))
                {
                    RenderLinksForCanvas(canvas);
                }
            }
        }
    }

    private void PdfLinksCanvas_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            _loadedLinkCanvases.Add(canvas);
            RenderLinksForCanvas(canvas);
        }
    }

    private void PdfLinksCanvas_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            _loadedLinkCanvases.Remove(canvas);
            canvas.Children.Clear();
        }
    }

    private void PdfLinksCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is Canvas canvas)
        {
            RenderLinksForCanvas(canvas);
        }
    }

    private static Rect GetRenderedImageRectInCanvas(Canvas canvas)
    {
        double canvasW = Math.Max(1.0, canvas.ActualWidth);
        double canvasH = Math.Max(1.0, canvas.ActualHeight);

        if (canvas.Parent is Panel parentPanel)
        {
            foreach (UIElement child in parentPanel.Children)
            {
                if (child is Image { Source: { } bmp } img && bmp.Width > 0 && bmp.Height > 0 && img.ActualWidth > 0 && img.ActualHeight > 0)
                {
                    Point offset = img.TransformToVisual(canvas).Transform(new Point(0, 0));
                    return new Rect(offset.X, offset.Y, img.ActualWidth, img.ActualHeight);
                }
            }
        }

        return new Rect(0, 0, canvasW, canvasH);
    }

    private void RenderLinksForCanvas(Canvas canvas)
    {
        canvas.Children.Clear();

        if (!canvas.IsLoaded || _viewModel.ActiveTab is not { } tab || !tab.IsPdfMode)
            return;

        int pageNumber = canvas.Tag is int p && p > 0 ? p : tab.CurrentPage;
        if (pageNumber <= 0 || pageNumber > tab.TotalPages)
            return;

        var links = tab.GetPageLinks(pageNumber);
        if (links.Count == 0)
            return;

        Rect imgRect = GetRenderedImageRectInCanvas(canvas);
        if (imgRect.Width <= 4.0 || imgRect.Height <= 4.0)
            return;

        var crop = tab.GetPageCropBox(pageNumber);

        foreach (var link in links)
        {
            double normX, normY, normW, normH;
            if (_viewModel.IsAutoCropMarginsEnabled)
            {
                normX = (link.NormLeft - crop.X) / crop.Width;
                normY = (link.NormTop - crop.Y) / crop.Height;
                normW = link.NormWidth / crop.Width;
                normH = link.NormHeight / crop.Height;

                if (normX + normW < 0.0 || normX > 1.0 || normY + normH < 0.0 || normY > 1.0)
                    continue;
            }
            else
            {
                normX = link.NormLeft;
                normY = link.NormTop;
                normW = link.NormWidth;
                normH = link.NormHeight;
            }

            double x = imgRect.X + normX * imgRect.Width;
            double y = imgRect.Y + normY * imgRect.Height;
            double w = Math.Max(6.0, normW * imgRect.Width);
            double h = Math.Max(10.0, normH * imgRect.Height);

            var border = new Border
            {
                Width = w,
                Height = h,
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Tag = link,
                ToolTip = link.IsExternal ? link.ExternalUrl : (link.TargetPage.HasValue ? $"Сторінка {link.TargetPage.Value} (Alt+← для повернення)" : null)
            };

            border.MouseEnter += (s, e) =>
            {
                border.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x38, 0xBD, 0xF8));
                border.BorderBrush = new SolidColorBrush(Color.FromArgb(0x80, 0x38, 0xBD, 0xF8));
                border.BorderThickness = new Thickness(0, 0, 0, 1.5);

                _hoveredLink = link;
                _hoveredLinkBorder = border;
                _linkHoverTimer.Stop();
                _linkHoverTimer.Start();
            };

            border.MouseLeave += (s, e) =>
            {
                border.Background = Brushes.Transparent;
                border.BorderBrush = Brushes.Transparent;
                border.BorderThickness = new Thickness(0);

                if (_hoveredLinkBorder == border)
                {
                    _linkHoverTimer.Stop();
                    _hoveredLink = null;
                    _hoveredLinkBorder = null;
                    if (LinkHoverPopup != null)
                        LinkHoverPopup.IsOpen = false;
                }
            };

            border.MouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                _linkHoverTimer.Stop();
                if (LinkHoverPopup != null) LinkHoverPopup.IsOpen = false;

                if (link.IsExternal && !string.IsNullOrWhiteSpace(link.ExternalUrl))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = link.ExternalUrl,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ReaderWindow fallback."); }
                }
                else if (link.TargetPage.HasValue)
                {
                    _ = _viewModel.NavigateWithHistoryAsync(link.TargetPage.Value, link.TargetNormY ?? 0.0);
                }
            };

            Canvas.SetLeft(border, x);
            Canvas.SetTop(border, y);
            canvas.Children.Add(border);
        }
    }

    private async void OnLinkHoverTimer_Tick(object? sender, EventArgs e)
    {
        _linkHoverTimer.Stop();

        if (_hoveredLink == null || _hoveredLinkBorder == null || !_hoveredLinkBorder.IsLoaded)
            return;

        if (_hoveredLink.IsExternal || !_hoveredLink.TargetPage.HasValue)
            return;

        int targetPage = _hoveredLink.TargetPage.Value;
        double targetNormY = _hoveredLink.TargetNormY ?? 0.0;

        if (_viewModel.ActiveTab is not { } tab)
            return;

        var previewBitmap = await tab.RenderPreviewSnippetAsync(targetPage, targetNormY);
        if (previewBitmap == null || _hoveredLinkBorder == null || !_hoveredLinkBorder.IsMouseOver)
            return;

        LinkHoverTitleText.Text = $"Сторінка {targetPage}";
        LinkHoverPreviewImage.Source = previewBitmap;
        LinkHoverPopup.PlacementTarget = _hoveredLinkBorder;
        LinkHoverPopup.IsOpen = true;
    }

    // ==========================================
    // Tools Drawer Handlers
    // ==========================================

    private void ToolsDrawer_MouseEnter(object sender, MouseEventArgs e)
    {
        _viewModel.IsToolsDrawerOpen = true;
    }

    private void ToolsDrawer_MouseLeave(object sender, MouseEventArgs e)
    {
        _viewModel.IsToolsDrawerOpen = false;
    }

    private void ToolsDrawerHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _viewModel.IsToolsDrawerOpen = !_viewModel.IsToolsDrawerOpen;
    }

    // ==========================================
    // Marquee Snipping & Windows OCR Handlers
    // ==========================================

    private void SnippingOverlayCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        _isSnippingDragging = true;
        _snipStartPoint = e.GetPosition(SnippingOverlayCanvas);
        Canvas.SetLeft(SnipSelectionRect, _snipStartPoint.X);
        Canvas.SetTop(SnipSelectionRect, _snipStartPoint.Y);
        SnipSelectionRect.Width = 0;
        SnipSelectionRect.Height = 0;
        SnipSelectionRect.Visibility = Visibility.Visible;
        SnippingOverlayCanvas.CaptureMouse();
        e.Handled = true;
    }

    private void SnippingOverlayCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isSnippingDragging) return;
        Point cur = e.GetPosition(SnippingOverlayCanvas);
        double x = Math.Min(_snipStartPoint.X, cur.X);
        double y = Math.Min(_snipStartPoint.Y, cur.Y);
        double w = Math.Abs(cur.X - _snipStartPoint.X);
        double h = Math.Abs(cur.Y - _snipStartPoint.Y);
        Canvas.SetLeft(SnipSelectionRect, x);
        Canvas.SetTop(SnipSelectionRect, y);
        SnipSelectionRect.Width = w;
        SnipSelectionRect.Height = h;
        e.Handled = true;
    }

    private async void SnippingOverlayCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isSnippingDragging) return;
        _isSnippingDragging = false;
        SnippingOverlayCanvas.ReleaseMouseCapture();
        SnipSelectionRect.Visibility = Visibility.Collapsed;
        _viewModel.IsSnippingToolActive = false;
        e.Handled = true;

        Point cur = e.GetPosition(SnippingOverlayCanvas);
        double x = Math.Min(_snipStartPoint.X, cur.X);
        double y = Math.Min(_snipStartPoint.Y, cur.Y);
        double w = Math.Abs(cur.X - _snipStartPoint.X);
        double h = Math.Abs(cur.Y - _snipStartPoint.Y);

        if (w < 12 || h < 12) return; // Ignore tiny accidental drags

        Rect snipRect = new Rect(x, y, w, h);
        await ProcessSnippedRegionAsync(snipRect);
    }

    private async Task ProcessSnippedRegionAsync(Rect snipCanvasRect)
    {
        var tab = _viewModel.ActiveTab;
        if (tab == null || !tab.IsPdfMode) return;

        Image? targetImage = null;
        int pageNum = tab.CurrentPage;
        Rect maxOverlap = Rect.Empty;

        List<Image> visibleImages = new();
        FindAllVisualChildren(PrimaryViewportHost, visibleImages);

        foreach (var img in visibleImages)
        {
            if (img.ActualWidth <= 0 || img.ActualHeight <= 0 || !img.IsVisible) continue;
            try
            {
                var transform = img.TransformToVisual(SnippingOverlayCanvas);
                Rect imgBounds = transform.TransformBounds(new Rect(0, 0, img.ActualWidth, img.ActualHeight));
                Rect overlap = Rect.Intersect(snipCanvasRect, imgBounds);
                if (!overlap.IsEmpty && (maxOverlap.IsEmpty || (overlap.Width * overlap.Height > maxOverlap.Width * maxOverlap.Height)))
                {
                    maxOverlap = overlap;
                    targetImage = img;
                }
            }
            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "ReaderWindow fallback."); }
        }

        double normX, normY, normW, normH;
        if (targetImage != null && !maxOverlap.IsEmpty)
        {
            var transform = targetImage.TransformToVisual(SnippingOverlayCanvas);
            Rect imgBounds = transform.TransformBounds(new Rect(0, 0, targetImage.ActualWidth, targetImage.ActualHeight));
            normX = Math.Clamp((maxOverlap.X - imgBounds.X) / imgBounds.Width, 0.0, 1.0);
            normY = Math.Clamp((maxOverlap.Y - imgBounds.Y) / imgBounds.Height, 0.0, 1.0);
            normW = Math.Clamp(maxOverlap.Width / imgBounds.Width, 0.01, 1.0 - normX);
            normH = Math.Clamp(maxOverlap.Height / imgBounds.Height, 0.01, 1.0 - normY);

            if (targetImage.DataContext is ContinuousPageViewModel cp)
            {
                pageNum = cp.PageNumber;
            }
            else if (tab.IsTwoPageSpreadMode && targetImage.Source == tab.SecondSpreadPageImage)
            {
                pageNum = Math.Min(tab.TotalPages, tab.CurrentPage + 1);
            }
            else
            {
                pageNum = tab.CurrentPage;
            }
        }
        else
        {
            normX = Math.Clamp(snipCanvasRect.X / Math.Max(1.0, SnippingOverlayCanvas.ActualWidth), 0.0, 1.0);
            normY = Math.Clamp(snipCanvasRect.Y / Math.Max(1.0, SnippingOverlayCanvas.ActualHeight), 0.0, 1.0);
            normW = Math.Clamp(snipCanvasRect.Width / Math.Max(1.0, SnippingOverlayCanvas.ActualWidth), 0.01, 1.0 - normX);
            normH = Math.Clamp(snipCanvasRect.Height / Math.Max(1.0, SnippingOverlayCanvas.ActualHeight), 0.01, 1.0 - normY);
            pageNum = tab.CurrentPage;
        }

        if (_viewModel.IsAutoCropMarginsEnabled)
        {
            var crop = tab.GetPageCropBox(pageNum);
            normX = crop.X + normX * crop.Width;
            normY = crop.Y + normY * crop.Height;
            normW = normW * crop.Width;
            normH = normH * crop.Height;
        }

        _lastSnippedPageNumber = pageNum;
        _lastSnippedNormRegion = new PdfNormalizedRect(normX, normY, normW, normH);

        _lastSnippedBitmap = await tab.RenderRegionBitmapAsync(pageNum, _lastSnippedNormRegion);

        // Position popup near snip area, clamped within screen work area
        Point screenPt = SnippingOverlayCanvas.PointToScreen(new Point(snipCanvasRect.Right, snipCanvasRect.Bottom));
        Point screenPtTop = SnippingOverlayCanvas.PointToScreen(new Point(snipCanvasRect.Left, snipCanvasRect.Top));
        var dpi = VisualTreeHelper.GetDpi(this);
        double popupWidth = 660;
        double popupHeight = 360;
        double targetX = (screenPt.X / dpi.DpiScaleX) - 380;
        double workAreaWidth = SystemParameters.WorkArea.Width;
        double workAreaHeight = SystemParameters.WorkArea.Height;
        if (targetX < 20) targetX = 20;
        if (targetX + popupWidth > workAreaWidth - 20) targetX = Math.Max(20, workAreaWidth - popupWidth - 20);

        double targetY = (screenPt.Y / dpi.DpiScaleY) + 10;
        if (targetY + popupHeight > workAreaHeight - 20)
        {
            // Position above the snipped area if bottom would clip screen edge
            targetY = Math.Max(20, (screenPtTop.Y / dpi.DpiScaleY) - popupHeight - 10);
        }

        OcrResultPopup.HorizontalOffset = targetX;
        OcrResultPopup.VerticalOffset = targetY;
        OcrResultPopup.IsOpen = true;

        if (OcrLanguageComboBox.ItemsSource == null)
        {
            OcrLanguageComboBox.ItemsSource = _viewModel.AvailableOcrLanguages;
            var bestLang = WindowsOcrService.Instance.GetBestMatchingLanguage("uk");
            if (bestLang != null)
                OcrLanguageComboBox.SelectedValue = bestLang.LanguageTag;
            else if (_viewModel.AvailableOcrLanguages.Count > 0)
                OcrLanguageComboBox.SelectedIndex = 0;
        }

        await RunOcrAsync();
    }

    private async Task RunOcrAsync()
    {
        var tab = _viewModel.ActiveTab;
        if (tab == null || !tab.IsPdfMode) return;

        OcrLoadingOverlay.Visibility = Visibility.Visible;
        OcrNotificationBadge.Text = string.Empty;
        OcrResultTextBox.Text = string.Empty;

        string? langTag = OcrLanguageComboBox.SelectedValue as string;
        var result = await tab.RecognizeRegionOcrAsync(_lastSnippedPageNumber, _lastSnippedNormRegion, langTag);

        OcrLoadingOverlay.Visibility = Visibility.Collapsed;

        if (result.Success)
        {
            OcrResultTextBox.Text = result.Text;
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_OcrCompleted") as string ?? "Розпізнано!");
        }
        else
        {
            OcrNotificationBadge.Text = "⚠ " + (result.ErrorMessage ?? (TryFindResource("Loc_OcrFailed") as string ?? "Помилка розпізнавання"));
        }
    }

    private async void OcrLanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OcrResultPopup.IsOpen && _lastSnippedBitmap != null)
        {
            await RunOcrAsync();
        }
    }

    private void OcrResultPopup_CloseClick(object sender, RoutedEventArgs e)
    {
        OcrResultPopup.IsOpen = false;
    }

    private void OcrCopyButton_Click(object sender, RoutedEventArgs e)
    {
        string text = OcrResultTextBox.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            Clipboard.SetText(text);
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_ToastCopied") as string ?? "Скопійовано!");
        }
    }

    private async void OcrAddToNotesButton_Click(object sender, RoutedEventArgs e)
    {
        string text = OcrResultTextBox.Text;
        if (!string.IsNullOrWhiteSpace(text) && _viewModel.ActiveTab != null)
        {
            await _viewModel.ActiveTab.AddOcrAnnotationAsync(_lastSnippedPageNumber, text);
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_AnnotationSaved") as string ?? "Збережено в нотатки!");
        }
    }

    private void OcrQuoteButton_Click(object sender, RoutedEventArgs e)
    {
        string text = OcrResultTextBox.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            _viewModel.NewQuoteInput = text.Length > 90 ? text[..90].TrimEnd() + "..." : text;
            _viewModel.NewCommentInput = text;
            OcrResultPopup.IsOpen = false;
        }
    }

    private void OcrCaptureImageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSnippedBitmap != null)
        {
            Clipboard.SetImage(_lastSnippedBitmap);
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_ToastCopied") as string ?? "Зображення в буфері!");
        }
    }

    // ==========================================
    // Obsidian Export Integration Handlers
    // ==========================================

    private async void OcrAiCleanButton_Click(object sender, RoutedEventArgs e)
    {
        string text = OcrResultTextBox.Text;
        if (string.IsNullOrWhiteSpace(text))
            return;

        try
        {
            OcrAiCleanButton.IsEnabled = false;
            OcrNotificationBadge.Text = "⏳ Обробка ШІ (Coder-1.5B)...";
            var ai = BookHub.Core.Ai.LocalAiInferenceService.Shared;
            var res = await ai.CleanOcrTextAsync(text);
            if (res.IsSuccess && !string.IsNullOrWhiteSpace(res.Value))
            {
                OcrResultTextBox.Text = res.Value;
                OcrNotificationBadge.Text = "✨ Виправлено ШІ!";
            }
            else
            {
                OcrNotificationBadge.Text = "⚠️ " + (res.ErrorMessage ?? "Недоступно");
            }
        }
        catch (Exception)
        {
            OcrNotificationBadge.Text = "⚠️ Помилка ШІ";
        }
        finally
        {
            OcrAiCleanButton.IsEnabled = true;
        }
    }

    private void OcrSendToObsidianButton_Click(object sender, RoutedEventArgs e)
    {
        string text = OcrResultTextBox.Text;
        if (string.IsNullOrWhiteSpace(text) || _viewModel.ActiveTab == null)
            return;

        var tab = _viewModel.ActiveTab;
        var book = tab.Book;
        var settings = _viewModel.SettingsService.Current;

        // Prompt for settings if vault path is unset
        if (string.IsNullOrWhiteSpace(settings.ObsidianVaultPath) || !Directory.Exists(settings.ObsidianVaultPath))
        {
            var dialog = new ObsidianExportSettingsDialog(_viewModel.SettingsService)
            {
                Owner = this
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            settings = _viewModel.SettingsService.Current;
        }

        var result = ObsidianExporterService.ExportNote(
            settings.ObsidianVaultPath,
            settings.ObsidianNoteTemplate,
            text,
            book,
            _lastSnippedPageNumber,
            tab.TotalPages,
            settings.ObsidianExportMode);

        if (result.IsSuccess)
        {
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_ExportedToObsidian") as string ?? "Експортовано в Obsidian!");
        }
        else
        {
            MessageBox.Show(result.ErrorMessage ?? "Невідома помилка", "Помилка експорту в Obsidian", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OcrObsidianTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ObsidianExportSettingsDialog(_viewModel.SettingsService)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true)
        {
            OcrNotificationBadge.Text = "✓ " + (TryFindResource("Loc_ObsidianTemplateSaved") as string ?? "Шаблон Obsidian збережено!");
        }
    }

    private static void FindAllVisualChildren<T>(DependencyObject parent, List<T> results) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed)
                results.Add(typed);
            FindAllVisualChildren(child, results);
        }
    }

}