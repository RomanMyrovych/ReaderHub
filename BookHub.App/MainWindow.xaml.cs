using System.Diagnostics;

using System.IO;

using System.Windows;

using System.Windows.Controls;

using System.Windows.Controls.Primitives;

using System.Windows.Input;

using System.Windows.Media;

using BookHub.App.ViewModels;

using BookHub.App.Views;

using BookHub.Core.Data;

using BookHub.Core.Models;

using BookHub.Core.Sanity;

namespace BookHub.App;

public partial class MainWindow : Window

{

    private readonly MainViewModel _viewModel;

    private ReaderWindow? _activeReaderWindow;

    private ReaderViewModel? _activeReaderViewModel;

    private readonly HashSet<long> _booksOpenedInExternalReader = [];

public MainWindow()

    {

        InitializeComponent();

        _viewModel = new MainViewModel();

        DataContext = _viewModel;

RestoreMainWindowAndSplittersState();

        RestoreTableColumnsState();

_viewModel.OpenReaderRequested += OnOpenReaderRequested;
        _viewModel.OpenReaderAtLocationRequested += OnOpenReaderAtLocationRequested;

        _viewModel.OpenSettingsRequested += OnOpenSettingsRequested;

        _viewModel.OpenMetadataEditorRequested += OnOpenMetadataEditorRequested;

        _viewModel.OpenDuplicatesWindowRequested += OnOpenDuplicatesWindowRequested;

        _viewModel.OpenBackupRestoreWindowRequested += OnOpenBackupRestoreWindowRequested;

        _viewModel.OpenHealthCenterWindowRequested += OnOpenHealthCenterWindowRequested;

        _viewModel.OpenAboutWindowRequested += OnOpenAboutWindowRequested;
        _viewModel.OpenHelpWindowRequested += OnOpenHelpWindowRequested;

        _viewModel.OpenWelcomeWizardRequested += OnOpenWelcomeWizardRequested;

Loaded += async (_, _) => await _viewModel.InitializeAsync();

        Activated += OnMainWindowActivated;

        Closing += OnMainWindowClosing;

        KeyDown += OnMainWindowKeyDown;

_viewModel.PropertyChanged += (sender, args) =>

        {

            if (args.PropertyName == nameof(MainViewModel.IsManagementMode))

            {

                UpdateManagementModeLayout(_viewModel.IsManagementMode);

            }

        };

    }

private async void OnMainWindowActivated(object? sender, EventArgs e)

    {

        try

        {

            if (_booksOpenedInExternalReader.Count == 0)

                return;

foreach (long bookId in _booksOpenedInExternalReader.ToList())

            {

                var refreshed = await _viewModel.Database.GetBookByIdAsync(bookId);

                if (refreshed != null)

                {

                    _viewModel.UpdateBookProgressFromReader(refreshed);

                }

            }

        }

        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainWindow fallback."); }

    }

private static string? ResolveStandaloneReaderExecutablePath()

    {

        string baseDir = AppDomain.CurrentDomain.BaseDirectory;

        string[] directCandidates =

        [

            Path.Combine(baseDir, "AllReaderBook.exe"),

            Path.Combine(baseDir, "BookHub.Reader.exe")

        ];

        foreach (string candidate in directCandidates)

        {

            if (File.Exists(candidate))

                return candidate;

        }

string root = LibraryDatabase.ResolveProjectRoot();

        string[] devCandidates =

        [

            Path.Combine(root, "AllReaderBook", "bin", "Release", "net9.0-windows", "win-x64", "AllReaderBook.exe"),

            Path.Combine(root, "AllReaderBook", "bin", "Release", "net9.0-windows", "AllReaderBook.exe"),

            Path.Combine(root, "AllReaderBook", "bin", "Debug", "net9.0-windows", "AllReaderBook.exe"),

            Path.Combine(root, "BookHub.Reader", "bin", "Release", "net9.0-windows", "win-x64", "AllReaderBook.exe"),

            Path.Combine(root, "BookHub.Reader", "bin", "Release", "net9.0-windows", "AllReaderBook.exe"),

            Path.Combine(root, "BookHub.Reader", "bin", "Debug", "net9.0-windows", "AllReaderBook.exe")

        ];

return devCandidates.FirstOrDefault(File.Exists);

    }

private void RestoreMainWindowAndSplittersState()

    {

        var workArea = SystemParameters.WorkArea;

// Constrain maximized window to SystemParameters.WorkArea so Windows taskbar is never overlapped

        MaxHeight = workArea.Height + 14;

        MaxWidth = workArea.Width + 14;

var s = _viewModel.SettingsService.Current;

LeftSidebarColumn.Width = new GridLength(Math.Clamp(s.LeftSidebarWidth, 210, 460));

        RightInspectorColumn.Width = new GridLength(Math.Clamp(s.RightInspectorWidth, 240, 520));

if (s.IsFirstLaunch)

        {

            s.IsFirstLaunch = false;

            Width = workArea.Width * 0.92;

            Height = workArea.Height * 0.92;

            Left = workArea.Left + (workArea.Width - Width) / 2;

            Top = workArea.Top + (workArea.Height - Height) / 2;

            WindowState = WindowState.Maximized;

            _viewModel.SettingsService.Save();

            return;

        }

if (s.MainWindowWidth >= 800 && s.MainWindowHeight >= 550)

        {

            Width = Math.Min(s.MainWindowWidth, workArea.Width);

            Height = Math.Min(s.MainWindowHeight, workArea.Height);

        }

// Off-screen protection (handles disconnected monitors or resolution changes)

        bool hasValidPosition = !double.IsNaN(s.MainWindowLeft) &&

                                !double.IsNaN(s.MainWindowTop) &&

                                s.MainWindowLeft >= SystemParameters.VirtualScreenLeft - 50 &&

                                s.MainWindowTop >= SystemParameters.VirtualScreenTop - 50 &&

                                s.MainWindowLeft + 200 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&

                                s.MainWindowTop + 200 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;

if (hasValidPosition)

        {

            Left = Math.Clamp(s.MainWindowLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));

            Top = Math.Clamp(s.MainWindowTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));

        }

        else

        {

            Left = workArea.Left + (workArea.Width - Width) / 2;

            Top = workArea.Top + (workArea.Height - Height) / 2;

        }

WindowState = s.MainWindowState == "Maximized" ? WindowState.Maximized : WindowState.Normal;

    }

    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try

        {

            var s = _viewModel.SettingsService.Current;

        s.MainWindowState = WindowState == WindowState.Maximized ? "Maximized" : "Normal";

        if (WindowState == WindowState.Normal)

        {

            s.MainWindowWidth = Width;

            s.MainWindowHeight = Height;

            s.MainWindowLeft = Left;

            s.MainWindowTop = Top;

        }

if (!_viewModel.IsManagementMode)

        {

            s.LeftSidebarWidth = LeftSidebarColumn.ActualWidth > 180 ? LeftSidebarColumn.ActualWidth : 280;

            s.RightInspectorWidth = RightInspectorColumn.ActualWidth > 200 ? RightInspectorColumn.ActualWidth : 330;

        }

        else

        {

            s.LeftSidebarWidth = _savedLeftSidebarWidth > 180 ? _savedLeftSidebarWidth : 280;

            s.RightInspectorWidth = _savedRightInspectorWidth > 200 ? _savedRightInspectorWidth : 330;

        }

_viewModel.SettingsService.Save();

            System.Threading.ThreadPool.QueueUserWorkItem(_ =>

            {

                try { _viewModel.Dispose(); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainWindow fallback."); }

            });

        }

        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainWindow fallback."); }

        finally

        {

            App.ReleaseSingleInstanceMutex();

            Environment.Exit(0);

        }

    }

private void OnOpenReaderRequested(BookRecord book) =>
        OnOpenReaderAtLocationRequested(book, book.CurrentPage > 1 ? book.CurrentPage : null, null);

    private async void OnOpenReaderAtLocationRequested(BookRecord book, int? targetPage, string? highlightTerms)
    {
        // 0. Express inspection via Sanity Gatekeeper (<15 ms)
        var validation = SanityGatekeeper.Validate(book.FilePath);
        if (!validation.IsValid)
        {
            var corruptedDialog = new CorruptedBookDialogWindow(book, validation)
            {
                Owner = this
            };

            if (corruptedDialog.ShowDialog() == true)
            {
                if (corruptedDialog.ResultAction == CorruptedDialogAction.MarkAsCorrupted)
                {
                    book.IsCorrupted = true;
                    await _viewModel.Database.UpdateBookCorruptedStateAsync(book.Id, true);
                    return;
                }
                else if (corruptedDialog.ResultAction == CorruptedDialogAction.Rescued &&
                         !string.IsNullOrWhiteSpace(corruptedDialog.RescuedFilePath) &&
                         File.Exists(corruptedDialog.RescuedFilePath))
                {
                    var newFi = new FileInfo(corruptedDialog.RescuedFilePath);
                    book.FilePath = corruptedDialog.RescuedFilePath;
                    book.Extension = newFi.Extension.ToLowerInvariant();
                    book.FileSize = newFi.Length;
                    book.IsCorrupted = false;

                    await _viewModel.Database.UpdateBookRescuedAsync(book.Id, book.FilePath, book.Extension, book.FileSize);
                    // Продовжуємо відкриття оновленого та врятованого файлу в рідері
                }
                else
                {
                    return;
                }
            }
            else
            {
                return;
            }
        }

        int effectivePage = targetPage ?? (book.CurrentPage > 1 ? book.CurrentPage : 1);

        string? standaloneReaderExe = ResolveStandaloneReaderExecutablePath();
        if (!string.IsNullOrWhiteSpace(standaloneReaderExe) && File.Exists(standaloneReaderExe))
        {
            try
            {
                _booksOpenedInExternalReader.Add(book.Id);
                var psi = new ProcessStartInfo
                {
                    FileName = standaloneReaderExe,
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(standaloneReaderExe) ?? AppDomain.CurrentDomain.BaseDirectory
                };

                if (book.Id > 0)
                {
                    psi.ArgumentList.Add("--book-id");
                    psi.ArgumentList.Add(book.Id.ToString());
                }

                // Передаємо --page ЛИШЕ при явному переході на конкретну сторінку (глобальний пошук, закладка).
                // При звичайному відкритті книги AllReaderBook сам бере найсвіжішу збережену сторінку
                // (bookhub.db + allreaderbook_settings.json), щоб ніколи не скидати прогрес на стор. 1.
                if (targetPage is > 0)
                {
                    psi.ArgumentList.Add("--page");
                    psi.ArgumentList.Add(targetPage.Value.ToString());
                }

                if (!string.IsNullOrWhiteSpace(highlightTerms))
                {
                    psi.ArgumentList.Add("--highlight");
                    psi.ArgumentList.Add(highlightTerms);
                }

                psi.ArgumentList.Add(book.FilePath);

                var proc = Process.Start(psi);
                if (proc != null)
                {
                    proc.EnableRaisingEvents = true;
                    proc.Exited += async (_, _) =>
                    {
                        try
                        {
                            var updated = await _viewModel.Database.GetBookByIdAsync(book.Id);
                            if (updated != null)
                            {
                                Dispatcher.InvokeAsync(() => _viewModel.UpdateBookProgressFromReader(updated));
                            }
                        }
                        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainWindow fallback."); }
                    };
                    return;
                }
            }
            catch (Exception logEx)
            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "MainWindow.xaml.cs catch fallback.");
                // Fallback to embedded reader window if standalone launch fails
            }
        }

        if (_activeReaderWindow != null && _activeReaderWindow.IsLoaded && _activeReaderViewModel != null)
        {
            await _activeReaderViewModel.OpenBookInNewTabAsync(book);
            if (_activeReaderViewModel.ActiveTab != null)
            {
                if (!string.IsNullOrWhiteSpace(highlightTerms))
                {
                    _activeReaderViewModel.ActiveTab.ActiveHighlightQuery = highlightTerms;
                    _activeReaderViewModel.ActiveTab.RebuildFormattedDocuments();
                }
                if (effectivePage > 0)
                {
                    await _activeReaderViewModel.ActiveTab.GoToPageAsync(effectivePage);
                }
            }
            _activeReaderWindow.Activate();
            return;
        }

        if (effectivePage > 0)
        {
            book.CurrentPage = effectivePage;
        }

        _activeReaderViewModel = new ReaderViewModel(book, _viewModel.Database, _viewModel.SettingsService);
        if (_activeReaderViewModel.ActiveTab != null && !string.IsNullOrWhiteSpace(highlightTerms))
        {
            _activeReaderViewModel.ActiveTab.ActiveHighlightQuery = highlightTerms;
        }

        _activeReaderWindow = new ReaderWindow(_activeReaderViewModel, _viewModel.SettingsService, () =>
        {
            var readBook = _activeReaderViewModel?.ActiveTab?.Book ?? book;
            _activeReaderWindow = null;
            _activeReaderViewModel = null;
            _viewModel.UpdateBookProgressFromReader(readBook);
            return Task.CompletedTask;
        })
        {
            Owner = this
        };

        _activeReaderWindow.Show();
    }

private async void OnOpenSettingsRequested()

    {

        var settingsVm = new SettingsViewModel(

            _viewModel.Database,

            _viewModel.Scanner,

            _viewModel.SettingsService,

            async () => await _viewModel.RunFullScanAsync());

        var settingsWin = new SettingsWindow(
            settingsVm,
            initialTabIndex: 0,
            onOpenConverter: () => _viewModel.OpenBookConverterCommand.Execute(null),
            onOpenDuplicates: () => _viewModel.OpenDuplicatesDialogCommand.Execute(null),
            onOpenDiagnostics: () => _viewModel.OpenLibraryHealthCenterCommand.Execute(null))
        {
            Owner = this
        };

        settingsWin.ShowDialog();
        await _viewModel.ReloadHierarchyAsync();
        await _viewModel.ReloadLibraryFromDatabaseAsync();

    }

private void OnOpenAboutWindowRequested()

    {

        var aboutWin = new AboutWindow

        {

            Owner = this

        };

        aboutWin.ShowDialog();
    }

    private void OnOpenHelpWindowRequested()
    {
        var helpWin = new HelpWindow
        {
            Owner = this
        };
        helpWin.ShowDialog();

    }

private async void OnOpenWelcomeWizardRequested()

    {

        var wizardVm = new WelcomeWizardViewModel(_viewModel.Database, _viewModel.SettingsService);

        var wizardWin = new WelcomeWizardWindow(wizardVm)

        {

            Owner = this

        };

        if (wizardWin.ShowDialog() == true)

        {

            _viewModel.ReloadSettingsFromWizard();
            await _viewModel.ReloadHierarchyAsync();
            await _viewModel.ReloadLibraryFromDatabaseAsync();

            await _viewModel.Scanner.RefreshWatchersAsync();

            await _viewModel.RunFullScanAsync();

        }

    }

private async void OnOpenMetadataEditorRequested(List<BookRecord> books)

    {

        if (books.Count == 0) return;

        var vm = new MetadataEditorViewModel(_viewModel.Database, books);

        var win = new MetadataEditorWindow(vm)

        {

            Owner = this

        };

        if (win.ShowDialog() == true)

        {

            await _viewModel.ReloadLibraryFromDatabaseAsync();

        }

    }

private void OnOpenHealthCenterWindowRequested()

    {

        var win = new Views.LibraryHealthCenterWindow(_viewModel.Database)

        {

            Owner = this

        };

        win.ShowDialog();

        _ = _viewModel.ReloadLibraryFromDatabaseAsync();

    }

private void OnOpenDuplicatesWindowRequested()

    {

        var win = new DuplicatesWindow(_viewModel.Database, async () =>

        {

            await _viewModel.ReloadLibraryFromDatabaseAsync();

        })

        {

            Owner = this

        };

        win.ShowDialog();

    }

private async void OnOpenBackupRestoreWindowRequested()
    {
        var settingsVm = new SettingsViewModel(
            _viewModel.Database,
            _viewModel.Scanner,
            _viewModel.SettingsService,
            async () =>
            {
                await _viewModel.ReloadHierarchyAsync();
                await _viewModel.ReloadLibraryFromDatabaseAsync();
            });

        var settingsWin = new SettingsWindow(settingsVm, initialTabIndex: 1)
        {
            Owner = this
        };
        settingsWin.ShowDialog();
        await _viewModel.ReloadHierarchyAsync();
        await _viewModel.ReloadLibraryFromDatabaseAsync();
    }

private void BatchEditButton_Click(object sender, RoutedEventArgs e)

    {

        var selected = new List<BookRecord>();

        if (_viewModel.IsTableViewMode)

        {

            foreach (var item in BooksDataGrid.SelectedItems)

            {

                if (item is BookRecord b) selected.Add(b);

            }

        }

        else

        {

            foreach (var item in BooksListBox.SelectedItems)

            {

                if (item is BookRecord b) selected.Add(b);

            }

        }

if (selected.Count == 0 && _viewModel.SelectedBook != null)

        {

            selected.Add(_viewModel.SelectedBook);

        }

if (selected.Count == 0)

        {

            MessageBox.Show("Виділіть одну або кілька книг (за допомогою Ctrl або Shift) для редагування метаданих.",

                "Редактор метаданих", MessageBoxButton.OK, MessageBoxImage.Information);

            return;

        }

_viewModel.RequestBatchMetadataEditor(selected);

    }

private void SmartCollectionsListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (sender is ListBox listBox)

        {

            DeselectIfAlreadySelected(listBox, e, () => _viewModel.SelectedSmartCollection = null);

        }

    }

private void ShelvesListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)

    {

        if (sender is ListBox listBox)

        {

            DeselectIfAlreadySelected(listBox, e, () => _viewModel.SelectedShelf = null);

        }

    }

private static void DeselectIfAlreadySelected(ListBox listBox, MouseButtonEventArgs e, Action clearSelection)

    {

        if (e.OriginalSource is not DependencyObject source ||

            ItemsControl.ContainerFromElement(listBox, source) is not ListBoxItem container ||

            !ReferenceEquals(container.Content, listBox.SelectedItem))

        {

            return;

        }

e.Handled = true;

        clearSelection();

    }

private async void AssignShelfCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)

    {

        if (sender is ComboBox combo && combo.SelectedItem is VirtualShelfRecord shelf && _viewModel.SelectedBook != null)

        {

            var book = _viewModel.SelectedBook;

            combo.SelectionChanged -= AssignShelfCombo_SelectionChanged;

            try

            {

                await _viewModel.AddSelectedBookToShelfCommand.ExecuteAsync(shelf);

                combo.SelectedItem = null;

            }

            finally

            {

                combo.SelectionChanged += AssignShelfCombo_SelectionChanged;

            }

            _viewModel.SelectedBook = book;

        }

    }

private void BooksControl_SelectionChanged(object sender, SelectionChangedEventArgs e)

    {

        var selected = new List<BookRecord>();

        if (_viewModel.IsTableViewMode)

        {

            foreach (var item in BooksDataGrid.SelectedItems)

            {

                if (item is BookRecord b) selected.Add(b);

            }

        }

        else

        {

            foreach (var item in BooksListBox.SelectedItems)

            {

                if (item is BookRecord b) selected.Add(b);

            }

        }

_viewModel.UpdateMultiSelectedBooks(selected);

    }

private void BooksListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)

    {

        if (_viewModel.SelectedBook != null)

        {

            OnOpenReaderRequested(_viewModel.SelectedBook);

        }

    }

private void BooksDataGrid_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)

    {

        if (e.OriginalSource is not DependencyObject dep)

            return;

var header = FindVisualParent<DataGridColumnHeader>(dep);

        var presenter = FindVisualParent<DataGridColumnHeadersPresenter>(dep);

if (header != null || presenter != null)

        {

            ShowColumnVisibilityContextMenu();

            e.Handled = true;

        }

    }

private void ShowColumnVisibilityContextMenu()

    {

        var menu = new ContextMenu

        {

            Background = (Brush)FindResource("BgSecondaryBrush"),

            Foreground = (Brush)FindResource("TextPrimaryBrush"),

            BorderBrush = (Brush)FindResource("BorderSubtleBrush"),

            BorderThickness = new Thickness(1),

            Padding = new Thickness(4)

        };

var titleItem = new MenuItem

        {

            Header = "Відображення колонок",

            IsEnabled = false,

            FontWeight = FontWeights.Bold,

            Foreground = (Brush)FindResource("AccentBrush")

        };

        menu.Items.Add(titleItem);

        menu.Items.Add(new Separator());

foreach (var col in BooksDataGrid.Columns)

        {

            string headerText = col.Header?.ToString() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(headerText))

                continue;

var item = new MenuItem

            {

                Header = headerText,

                IsCheckable = true,

                IsChecked = col.Visibility == Visibility.Visible,

                StaysOpenOnClick = true

            };

var targetCol = col;

            item.Click += (s, ev) =>

            {

                int visibleCount = BooksDataGrid.Columns.Count(c => c.Visibility == Visibility.Visible);

                if (targetCol.Visibility == Visibility.Visible && visibleCount <= 1)

                {

                    item.IsChecked = true;

                    return;

                }

targetCol.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;

                SaveColumnVisibilitySettings();

            };

menu.Items.Add(item);

        }

menu.Items.Add(new Separator());

var showAllItem = new MenuItem

        {

            Header = "Показати всі колонки"

        };

        showAllItem.Click += (_, _) =>

        {

            foreach (var c in BooksDataGrid.Columns)

            {

                c.Visibility = Visibility.Visible;

            }

            SaveColumnVisibilitySettings();

        };

        menu.Items.Add(showAllItem);

menu.PlacementTarget = BooksDataGrid;

        menu.Placement = PlacementMode.MousePoint;

        menu.IsOpen = true;

    }

private void RestoreTableColumnsState()

    {

        var s = _viewModel.SettingsService.Current;

        if (s.HiddenTableColumns != null && s.HiddenTableColumns.Count > 0)

        {

            var hiddenSet = new HashSet<string>(s.HiddenTableColumns, StringComparer.OrdinalIgnoreCase);

            foreach (var col in BooksDataGrid.Columns)

            {

                string header = col.Header?.ToString() ?? string.Empty;

                if (!string.IsNullOrEmpty(header) && hiddenSet.Contains(header))

                {

                    col.Visibility = Visibility.Collapsed;

                }

                else

                {

                    col.Visibility = Visibility.Visible;

                }

            }

        }

    }

private void SaveColumnVisibilitySettings()

    {

        var s = _viewModel.SettingsService.Current;

        s.HiddenTableColumns = BooksDataGrid.Columns

            .Where(c => c.Visibility != Visibility.Visible)

            .Select(c => c.Header?.ToString() ?? string.Empty)

            .Where(h => !string.IsNullOrEmpty(h))

            .ToList();

        _viewModel.SettingsService.Save();

    }

private double _savedLeftSidebarWidth = 280;

    private double _savedRightInspectorWidth = 330;

private void UpdateManagementModeLayout(bool isManagement)

    {

        if (isManagement)

        {

            if (LeftSidebarColumn.ActualWidth > 80)

                _savedLeftSidebarWidth = LeftSidebarColumn.ActualWidth;

            else if (_viewModel.SettingsService.Current.LeftSidebarWidth > 80)

                _savedLeftSidebarWidth = _viewModel.SettingsService.Current.LeftSidebarWidth;

if (RightInspectorColumn.ActualWidth > 80)

                _savedRightInspectorWidth = RightInspectorColumn.ActualWidth;

            else if (_viewModel.SettingsService.Current.RightInspectorWidth > 80)

                _savedRightInspectorWidth = _viewModel.SettingsService.Current.RightInspectorWidth;

LeftSidebarColumn.MinWidth = 0;

            LeftSidebarColumn.Width = new GridLength(0);

            LeftSidebarBorder.Visibility = Visibility.Collapsed;

            LeftSidebarSplitter.Visibility = Visibility.Collapsed;

            if (LeftSidebarSplitterCol != null) LeftSidebarSplitterCol.Width = new GridLength(0);

RightInspectorColumn.MinWidth = 0;

            RightInspectorColumn.Width = new GridLength(0);

            RightInspectorBorder.Visibility = Visibility.Collapsed;

            RightInspectorSplitter.Visibility = Visibility.Collapsed;

            if (RightInspectorSplitterCol != null) RightInspectorSplitterCol.Width = new GridLength(0);

        }

        else

        {

            var s = _viewModel.SettingsService.Current;

            double leftW = _savedLeftSidebarWidth > 180 ? _savedLeftSidebarWidth : (s.LeftSidebarWidth > 180 ? s.LeftSidebarWidth : 280);

            double rightW = _savedRightInspectorWidth > 200 ? _savedRightInspectorWidth : (s.RightInspectorWidth > 200 ? s.RightInspectorWidth : 330);

LeftSidebarColumn.MinWidth = 210;

            LeftSidebarColumn.Width = new GridLength(Math.Clamp(leftW, 210, 460));

            LeftSidebarBorder.Visibility = Visibility.Visible;

            LeftSidebarSplitter.Visibility = Visibility.Visible;

            if (LeftSidebarSplitterCol != null) LeftSidebarSplitterCol.Width = new GridLength(5);

RightInspectorColumn.MinWidth = 240;

            RightInspectorColumn.Width = new GridLength(Math.Clamp(rightW, 240, 520));

            RightInspectorBorder.Visibility = Visibility.Visible;

            RightInspectorSplitter.Visibility = Visibility.Visible;

            if (RightInspectorSplitterCol != null) RightInspectorSplitterCol.Width = new GridLength(5);

        }

    }

private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SearchQuery = string.Empty;
        SearchBox.Focus();
    }

private void OnMainWindowKeyDown(object sender, KeyEventArgs e)

    {

        if (e.Key == Key.F1)
        {
            OnOpenHelpWindowRequested();
            e.Handled = true;
            return;
        }
        if ((e.Key == Key.D0 || e.Key == Key.NumPad0) && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _viewModel.ResetWorkspaceZoom();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _viewModel.IsManagementMode)

        {

            _viewModel.IsManagementMode = false;

            e.Handled = true;

        }

    }

private void BooksWorkspace_PreviewMouseWheel(object sender, MouseWheelEventArgs e)

    {

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))

        {

            e.Handled = true;

            if (e.Delta > 0)

            {

                _viewModel.AdjustWorkspaceZoom(+0.1);

            }

            else if (e.Delta < 0)

            {

                _viewModel.AdjustWorkspaceZoom(-0.1);

            }

        }

    }

private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject

    {

        while (child != null)

        {

            if (child is T parent)

                return parent;

            child = VisualTreeHelper.GetParent(child);

        }

        return null;

    }

}