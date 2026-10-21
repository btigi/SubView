using ii.AirplaneDwarf;
using ii.AirplaneDwarf.Model;
using MahApps.Metro.Controls;
using NAudio.Wave;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SubView
{
    public class FadeOutSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _fadeOutSamples;
        private readonly long _totalSamples;
        private long _position;

        public FadeOutSampleProvider(ISampleProvider source, long totalSamples, int fadeOutDurationMs = 50)
        {
            _source = source;
            _totalSamples = totalSamples;
            _fadeOutSamples = (int)(source.WaveFormat.SampleRate * source.WaveFormat.Channels * fadeOutDurationMs / 1000.0);
            _position = 0;
        }

        public WaveFormat WaveFormat => _source.WaveFormat;

        public void Reset() => _position = 0;

        public int Read(float[] buffer, int offset, int count)
        {
            int samplesRead = _source.Read(buffer, offset, count);
            long fadeStartPosition = _totalSamples - _fadeOutSamples;

            for (int i = 0; i < samplesRead; i++)
            {
                long samplePosition = _position + i;
                if (samplePosition >= fadeStartPosition)
                {
                    float fadeProgress = (float)(samplePosition - fadeStartPosition) / _fadeOutSamples;
                    float volume = Math.Max(0, 1.0f - fadeProgress);
                    buffer[offset + i] *= volume;
                }
            }

            _position += samplesRead;
            return samplesRead;
        }
    }

    public class PaletteSource
    {
        public string DisplayName { get; set; } = string.Empty;
        public byte[]? Data { get; set; }
        public string? FilePath { get; set; }
    }

    public partial class MainWindow : Window
    {
        private readonly Dictionary<TreeViewItem, DkxEntry> _filePathMap = new();
        private List<DkxEntry> _entries = new();
        private string? _currentDkxPath;
        private string? _currentDkdPath;
        private string? _lastOpenFolder;
        private string? _lastSaveFolder;

        private HashSet<string> _checkedExtensions = new(StringComparer.OrdinalIgnoreCase);
        private DispatcherTimer? _filterDebounceTimer;

        private byte[]? _currentFileData;
        private DkxEntry? _currentFileEntry;
        private bool _isHexView = AppSettings.Instance.DefaultView == DefaultViewOption.Hex;

        private List<Image<Rgba32>>? _currentFrames;
        private int _currentFrameIndex;
        private bool _isMultiPlanePic;

        private readonly List<PaletteSource> _paletteSources = new();
        private Rgba32[]? _currentPalette;
        private bool _isPaletteChangeInProgress;

        private DispatcherTimer? _audioPositionTimer;
        private bool _isDraggingAudioSlider;
        private WaveOutEvent? _waveOut;
        private WaveStream? _waveStream;
        private FadeOutSampleProvider? _fadeOutProvider;
        private TimeSpan _audioTotalDuration = TimeSpan.Zero;

        public MainWindow(string? filePath = null)
        {
            InitializeComponent();

            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            ThemeManager.InitializeWindow(this);

            ApplyFontSettings();
            OptionsWindow.FontSettingsChanged += ApplyFontSettings;

            if (!string.IsNullOrEmpty(filePath))
            {
                var startupFile = filePath;
                Loaded += (_, _) => OpenStartupFile(startupFile);
            }
        }

        private void OpenStartupFile(string filePath)
        {
            if (!File.Exists(filePath))
            {
                MessageBox.Show($"File not found:\n{filePath}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                LoadArchive(filePath);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error opening archive:\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ApplyFontSettings()
        {
            var settings = AppSettings.Instance;
            ContentTextBox.FontFamily = new FontFamily(settings.FontFamily);
            ContentTextBox.FontSize = settings.FontSize;
        }

        private void OpenMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Submarine Titans Archives (*.dkx;*.dkd)|*.dkx;*.dkd|DKX Index (*.dkx)|*.dkx|DKD Data (*.dkd)|*.dkd|All Files (*.*)|*.*",
                Title = "Open Archive"
            };

            if (!string.IsNullOrEmpty(_lastOpenFolder) && Directory.Exists(_lastOpenFolder))
            {
                dialog.InitialDirectory = _lastOpenFolder;
            }

            if (dialog.ShowDialog() == true)
            {
                var folder = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrEmpty(folder))
                {
                    _lastOpenFolder = folder;
                }

                try
                {
                    LoadArchive(dialog.FileName);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error opening archive:\n{ex.Message}",
                        "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ExitMenuItem_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();

        private void AboutMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var aboutWindow = new AboutWindow { Owner = this };
            aboutWindow.ShowDialog();
        }

        private void OptionsMenuItem_Click(object sender, RoutedEventArgs e)
        {
            var optionsWindow = new OptionsWindow { Owner = this };
            optionsWindow.ShowDialog();
        }

        private static (string dkxPath, string dkdPath) ResolveArchivePair(string filePath)
        {
            var extension = Path.GetExtension(filePath).ToLowerInvariant();
            string dkxPath;
            string dkdPath;

            if (extension == ".dkx")
            {
                dkxPath = filePath;
                dkdPath = Path.ChangeExtension(filePath, ".dkd");
            }
            else if (extension == ".dkd")
            {
                dkdPath = filePath;
                dkxPath = Path.ChangeExtension(filePath, ".dkx");
            }
            else
            {
                throw new InvalidOperationException("Please open a .dkx or .dkd file.");
            }

            if (!File.Exists(dkxPath))
            {
                throw new FileNotFoundException($"Matching DKX file not found:\n{dkxPath}");
            }

            if (!File.Exists(dkdPath))
            {
                throw new FileNotFoundException($"Matching DKD file not found:\n{dkdPath}");
            }

            return (dkxPath, dkdPath);
        }

        private async void LoadArchive(string filePath)
        {
            var (dkxPath, dkdPath) = ResolveArchivePair(filePath);

            _currentDkxPath = dkxPath;
            _currentDkdPath = dkdPath;
            _entries = new List<DkxEntry>();
            _filePathMap.Clear();
            ClearPreview();

            ContentTextBox.Text = string.Empty;
            FileInfoTextBlock.Text = $"Loading: {Path.GetFileName(dkxPath)}...";
            Title = $"{Path.GetFileNameWithoutExtension(dkxPath)} - SubView";

            ExtractAllMenuItem.IsEnabled = false;
            FilterDropdownButton.IsEnabled = false;

            try
            {
                List<DkxEntry>? entries = null;

                await Task.Run(() =>
                {
                    var processor = new DkxProcessor();
                    entries = processor.Read(dkxPath, dkdPath);
                });

                _entries = entries ?? new List<DkxEntry>();

                if (_entries.Count == 0)
                {
                    MessageBox.Show("No files found in archive.",
                        "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                    FileInfoTextBlock.Text = $"File: {Path.GetFileName(dkxPath)}";
                    return;
                }

                FileInfoTextBlock.Text = $"File: {Path.GetFileName(dkxPath)} ({_entries.Count} entries)";
                PopulatePaletteDropdown();
                BuildFileTypeFilter();
                ExtractAllMenuItem.IsEnabled = true;
                BuildTreeView();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error loading archive:\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                FileInfoTextBlock.Text = "Error loading file";
            }
        }

        private static string GetApplicationPaletteDirectory()
        {
            return Path.Combine(AppContext.BaseDirectory, "palette");
        }

        private void PopulatePaletteDropdown()
        {
            _isPaletteChangeInProgress = true;
            PaletteComboBox.Items.Clear();
            _paletteSources.Clear();

            void AddPalette(string displayName, string? path, byte[]? data)
            {
                if (_paletteSources.Any(p =>
                        (!string.IsNullOrEmpty(path) && string.Equals(p.FilePath, path, StringComparison.OrdinalIgnoreCase)) ||
                        (data != null && p.Data == data)))
                {
                    return;
                }

                var source = new PaletteSource
                {
                    DisplayName = displayName,
                    FilePath = path,
                    Data = data
                };
                _paletteSources.Add(source);
                PaletteComboBox.Items.Add(source.DisplayName);
            }

            var paletteDir = GetApplicationPaletteDirectory();
            if (Directory.Exists(paletteDir))
            {
                foreach (var bmp in Directory.EnumerateFiles(paletteDir, "*.bmp")
                             .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    AddPalette(Path.GetFileName(bmp), bmp, null);
                }
            }

            foreach (var entry in _entries.Where(e => e.Type == DkxType.Bmp && e.Data is { Length: > 0 })
                         .OrderBy(e => e.Filename, StringComparer.OrdinalIgnoreCase))
            {
                AddPalette($"{entry.Filename}.bmp (archive)", null, entry.Data);
            }

            if (PaletteComboBox.Items.Count > 0)
            {
                PaletteComboBox.SelectedIndex = 0;
                TryLoadSelectedPalette();
            }
            else
            {
                _currentPalette = null;
            }

            _isPaletteChangeInProgress = false;
        }

        private bool TryLoadSelectedPalette()
        {
            if (PaletteComboBox.SelectedIndex < 0 || PaletteComboBox.SelectedIndex >= _paletteSources.Count)
            {
                _currentPalette = null;
                return false;
            }

            try
            {
                var source = _paletteSources[PaletteComboBox.SelectedIndex];
                if (source.Data != null)
                {
                    _currentPalette = PicProcessor.LoadPaletteFromBmp(source.Data);
                }
                else if (!string.IsNullOrEmpty(source.FilePath) && File.Exists(source.FilePath))
                {
                    _currentPalette = PicProcessor.LoadPaletteFromBmp(source.FilePath);
                }
                else
                {
                    _currentPalette = null;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load palette: {ex.Message}");
                _currentPalette = null;
                return false;
            }
        }

        private void PaletteComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isPaletteChangeInProgress)
                return;

            TryLoadSelectedPalette();

            if (_currentFileEntry != null && _currentFileData != null && !_isHexView)
            {
                var ext = _currentFileEntry.Extension.ToLowerInvariant();
                if (ext is "pic" or "spr")
                {
                    DisplayFileContentInternal(_currentFileEntry, _currentFileData);
                }
            }
        }

        private void BuildFileTypeFilter()
        {
            FilterCheckboxPanel.Children.Clear();
            _checkedExtensions.Clear();

            var extensions = _entries
                .Select(e => "." + e.Extension.ToUpperInvariant())
                .Distinct()
                .OrderBy(ext => ext, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var allCheckBox = new CheckBox
            {
                Content = "[All]",
                IsChecked = true,
                Margin = new Thickness(2),
                Tag = "ALL",
                FontWeight = FontWeights.Bold
            };
            allCheckBox.SetResourceReference(CheckBox.ForegroundProperty, "MahApps.Brushes.ThemeForeground");
            allCheckBox.SetResourceReference(CheckBoxHelper.CheckGlyphForegroundCheckedProperty, "MahApps.Brushes.ThemeForeground");
            allCheckBox.Checked += AllFilterCheckBox_Checked;
            allCheckBox.Unchecked += AllFilterCheckBox_Unchecked;
            FilterCheckboxPanel.Children.Add(allCheckBox);
            FilterCheckboxPanel.Children.Add(new Separator { Margin = new Thickness(0, 2, 0, 2) });

            foreach (var ext in extensions)
            {
                _checkedExtensions.Add(ext);
                var checkBox = new CheckBox
                {
                    Content = ext,
                    IsChecked = true,
                    Margin = new Thickness(2),
                    Tag = ext
                };
                checkBox.SetResourceReference(CheckBox.ForegroundProperty, "MahApps.Brushes.ThemeForeground");
                checkBox.SetResourceReference(CheckBoxHelper.CheckGlyphForegroundCheckedProperty, "MahApps.Brushes.ThemeForeground");
                checkBox.Checked += FilterCheckBox_Changed;
                checkBox.Unchecked += FilterCheckBox_Changed;
                FilterCheckboxPanel.Children.Add(checkBox);
            }

            FilterDropdownButton.IsEnabled = extensions.Count > 0;
        }

        private void AllFilterCheckBox_Checked(object sender, RoutedEventArgs e) => SetAllFilterCheckboxes(true);
        private void AllFilterCheckBox_Unchecked(object sender, RoutedEventArgs e) => SetAllFilterCheckboxes(false);

        private void SetAllFilterCheckboxes(bool isChecked)
        {
            foreach (var child in FilterCheckboxPanel.Children)
            {
                if (child is CheckBox checkBox && checkBox.Tag is string tag && tag != "ALL")
                {
                    checkBox.Checked -= FilterCheckBox_Changed;
                    checkBox.Unchecked -= FilterCheckBox_Changed;
                    checkBox.IsChecked = isChecked;
                    if (isChecked) _checkedExtensions.Add(tag);
                    else _checkedExtensions.Remove(tag);
                    checkBox.Checked += FilterCheckBox_Changed;
                    checkBox.Unchecked += FilterCheckBox_Changed;
                }
            }

            DebounceFilterChange();
        }

        private void FilterCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox checkBox && checkBox.Tag is string ext)
            {
                if (checkBox.IsChecked == true) _checkedExtensions.Add(ext);
                else _checkedExtensions.Remove(ext);
                UpdateAllCheckboxState();
                DebounceFilterChange();
            }
        }

        private void DebounceFilterChange()
        {
            if (_filterDebounceTimer != null)
            {
                _filterDebounceTimer.Stop();
                _filterDebounceTimer.Tick -= FilterDebounceTimer_Tick;
            }

            _filterDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _filterDebounceTimer.Tick += FilterDebounceTimer_Tick;
            _filterDebounceTimer.Start();
        }

        private void FilterDebounceTimer_Tick(object? sender, EventArgs e)
        {
            if (_filterDebounceTimer != null)
            {
                _filterDebounceTimer.Stop();
                _filterDebounceTimer.Tick -= FilterDebounceTimer_Tick;
                _filterDebounceTimer = null;
            }
            BuildTreeView();
        }

        private void UpdateAllCheckboxState()
        {
            CheckBox? allBox = null;
            int total = 0, checkedCount = 0;
            foreach (var child in FilterCheckboxPanel.Children)
            {
                if (child is CheckBox checkBox && checkBox.Tag is string tag)
                {
                    if (tag == "ALL")
                    {
                        allBox = checkBox;
                        continue;
                    }

                    total++;
                    if (checkBox.IsChecked == true) checkedCount++;
                }
            }

            if (allBox == null) return;

            allBox.Checked -= AllFilterCheckBox_Checked;
            allBox.Unchecked -= AllFilterCheckBox_Unchecked;
            if (checkedCount == 0) allBox.IsChecked = false;
            else if (checkedCount == total) allBox.IsChecked = true;
            else allBox.IsChecked = null;
            allBox.Checked += AllFilterCheckBox_Checked;
            allBox.Unchecked += AllFilterCheckBox_Unchecked;
        }

        private void SortAlphabeticallyButton_Click(object sender, RoutedEventArgs e)
        {
            if (_entries.Count > 0)
            {
                BuildTreeView();
            }
        }

        private void BuildTreeView()
        {
            FileTreeView.Items.Clear();
            _filePathMap.Clear();

            var filtered = _entries
                .Where(e => _checkedExtensions.Contains("." + e.Extension.ToUpperInvariant()))
                .ToList();

            var sortAlpha = SortAlphabeticallyButton.IsChecked == true;
            var groups = filtered
                .GroupBy(e => e.TypeName)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            var root = new TreeViewItem
            {
                Header = Path.GetFileName(_currentDkxPath) ?? "Archive",
                IsExpanded = true,
                Tag = "ROOT"
            };

            foreach (var group in groups)
            {
                var typeNode = new TreeViewItem
                {
                    Header = $"{group.Key} ({group.Count()})",
                    IsExpanded = AppSettings.Instance.AutoExpandTreeNodes,
                    Tag = group.Key
                };

                var entries = sortAlpha
                    ? group.OrderBy(e => e.Filename, StringComparer.OrdinalIgnoreCase).ToList()
                    : group.ToList();

                foreach (var entry in entries)
                {
                    var displayName = $"{entry.Filename}.{entry.Extension}";
                    var fileNode = new TreeViewItem
                    {
                        Header = displayName,
                        Tag = entry
                    };

                    var contextMenu = new ContextMenu();
                    var extractItem = new MenuItem { Header = "Extract...", Tag = fileNode };
                    extractItem.Click += ExtractMenuItem_Click;
                    contextMenu.Items.Add(extractItem);
                    fileNode.ContextMenu = contextMenu;

                    typeNode.Items.Add(fileNode);
                    _filePathMap[fileNode] = entry;
                }

                root.Items.Add(typeNode);
            }

            FileTreeView.Items.Add(root);
        }

        private void FileTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is TreeViewItem item && _filePathMap.TryGetValue(item, out var entry))
            {
                DisplayFileContent(entry);
            }
        }

        private void ExtractMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menuItem || menuItem.Tag is not TreeViewItem treeViewItem)
                return;

            if (!_filePathMap.TryGetValue(treeViewItem, out var entry))
                return;

            if (entry.Data == null || entry.Data.Length == 0)
            {
                MessageBox.Show("Could not read file data from archive.",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = $"{entry.Filename}.{entry.Extension}",
                Filter = "All Files (*.*)|*.*",
                Title = "Extract File"
            };

            if (!string.IsNullOrEmpty(_lastSaveFolder) && Directory.Exists(_lastSaveFolder))
            {
                dialog.InitialDirectory = _lastSaveFolder;
            }

            if (dialog.ShowDialog() == true)
            {
                var folder = Path.GetDirectoryName(dialog.FileName);
                if (!string.IsNullOrEmpty(folder))
                {
                    _lastSaveFolder = folder;
                }

                try
                {
                    File.WriteAllBytes(dialog.FileName, entry.Data);
                    MessageBox.Show($"File extracted successfully to:\n{dialog.FileName}",
                        "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show($"Error extracting file:\n{ex.Message}",
                        "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ExtractAllMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (_entries.Count == 0 || string.IsNullOrEmpty(_currentDkxPath))
            {
                MessageBox.Show("No archive is currently open.",
                    "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Select folder to extract files to"
            };

            if (!string.IsNullOrEmpty(_lastSaveFolder) && Directory.Exists(_lastSaveFolder))
            {
                dialog.InitialDirectory = _lastSaveFolder;
            }

            if (dialog.ShowDialog() != true)
                return;

            var targetFolder = dialog.FolderName;
            _lastSaveFolder = targetFolder;

            try
            {
                int extractedCount = 0;
                int errorCount = 0;
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var entry in _entries)
                {
                    try
                    {
                        if (entry.Data == null || entry.Data.Length == 0)
                        {
                            errorCount++;
                            continue;
                        }

                        var safe = string.Join("_", entry.Filename.Split(Path.GetInvalidFileNameChars()));
                        var fileName = $"{safe}.{entry.Extension}";
                        if (!usedNames.Add(fileName))
                        {
                            fileName = $"{safe}_{entry.Type}.{entry.Extension}";
                            usedNames.Add(fileName);
                        }

                        File.WriteAllBytes(Path.Combine(targetFolder, fileName), entry.Data);
                        extractedCount++;
                    }
                    catch
                    {
                        errorCount++;
                    }
                }

                var message = $"Extracted {extractedCount} files to:\n{targetFolder}";
                if (errorCount > 0)
                {
                    message += $"\n\n{errorCount} files could not be extracted.";
                }

                MessageBox.Show(message, "Extract All Complete", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error extracting files:\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ViewToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _currentFileEntry == null || _currentFileData == null)
                return;

            if (HexViewButton.IsChecked == true)
            {
                _isHexView = true;
                ShowHexView();
            }
            else if (PreviewViewButton.IsChecked == true)
            {
                _isHexView = false;
                DisplayFileContentInternal(_currentFileEntry, _currentFileData);
            }
        }

        private void ShowHexView()
        {
            if (_currentFileData == null || _currentFileEntry == null)
                return;

            StopAudio(disposeResources: true);
            DisposeFrames();
            ShowPaletteSelector(false);
            PreviousFrameButton.Visibility = Visibility.Collapsed;
            NextFrameButton.Visibility = Visibility.Collapsed;

            ImageContentGrid.Visibility = Visibility.Collapsed;
            AudioContentGrid.Visibility = Visibility.Collapsed;
            TextScrollViewer.Visibility = Visibility.Visible;
            ContentTextBox.Text = FormatHexDump(_currentFileData, $"{_currentFileEntry.Filename}.{_currentFileEntry.Extension}");
            TextScrollViewer.ScrollToHome();
        }

        private void DisplayFileContent(DkxEntry entry)
        {
            try
            {
                var displayName = $"{entry.Filename}.{entry.Extension}";
                FileInfoTextBlock.Text = $"File: {displayName} ({entry.TypeName}, {entry.Length} bytes)";

                var fileData = entry.Data;
                if (fileData == null || fileData.Length == 0)
                {
                    ClearPreview();
                    ContentTextBox.Text = "(empty file)";
                    ViewTogglePanel.Visibility = Visibility.Collapsed;
                    return;
                }

                _currentFileData = fileData;
                _currentFileEntry = entry;
                ViewTogglePanel.Visibility = Visibility.Visible;

                if (_isHexView)
                {
                    HexViewButton.IsChecked = true;
                    ShowHexView();
                }
                else
                {
                    PreviewViewButton.IsChecked = true;
                    DisplayFileContentInternal(entry, fileData);
                }
            }
            catch (Exception ex)
            {
                ContentTextBox.Text = $"Error reading file:\n{ex.Message}\n\nStack trace:\n{ex.StackTrace}";
                TextScrollViewer.Visibility = Visibility.Visible;
                ImageContentGrid.Visibility = Visibility.Collapsed;
                AudioContentGrid.Visibility = Visibility.Collapsed;
                TextScrollViewer.ScrollToHome();
            }
        }

        private void DisplayFileContentInternal(DkxEntry entry, byte[] fileData)
        {
            try
            {
                DisposeFrames();
                StopAudio(disposeResources: true);

                switch (entry.Type)
                {
                    case DkxType.Wav:
                        ShowPaletteSelector(false);
                        DisplayAudio(fileData);
                        return;

                    case DkxType.Pic:
                        ShowPaletteSelector(true);
                        DisplayPic(entry, fileData);
                        return;

                    case DkxType.Spr:
                        ShowPaletteSelector(true);
                        DisplaySpr(entry, fileData);
                        return;

                    case DkxType.Tmsk:
                        ShowPaletteSelector(false);
                        DisplayTmsk(entry, fileData);
                        return;

                    case DkxType.Bmp:
                    case DkxType.Jpg:
                    case DkxType.Gif:
                    case DkxType.Pcx:
                        ShowPaletteSelector(false);
                        DisplayStandardImage(fileData, entry.Extension);
                        return;

                    case DkxType.Tspr:
                        ShowPaletteSelector(false);
                        DisplayTextPreview($"TSPR sprite list:\n\n{string.Join("\n", new TsprProcessor().Read(fileData))}");
                        return;

                    case DkxType.Sspr:
                        ShowPaletteSelector(false);
                        DisplayTextPreview($"SSPR frame names:\n\n{string.Join("\n", new SsprProcessor().Read(fileData))}");
                        return;

                    case DkxType.Rspr:
                        ShowPaletteSelector(false);
                        DisplayRspr(fileData);
                        return;

                    default:
                        ShowPaletteSelector(false);
                        DisplayTextPreview(FormatHexDump(fileData, $"{entry.Filename}.{entry.Extension}"));
                        return;
                }
            }
            catch (Exception ex)
            {
                ShowPaletteSelector(false);
                DisplayTextPreview($"Error processing file:\n{ex.Message}\n\nHex dump:\n\n{FormatHexDump(fileData, $"{entry.Filename}.{entry.Extension}")}");
            }
        }

        private void DisplayTextPreview(string text)
        {
            PreviousFrameButton.Visibility = Visibility.Collapsed;
            NextFrameButton.Visibility = Visibility.Collapsed;
            ImageContentGrid.Visibility = Visibility.Collapsed;
            AudioContentGrid.Visibility = Visibility.Collapsed;
            TextScrollViewer.Visibility = Visibility.Visible;
            ContentTextBox.Text = text;
            TextScrollViewer.ScrollToHome();
        }

        private void DisplayRspr(byte[] data)
        {
            var desc = new RsprProcessor().Read(data);
            var sb = new StringBuilder();
            sb.AppendLine("RSPR animation descriptor");
            sb.AppendLine($"Primary: {desc.PrimarySprite}");
            sb.AppendLine($"Secondary: {desc.SecondarySprite}");
            sb.AppendLine($"Category: {desc.Category}");
            sb.AppendLine();
            sb.AppendLine("Sequence:");
            foreach (var step in desc.Sequence)
            {
                sb.AppendLine($"  frame={step.FrameIndex}, param={step.Parameter}, layer={step.LayerType}");
            }

            DisplayTextPreview(sb.ToString());
        }

        private void DisplayPic(DkxEntry entry, byte[] data)
        {
            if (_currentPalette == null)
            {
                DisplayTextPreview("A 256-colour palette BMP is required to preview PIC files.\n\nPlace palette BMPs in the application's palette folder, or use a BMP from the archive.");
                return;
            }

            try
            {
                DisposeFrames();
                _isMultiPlanePic = PicProcessor.IsMultiPlane(data);

                var pic = new PicProcessor();
                if (_isMultiPlanePic)
                {
                    _currentFrames = new List<Image<Rgba32>>();
                    for (var plane = 0; plane < 16; plane++)
                    {
                        _currentFrames.Add(pic.Read(data, _currentPalette, entry.Width, entry.Height, plane));
                    }
                    _currentFrameIndex = 0;
                    ShowImageFrame();
                }
                else
                {
                    var image = pic.Read(data, _currentPalette, entry.Width, entry.Height);
                    ShowSingleImage(image, $"PIC {entry.Width}x{entry.Height}");
                }
            }
            catch (Exception ex)
            {
                DisplayTextPreview($"Error decoding PIC:\n{ex.Message}");
            }
        }

        private void DisplaySpr(DkxEntry entry, byte[] data)
        {
            if (_currentPalette == null)
            {
                DisplayTextPreview("A 256-colour palette BMP is required to preview SPR files.\n\nPlace palette BMPs in the application's palette folder, or use a BMP from the archive.");
                return;
            }

            try
            {
                DisposeFrames();
                _isMultiPlanePic = false;
                var frames = new SprProcessor().Read(entry, _currentPalette);
                if (frames.Count == 0)
                {
                    DisplayTextPreview("SPR file contains no frames.");
                    return;
                }

                _currentFrames = frames;
                _currentFrameIndex = 0;
                ShowImageFrame();
            }
            catch (Exception ex)
            {
                DisplayTextPreview($"Error decoding SPR:\n{ex.Message}");
            }
        }

        private void DisplayTmsk(DkxEntry entry, byte[] data)
        {
            try
            {
                DisposeFrames();
                _isMultiPlanePic = false;
                var width = entry.Width > 0 ? entry.Width : TmskProcessor.DefaultWidth;
                var height = entry.Height > 0 ? entry.Height : TmskProcessor.DefaultHeight;
                var masks = new TmskProcessor().Read(data, width, height);
                if (masks.Count == 0)
                {
                    DisplayTextPreview("TMSK file contains no masks.");
                    return;
                }

                _currentFrames = masks;
                _currentFrameIndex = 0;
                ShowImageFrame();
            }
            catch (Exception ex)
            {
                DisplayTextPreview($"Error decoding TMSK:\n{ex.Message}");
            }
        }

        private void DisplayStandardImage(byte[] data, string extension)
        {
            try
            {
                DisposeFrames();
                PreviousFrameButton.Visibility = Visibility.Collapsed;
                NextFrameButton.Visibility = Visibility.Collapsed;

                using var image = SixLabors.ImageSharp.Image.Load<Rgba32>(data);
                ShowSingleImage(image.Clone(), extension.ToUpperInvariant());
            }
            catch (Exception ex)
            {
                DisplayTextPreview($"Error loading image:\n{ex.Message}\n\n{FormatHexDump(data, extension)}");
            }
        }

        private void ShowSingleImage(Image<Rgba32> image, string info)
        {
            ResetZoom();
            TextScrollViewer.Visibility = Visibility.Collapsed;
            AudioContentGrid.Visibility = Visibility.Collapsed;
            ImageContentGrid.Visibility = Visibility.Visible;
            PreviousFrameButton.Visibility = Visibility.Collapsed;
            NextFrameButton.Visibility = Visibility.Collapsed;

            ContentImage.Source = ConvertImageSharpRgba32ToBitmapImage(image);
            image.Dispose();
            ResetImageScrollPosition();
            FileInfoTextBlock.Text = $"{info} image";
        }

        private void ShowImageFrame()
        {
            if (_currentFrames == null || _currentFrames.Count == 0)
                return;

            ResetZoom();
            TextScrollViewer.Visibility = Visibility.Collapsed;
            AudioContentGrid.Visibility = Visibility.Collapsed;
            ImageContentGrid.Visibility = Visibility.Visible;

            var frame = _currentFrames[_currentFrameIndex];
            ContentImage.Source = ConvertImageSharpRgba32ToBitmapImage(frame);
            ResetImageScrollPosition();

            var showNav = _currentFrames.Count > 1;
            PreviousFrameButton.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;
            NextFrameButton.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;

            var label = _isMultiPlanePic
                ? $"PIC plane {_currentFrameIndex + 1}/{_currentFrames.Count}"
                : $"Frame {_currentFrameIndex + 1}/{_currentFrames.Count}";

            if (_currentFileEntry != null)
            {
                FileInfoTextBlock.Text = $"{_currentFileEntry.Filename}.{_currentFileEntry.Extension} — {label}";
            }
        }

        private void PreviousFrameButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFrames == null || _currentFrames.Count == 0)
                return;

            _currentFrameIndex = (_currentFrameIndex - 1 + _currentFrames.Count) % _currentFrames.Count;
            ShowImageFrame();
        }

        private void NextFrameButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentFrames == null || _currentFrames.Count == 0)
                return;

            _currentFrameIndex = (_currentFrameIndex + 1) % _currentFrames.Count;
            ShowImageFrame();
        }

        private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ImageScaleTransform == null || ZoomValueTextBlock == null)
                return;

            ImageScaleTransform.ScaleX = e.NewValue;
            ImageScaleTransform.ScaleY = e.NewValue;
            ZoomValueTextBlock.Text = $"{e.NewValue * 100:0}%";
        }

        private void ResetZoom()
        {
            if (ZoomSlider != null) ZoomSlider.Value = 1.0;
            if (ImageScaleTransform != null)
            {
                ImageScaleTransform.ScaleX = 1.0;
                ImageScaleTransform.ScaleY = 1.0;
            }
            if (ZoomValueTextBlock != null) ZoomValueTextBlock.Text = "100%";
        }

        private void ResetImageScrollPosition()
        {
            ImageScrollViewer?.ScrollToHome();
        }

        private void ShowPaletteSelector(bool show)
        {
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            PaletteLabelTextBlock.Visibility = visibility;
            PaletteComboBox.Visibility = visibility;
        }

        private void DisposeFrames()
        {
            if (_currentFrames != null)
            {
                foreach (var frame in _currentFrames)
                {
                    frame.Dispose();
                }
                _currentFrames = null;
            }

            _currentFrameIndex = 0;
            _isMultiPlanePic = false;
        }

        private void ClearPreview()
        {
            DisposeFrames();
            StopAudio(disposeResources: true);
            _currentFileData = null;
            _currentFileEntry = null;
            ContentImage.Source = null;
            ContentTextBox.Text = string.Empty;
            FileInfoTextBlock.Text = "No file selected";
            ViewTogglePanel.Visibility = Visibility.Collapsed;
            ShowPaletteSelector(false);
            PreviousFrameButton.Visibility = Visibility.Collapsed;
            NextFrameButton.Visibility = Visibility.Collapsed;
            TextScrollViewer.Visibility = Visibility.Visible;
            ImageContentGrid.Visibility = Visibility.Collapsed;
            AudioContentGrid.Visibility = Visibility.Collapsed;
        }

        private BitmapSource ConvertImageSharpRgba32ToBitmapImage(Image<Rgba32> image)
        {
            using var bgraImage = image.CloneAs<Bgra32>();
            var width = bgraImage.Width;
            var height = bgraImage.Height;
            var stride = width * 4;
            var pixelStructs = new Bgra32[width * height];
            bgraImage.CopyPixelDataTo(pixelStructs);
            var pixelBytes = MemoryMarshal.AsBytes(pixelStructs.AsSpan()).ToArray();

            var bitmap = BitmapSource.Create(
                width, height, 96d, 96d,
                PixelFormats.Bgra32, null, pixelBytes, stride);
            bitmap.Freeze();
            return bitmap;
        }

        private void DisplayAudio(byte[] audioData)
        {
            try
            {
                StopAudio(disposeResources: true);

                TextScrollViewer.Visibility = Visibility.Collapsed;
                ImageContentGrid.Visibility = Visibility.Collapsed;
                AudioContentGrid.Visibility = Visibility.Visible;

                PlayButton.IsEnabled = false;
                PauseButton.IsEnabled = false;
                StopButton.IsEnabled = false;
                AudioPositionSlider.Value = 0;
                CurrentTimeTextBlock.Text = "00:00";
                TotalTimeTextBlock.Text = "00:00";

                var memoryStream = new MemoryStream(audioData);
                _waveStream = new WaveFileReader(memoryStream);
                _audioTotalDuration = _waveStream.TotalTime;

                long totalSamples = _waveStream.Length / (_waveStream.WaveFormat.BitsPerSample / 8);
                var sampleProvider = _waveStream.ToSampleProvider();
                _fadeOutProvider = new FadeOutSampleProvider(sampleProvider, totalSamples);

                _waveOut = new WaveOutEvent();
                _waveOut.Init(_fadeOutProvider);
                _waveOut.PlaybackStopped += WaveOut_PlaybackStopped;

                TotalTimeTextBlock.Text = FormatTimeSpan(_audioTotalDuration);
                AudioPositionSlider.Maximum = _audioTotalDuration.TotalSeconds;
                PlayButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                DisplayTextPreview($"Error loading audio:\n{ex.Message}");
                StopAudio(disposeResources: true);
            }
        }

        private void WaveOut_PlaybackStopped(object? sender, StoppedEventArgs e)
        {
            Dispatcher.Invoke(() =>
            {
                StopAudioPositionTimer();
                if (_waveStream != null) _waveStream.Position = 0;
                _fadeOutProvider?.Reset();
                AudioPositionSlider.Value = 0;
                CurrentTimeTextBlock.Text = "00:00";
                PlayButton.IsEnabled = true;
                PauseButton.IsEnabled = false;
                StopButton.IsEnabled = false;
            });
        }

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (_waveOut != null && _waveStream != null)
            {
                _waveOut.Play();
                PlayButton.IsEnabled = false;
                PauseButton.IsEnabled = true;
                StopButton.IsEnabled = true;
                StartAudioPositionTimer();
            }
        }

        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            if (_waveOut != null)
            {
                _waveOut.Pause();
                PlayButton.IsEnabled = true;
                PauseButton.IsEnabled = false;
                StopButton.IsEnabled = true;
                StopAudioPositionTimer();
            }
        }

        private void StopButton_Click(object sender, RoutedEventArgs e) => StopAudio();

        private void StopAudio(bool disposeResources = false)
        {
            StopAudioPositionTimer();

            if (_waveOut != null)
            {
                try { _waveOut.PlaybackStopped -= WaveOut_PlaybackStopped; } catch { }
            }

            try
            {
                if (_waveOut != null)
                {
                    _waveOut.Stop();
                    if (disposeResources)
                    {
                        _waveOut.Dispose();
                        _waveOut = null;
                    }
                }

                if (_waveStream != null)
                {
                    if (disposeResources)
                    {
                        _waveStream.Dispose();
                        _waveStream = null;
                        _fadeOutProvider = null;
                    }
                    else
                    {
                        _waveStream.Position = 0;
                        _fadeOutProvider?.Reset();
                    }
                }
            }
            catch { }

            AudioPositionSlider.Value = 0;
            CurrentTimeTextBlock.Text = "00:00";
            PlayButton.IsEnabled = true;
            PauseButton.IsEnabled = false;
            StopButton.IsEnabled = false;
        }

        private void StartAudioPositionTimer()
        {
            StopAudioPositionTimer();
            _audioPositionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _audioPositionTimer.Tick += AudioPositionTimer_Tick;
            _audioPositionTimer.Start();
        }

        private void StopAudioPositionTimer()
        {
            if (_audioPositionTimer != null)
            {
                _audioPositionTimer.Stop();
                _audioPositionTimer.Tick -= AudioPositionTimer_Tick;
                _audioPositionTimer = null;
            }
        }

        private void AudioPositionTimer_Tick(object? sender, EventArgs e)
        {
            if (_isDraggingAudioSlider || _waveStream == null)
                return;

            var position = _waveStream.CurrentTime;
            AudioPositionSlider.Value = position.TotalSeconds;
            CurrentTimeTextBlock.Text = FormatTimeSpan(position);
        }

        private void AudioPositionSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isDraggingAudioSlider = true;
        }

        private void AudioPositionSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_waveStream != null)
            {
                _waveStream.CurrentTime = TimeSpan.FromSeconds(AudioPositionSlider.Value);
                CurrentTimeTextBlock.Text = FormatTimeSpan(_waveStream.CurrentTime);
            }
            _isDraggingAudioSlider = false;
        }

        private void AudioPositionSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isDraggingAudioSlider)
            {
                CurrentTimeTextBlock.Text = FormatTimeSpan(TimeSpan.FromSeconds(e.NewValue));
            }
        }

        private static string FormatTimeSpan(TimeSpan timeSpan)
        {
            if (timeSpan.TotalHours >= 1)
                return $"{(int)timeSpan.TotalHours:D2}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
            return $"{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
        }

        private static string FormatHexDump(byte[] data, string filePath)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Binary file: {filePath}");
            sb.AppendLine($"File size: {data.Length} bytes");
            sb.AppendLine();
            sb.AppendLine("Hex dump:");
            sb.AppendLine();

            const int bytesPerLine = 16;
            const int maxBytes = 1024 * 16;
            int bytesToShow = Math.Min(data.Length, maxBytes);

            for (int i = 0; i < bytesToShow; i += bytesPerLine)
            {
                sb.Append($"{i:X8}  ");

                for (int j = 0; j < bytesPerLine; j++)
                {
                    if (i + j < bytesToShow) sb.Append($"{data[i + j]:X2} ");
                    else sb.Append("   ");
                    if (j == 7) sb.Append(' ');
                }

                sb.Append(" |");
                for (int j = 0; j < bytesPerLine && i + j < bytesToShow; j++)
                {
                    byte b = data[i + j];
                    sb.Append(b >= 32 && b < 127 ? (char)b : '.');
                }
                sb.AppendLine("|");
            }

            if (data.Length > maxBytes)
            {
                sb.AppendLine();
                sb.AppendLine($"... ({data.Length - maxBytes} more bytes not shown)");
            }

            return sb.ToString();
        }
    }
}
