// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// Sidebar "Maps" page: standalone offline Leonida interactive map powered by data from
/// Kindeeer/Local-Interactive (GPL-3.0-or-later). Uses a lightweight DrawingContext viewport
/// to render visible LMAP JPEG tiles (z=0..4) and 8,600+ pins at 60 FPS without WebView2.
/// </summary>
public partial class MainWindow
{
    private LocalMapService.MapDatabase? _mapDb;
    private LocalMapService.MapTileArchive? _mapArchive;
    private LocalMapService.PhotoPackArchive? _mapPhotos;
    private readonly HashSet<string> _mapEnabledLayers = new(StringComparer.Ordinal);
    private List<LocalMapService.MapPlace> _mapVisiblePlaces = [];
    private LocalMapService.MapPlace? _mapSelectedPlace;
    private System.Windows.Media.Imaging.BitmapSource? _mapSelectedPhoto;
    private LeonidaMapCanvas? _mapCanvas;
    private bool _mapDownloading;
    private bool _mapInitialized;
    private int _mapStatusTab; // 0 = All, 1 = Missing, 2 = Found
    private bool _mapChecklistOnly;
    private bool _mapSuppressRunnerChange;
    private bool _mapSuppressDoneChange;
    private string _mapSelectedRunnerId = "";
    private CancellationTokenSource? _mapCts;

    private void OnMapsPageOpened()
    {
        if (_mapCanvas == null && MapsCanvasHost != null)
        {
            _mapCanvas = new LeonidaMapCanvas
            {
                ClipToBounds = true,
                Focusable = true,
            };
            _mapCanvas.PlaceSelected += OnMapPlaceSelected;
            MapsCanvasHost.Children.Add(_mapCanvas);
        }

        if (!LocalMapService.IsInstalled)
        {
            MapsInstallPanel.Visibility = Visibility.Visible;
            MapsContentGrid.Visibility = Visibility.Collapsed;
            return;
        }

        MapsInstallPanel.Visibility = Visibility.Collapsed;
        MapsContentGrid.Visibility = Visibility.Visible;
        RefreshMapsRunnerPicker();
        if (!_mapInitialized)
            _ = LoadMapsDataAsync();
    }

    private sealed record MapsRunnerOption(string Id, string Label, string? ModsDir)
    {
        public override string ToString() => Label;
    }

    private void RefreshMapsRunnerPicker()
    {
        if (MapsRunnerComboBox == null) return;
        _mapSuppressRunnerChange = true;
        try
        {
            var prevId = (MapsRunnerComboBox.SelectedItem as MapsRunnerOption)?.Id ?? _config.LastMapsRunner ?? "";
            MapsRunnerComboBox.Items.Clear();
            MapsRunnerComboBox.Items.Add(new MapsRunnerOption("", "Local (offline)", null));

            var installedWithMod = LocalInteractiveInstalledRunners();
            foreach (var id in CarSutraRunnerIds)
            {
                var modsDir = WorldSmithModsFolder(id);
                if (string.IsNullOrWhiteSpace(modsDir)) continue;
                var hasMod = installedWithMod.Contains(id)
                             || File.Exists(Path.Combine(modsDir, "Local-interactives", "progress.txt"))
                             || File.Exists(Path.Combine(modsDir, "Local-interactives", "local_achievements.txt"))
                             || File.Exists(Path.Combine(modsDir, "local-achievements", "progress.txt"))
                             || File.Exists(Path.Combine(modsDir, "local-achievements", "local_achievements.txt"))
                             || File.Exists(Path.Combine(modsDir, "local-achievements", "ticks.txt"));
                if (!hasMod) continue;
                MapsRunnerComboBox.Items.Add(new MapsRunnerOption(id, WorldSmithRunnerName(id), modsDir));
            }

            var toSelect = MapsRunnerComboBox.Items.Cast<MapsRunnerOption>()
                .FirstOrDefault(o => string.Equals(o.Id, prevId, StringComparison.OrdinalIgnoreCase))
                ?? MapsRunnerComboBox.Items.Cast<MapsRunnerOption>().First();
            MapsRunnerComboBox.SelectedItem = toSelect;
            _mapSelectedRunnerId = toSelect.Id;
        }
        finally
        {
            _mapSuppressRunnerChange = false;
        }
    }

    private void MapsRefreshRunner_Click(object sender, RoutedEventArgs e)
    {
        if (_mapDb == null) return;
        RefreshMapsRunnerPicker();
        SyncMapProgressFromSelectedRunner();
    }

    private void MapsRunnerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_mapSuppressRunnerChange || _mapDb == null) return;
        if (MapsRunnerComboBox.SelectedItem is MapsRunnerOption opt)
        {
            _mapSelectedRunnerId = opt.Id;
            if (!string.Equals(_config.LastMapsRunner, opt.Id, StringComparison.Ordinal))
            {
                _config.LastMapsRunner = opt.Id;
                _configService.Save(_config);
            }
        }
        SyncMapProgressFromSelectedRunner();
    }

    private void SyncMapProgressFromSelectedRunner()
    {
        if (_mapDb == null || MapsRunnerComboBox == null) return;
        var opt = MapsRunnerComboBox.SelectedItem as MapsRunnerOption;
        var runnerId = opt?.Id ?? "";
        _mapSelectedRunnerId = runnerId;

        // Isolate progress per runner: reload strictly this runner's saved set before syncing.
        _mapDb.Completed.Clear();
        foreach (var key in LocalMapService.LoadCompleted(runnerId))
            _mapDb.Completed.Add(key);

        if (opt == null || string.IsNullOrEmpty(runnerId) || string.IsNullOrWhiteSpace(opt.ModsDir))
        {
            if (MapsHeaderSubtitle != null)
                MapsHeaderSubtitle.Text = "Local (offline) progress. Nothing is sent anywhere.";
            BuildMapLayerFilters();
            UpdateMapProgress();
            ApplyMapFilters();
            if (_mapSelectedPlace != null)
            {
                _mapSuppressDoneChange = true;
                try { MapsDetailDoneCheck.IsChecked = _mapDb.Completed.Contains(_mapSelectedPlace.Key); }
                finally { _mapSuppressDoneChange = false; }
            }
            return;
        }

        var valid = _mapDb.Places.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = LocalMapService.ReadFromRunnerModsFolder(opt.ModsDir, _mapDb.Completed, valid, out var foundFile, _mapDb.KeyAliases);
        if (foundFile != null)
        {
            var fileName = Path.GetFileName(foundFile);
            if (added > 0) LocalMapService.SaveCompleted(_mapDb.Completed, runnerId);
            if (MapsHeaderSubtitle != null)
                MapsHeaderSubtitle.Text = added > 0
                    ? $"Synced {added:N0} new places from {opt.Label} ({fileName})."
                    : $"Connected to {opt.Label} ({fileName}) — progress is already up to date.";
        }
        else
        {
            if (MapsHeaderSubtitle != null)
                MapsHeaderSubtitle.Text = $"No Local-Interactive progress file found for {opt.Label} (raw game saves cannot be decoded directly).";
        }
        BuildMapLayerFilters();
        UpdateMapProgress();
        ApplyMapFilters();
        if (_mapSelectedPlace != null)
        {
            _mapSuppressDoneChange = true;
            try { MapsDetailDoneCheck.IsChecked = _mapDb.Completed.Contains(_mapSelectedPlace.Key); }
            finally { _mapSuppressDoneChange = false; }
        }
    }

    private async Task LoadMapsDataAsync()
    {
        _mapInitialized = true;
        try
        {
            await LocalMapService.EnsureLanguageFileAsync(_config.Language);
            _mapArchive?.Dispose();
            _mapArchive = LocalMapService.MapTileArchive.Open(LocalMapService.MapBinPath);
            _mapPhotos?.Dispose();
            _mapPhotos = LocalMapService.PhotoPackArchive.Open(LocalMapService.PhotoPackPath);
            _mapDb = LocalMapService.LoadDatabase(_config.Language);
            _mapEnabledLayers.Clear();
            foreach (var layer in _mapDb.Layers)
                _mapEnabledLayers.Add(layer.Name);

            BuildMapLayerFilters();
            _mapCanvas?.SetData(_mapArchive, _mapDb.LayerColors, _mapDb.Completed);
            ApplyMapFilters();
            UpdateMapProgress();
            SyncMapProgressFromSelectedRunner();
        }
        catch (Exception ex)
        {
            MapsInstallPanel.Visibility = Visibility.Visible;
            MapsContentGrid.Visibility = Visibility.Collapsed;
            MapsDownloadStatus.Text = "Could not load map data: " + ex.Message;
            _mapInitialized = false;
        }
    }

    private async void MapsDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_mapDownloading) return;
        _mapDownloading = true;
        MapsDownloadButton.IsEnabled = false;
        MapsDownloadProgress.Visibility = Visibility.Visible;
        MapsDownloadProgress.Value = 0;
        MapsDownloadStatus.Text = "Starting download (~700 MB total)...";
        _mapCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<(double Fraction, string Status)>(p =>
            {
                MapsDownloadProgress.Value = p.Fraction * 100.0;
                MapsDownloadStatus.Text = p.Status;
            });
            await LocalMapService.DownloadAllAsync(progress, _mapCts.Token);
            MapsDownloadStatus.Text = "Map and photos downloaded.";
            _mapInitialized = false;
            OnMapsPageOpened();
        }
        catch (OperationCanceledException)
        {
            MapsDownloadStatus.Text = "Download cancelled.";
        }
        catch (Exception ex)
        {
            MapsDownloadStatus.Text = "Download failed: " + ex.Message;
        }
        finally
        {
            _mapDownloading = false;
            _mapCts?.Dispose();
            _mapCts = null;
            MapsDownloadButton.IsEnabled = true;
        }
    }

    private void MapsDeleteData_Click(object sender, RoutedEventArgs e)
    {
        if (LocBox.Show(
                "Remove downloaded offline map data and photos (~700 MB)? Your completion checklist progress will also be deleted.",
                "Maps", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        _mapArchive?.Dispose();
        _mapArchive = null;
        _mapPhotos?.Dispose();
        _mapPhotos = null;
        _mapDb = null;
        _mapSelectedPlace = null;
        _mapInitialized = false;
        _mapCanvas?.SetData(null, new(), new());
        try { LocalMapService.DeleteData(); } catch { }
        MapsDownloadProgress.Visibility = Visibility.Collapsed;
        MapsDownloadStatus.Text = "";
        OnMapsPageOpened();
    }

    private void MapsRepoLink_Click(object sender, RoutedEventArgs e) =>
        ExternalLink.Open(LocalMapService.RepoUrl);

    private void MapsResetView_Click(object sender, RoutedEventArgs e) =>
        _mapCanvas?.ResetView();

    private void MapsZoomIn_Click(object sender, RoutedEventArgs e) =>
        _mapCanvas?.ZoomBy(1.4);

    private void MapsZoomOut_Click(object sender, RoutedEventArgs e) =>
        _mapCanvas?.ZoomBy(1.0 / 1.4);

    private void MapsSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (MapsSearchHint != null)
            MapsSearchHint.Visibility = string.IsNullOrEmpty(MapsSearchBox?.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyMapFilters();
    }

    private void MapsHideCompleted_Changed(object sender, RoutedEventArgs e) => ApplyMapFilters();

    private void MapsTabAll_Click(object sender, RoutedEventArgs e)
    {
        _mapStatusTab = 0;
        UpdateMapFilterPillStyles();
        ApplyMapFilters();
    }

    private void MapsTabIncomplete_Click(object sender, RoutedEventArgs e)
    {
        _mapStatusTab = 1;
        UpdateMapFilterPillStyles();
        ApplyMapFilters();
    }

    private void MapsTabCompleted_Click(object sender, RoutedEventArgs e)
    {
        _mapStatusTab = 2;
        UpdateMapFilterPillStyles();
        ApplyMapFilters();
    }

    private void MapsTabChecklist_Click(object sender, RoutedEventArgs e)
    {
        _mapChecklistOnly = !_mapChecklistOnly;
        UpdateMapFilterPillStyles();
        ApplyMapFilters();
    }

    private void UpdateMapFilterPillStyles()
    {
        var activeBg = new SolidColorBrush(Color.FromRgb(0x9B, 0x6B, 0xFF));
        var activeBorder = activeBg;
        var idleBg = new SolidColorBrush(Color.FromRgb(0x1E, 0x1C, 0x28));
        var idleBorder = new SolidColorBrush(Color.FromRgb(0x35, 0x2F, 0x4A));
        var idleFg = new SolidColorBrush(Color.FromRgb(0xD4, 0xD0, 0xE3));

        void StylePill(Button? b, bool active)
        {
            if (b == null) return;
            b.Background = active ? activeBg : idleBg;
            b.BorderBrush = active ? activeBorder : idleBorder;
            b.Foreground = active ? Brushes.White : idleFg;
        }
        StylePill(MapsTabAll, _mapStatusTab == 0);
        StylePill(MapsTabIncomplete, _mapStatusTab == 1);
        StylePill(MapsTabCompleted, _mapStatusTab == 2);
        StylePill(MapsTabChecklist, _mapChecklistOnly);
    }

    private void MapsSelectAllLayers_Click(object sender, RoutedEventArgs e)
    {
        foreach (var cb in EnumerateMapLayerCheckBoxes())
            cb.IsChecked = true;
    }

    private void MapsSelectNoLayers_Click(object sender, RoutedEventArgs e)
    {
        foreach (var cb in EnumerateMapLayerCheckBoxes())
            cb.IsChecked = false;
    }

    private IEnumerable<CheckBox> EnumerateMapLayerCheckBoxes()
    {
        foreach (var border in MapsLayersPanel.Children.OfType<Border>())
            if (border.Child is StackPanel card && card.Children.Count >= 2 && card.Children[1] is StackPanel inner)
                foreach (var cb in inner.Children.OfType<CheckBox>())
                    yield return cb;
    }

    private void BuildMapLayerFilters()
    {
        MapsLayersPanel.Children.Clear();
        if (_mapDb == null) return;

        var groupCardBg = new SolidColorBrush(Color.FromRgb(0x1F, 0x1D, 0x2B));
        var groupCardBorder = new SolidColorBrush(Color.FromRgb(0x34, 0x2E, 0x48));
        var countBrush = new SolidColorBrush(Color.FromRgb(0xA7, 0x8B, 0xFA));
        var countBg = new SolidColorBrush(Color.FromRgb(0x2A, 0x24, 0x3D));
        var iconBg = new SolidColorBrush(Color.FromRgb(0x16, 0x14, 0x20));
        var trackBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x26, 0x3A));
        var fillBrush = new SolidColorBrush(Color.FromRgb(0x9B, 0x6B, 0xFF));
        var chevronBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0x96, 0xAB));
        var labelBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE2, 0xF5));

        foreach (var grp in _mapDb.Layers.GroupBy(l => l.Group)
                     .OrderBy(g => LocalMapService.FriendlyGroupName(g.Key)))
        {
            var groupPlaces = _mapDb.Places.Where(p => p.Group == grp.Key).ToList();
            var groupDone = groupPlaces.Count(p => _mapDb.Completed.Contains(p.Key));
            var groupTotal = grp.Sum(l => l.Count);
            var groupPct = groupTotal > 0 ? Math.Clamp((double)groupDone / groupTotal * 100.0, 0, 100) : 0;
            var friendlyGroup = LocalMapService.FriendlyGroupName(grp.Key);

            var inner = new StackPanel
            {
                Margin = new Thickness(10, 4, 10, 9),
                Visibility = Visibility.Collapsed,
            };

            foreach (var layer in grp.OrderByDescending(l => l.Count))
            {
                var layerDone = groupPlaces.Count(p => p.Layer == layer.Name && _mapDb.Completed.Contains(p.Key));
                var friendlyLayer = LocalMapService.FriendlyLayerName(layer.Name);

                var rowGrid = new Grid { Width = 248 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var sprite = _mapArchive?.GetIcon(layer.IconIndex);
                FrameworkElement iconEl;
                if (sprite != null)
                {
                    iconEl = new Border
                    {
                        Width = 22,
                        Height = 22,
                        CornerRadius = new CornerRadius(6),
                        Background = iconBg,
                        BorderBrush = groupCardBorder,
                        BorderThickness = new Thickness(1),
                        Margin = new Thickness(0, 0, 8, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new Image
                        {
                            Source = sprite,
                            Width = 17,
                            Height = 17,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                }
                else
                {
                    iconEl = new Border
                    {
                        Width = 11,
                        Height = 11,
                        CornerRadius = new CornerRadius(6),
                        Background = new SolidColorBrush(layer.Accent),
                        Margin = new Thickness(5, 0, 14, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                }
                Grid.SetColumn(iconEl, 0);
                rowGrid.Children.Add(iconEl);

                var nameTb = new TextBlock
                {
                    Text = friendlyLayer,
                    FontSize = 12,
                    Foreground = labelBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(nameTb, 1);
                rowGrid.Children.Add(nameTb);

                var layerCnt = new TextBlock
                {
                    Text = layerDone > 0 ? $"{layerDone}/{layer.Count}" : $"{layer.Count}",
                    FontSize = 11,
                    FontWeight = layerDone > 0 ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = layerDone > 0 ? countBrush : chevronBrush,
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(layerCnt, 2);
                rowGrid.Children.Add(layerCnt);

                var cb = new CheckBox
                {
                    Content = rowGrid,
                    IsChecked = _mapEnabledLayers.Contains(layer.Name),
                    Tag = layer.Name,
                    Margin = new Thickness(0, 0, 0, 6),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    ToolTip = $"{friendlyGroup} — {friendlyLayer}",
                };
                cb.Checked += (_, _) => { _mapEnabledLayers.Add(layer.Name); ApplyMapFilters(); };
                cb.Unchecked += (_, _) => { _mapEnabledLayers.Remove(layer.Name); ApplyMapFilters(); };
                inner.Children.Add(cb);
            }

            // Custom modern group card header with progress bar underneath
            var chevron = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = (FontFamily)FindResource("Font.Icon"),
                FontSize = 10,
                Foreground = chevronBrush,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var titleTb = new TextBlock
            {
                Text = friendlyGroup,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var cntPill = new Border
            {
                Background = countBg,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"{groupDone} / {groupTotal}",
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = countBrush,
                },
            };

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(chevron, 0);
            Grid.SetColumn(titleTb, 1);
            Grid.SetColumn(cntPill, 2);
            headerGrid.Children.Add(chevron);
            headerGrid.Children.Add(titleTb);
            headerGrid.Children.Add(cntPill);

            var miniBar = new ProgressBar
            {
                Height = 3,
                Minimum = 0,
                Maximum = 100,
                Value = groupPct,
                Foreground = fillBrush,
                Background = trackBrush,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 7, 0, 0),
            };

            var headerStack = new StackPanel();
            headerStack.Children.Add(headerGrid);
            headerStack.Children.Add(miniBar);

            var headerBtn = new Button
            {
                Content = headerStack,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(11, 10, 11, 9),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
            };
            headerBtn.Click += (_, _) =>
            {
                var open = inner.Visibility != Visibility.Visible;
                inner.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                chevron.Text = open ? "\uE70D" : "\uE76C";
            };

            var card = new StackPanel();
            card.Children.Add(headerBtn);
            card.Children.Add(inner);

            MapsLayersPanel.Children.Add(new Border
            {
                Background = groupCardBg,
                BorderBrush = groupCardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 0, 7),
                Child = card,
            });
        }
    }

    private void ApplyMapFilters()
    {
        if (_mapDb == null || _mapCanvas == null) return;
        var query = (MapsSearchBox?.Text ?? "").Trim();
        var hideDone = MapsHideCompletedCheck?.IsChecked == true;

        _mapVisiblePlaces = _mapDb.Places
            .Where(p => _mapEnabledLayers.Contains(p.Layer))
            .Where(p => !hideDone || !_mapDb.Completed.Contains(p.Key))
            .Where(p => _mapStatusTab == 0
                        || (_mapStatusTab == 1 && !_mapDb.Completed.Contains(p.Key))
                        || (_mapStatusTab == 2 && _mapDb.Completed.Contains(p.Key)))
            .Where(p => !_mapChecklistOnly || p.Flags.Contains('t', StringComparison.OrdinalIgnoreCase))
            .Where(p => query.Length == 0
                        || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || p.Layer.Contains(query, StringComparison.OrdinalIgnoreCase)
                        || p.Group.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();

        _mapCanvas.SetPlaces(_mapVisiblePlaces, _mapSelectedPlace?.Key);
        if (MapsCountText != null)
            MapsCountText.Text = $"{_mapVisiblePlaces.Count:N0} shown";

        // Update search results jump list when user types a query.
        if (MapsSearchResultsPanel != null && MapsSearchResultsHost != null)
        {
            MapsSearchResultsPanel.Children.Clear();
            if (query.Length >= 2 && _mapVisiblePlaces.Count > 0)
            {
                foreach (var place in _mapVisiblePlaces.Take(30))
                {
                    var btn = new Button
                    {
                        Style = (Style)FindResource("MenuItemButton"),
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(8, 5, 8, 5),
                        Content = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = place.Name, FontSize = 11.5, FontWeight = FontWeights.Medium, Foreground = ThemeBrushes.Get("Text.Body"), TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = $"{LocalMapService.FriendlyGroupName(place.Group)} · {LocalMapService.FriendlyLayerName(place.Layer)}", FontSize = 10, Foreground = ThemeBrushes.Get("Text.Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
                            },
                        },
                    };
                    var captured = place;
                    btn.Click += (_, _) =>
                    {
                        _mapCanvas.FocusPlace(captured);
                        OnMapPlaceSelected(captured);
                        MapsSearchResultsHost.Visibility = Visibility.Collapsed;
                    };
                    MapsSearchResultsPanel.Children.Add(btn);
                }
                MapsSearchResultsHost.Visibility = Visibility.Visible;
            }
            else
            {
                MapsSearchResultsHost.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void MapsCopyCoords_Click(object sender, RoutedEventArgs e)
    {
        if (_mapSelectedPlace == null) return;
        try
        {
            Clipboard.SetText($"{_mapSelectedPlace.X:0.0}, {_mapSelectedPlace.Y:0.0}, {_mapSelectedPlace.Z:0.0}");
            MapsDetailCoords.Text = $"Copied: {_mapSelectedPlace.X:0.0}, {_mapSelectedPlace.Y:0.0}, {_mapSelectedPlace.Z:0.0}";
        }
        catch { }
    }

    private void MapsNextIncomplete_Click(object sender, RoutedEventArgs e)
    {
        if (_mapDb == null || _mapSelectedPlace == null || _mapCanvas == null) return;
        var sameLayer = _mapDb.Places
            .Where(p => p.Layer == _mapSelectedPlace.Layer && !_mapDb.Completed.Contains(p.Key) && p.Key != _mapSelectedPlace.Key)
            .ToList();
        if (sameLayer.Count == 0)
        {
            LocBox.Show($"All locations in {_mapSelectedPlace.Layer} are completed!", "Maps", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var next = sameLayer
            .OrderBy(p => Math.Pow(p.X - _mapSelectedPlace.X, 2) + Math.Pow(p.Y - _mapSelectedPlace.Y, 2))
            .First();
        _mapCanvas.FocusPlace(next);
        OnMapPlaceSelected(next);
    }

    private void MapsExportProgress_Click(object sender, RoutedEventArgs e)
    {
        if (_mapDb == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export Map Progress",
            Filter = "JSON files (*.json)|*.json",
            FileName = "leonida-map-progress.json",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            LocalMapService.ExportCompleted(dlg.FileName, _mapDb.Completed);
            LocBox.Show($"Exported {_mapDb.Completed.Count:N0} completed places.", "Maps", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { LocBox.Show("Export failed: " + ex.Message, "Maps", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void MapsImportProgress_Click(object sender, RoutedEventArgs e)
    {
        if (_mapDb == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import Map Progress",
            Filter = "Progress files (*.json;*.txt;*.ini)|*.json;*.txt;*.ini|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var valid = _mapDb.Places.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = LocalMapService.ImportCompleted(dlg.FileName, _mapDb.Completed, valid, _mapSelectedRunnerId);
            UpdateMapProgress();
            ApplyMapFilters();
            LocBox.Show($"Imported {added:N0} new completed places.", "Maps", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { LocBox.Show("Import failed: " + ex.Message, "Maps", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void MapsOpenModPage_Click(object sender, RoutedEventArgs e)
    {
        ModsNavButton.IsChecked = true;
        ModsInstallerTab.IsChecked = true;
        ModGroupAllTab.IsChecked = true;
        ModPickLocalInteractive.IsChecked = true;
    }

    private void OnMapPlaceSelected(LocalMapService.MapPlace? place)
    {
        _mapSelectedPlace = place;
        if (place == null)
        {
            MapsDetailPanel.Visibility = Visibility.Collapsed;
            return;
        }
        MapsDetailPanel.Visibility = Visibility.Visible;
        MapsDetailTitle.Text = place.Name;
        MapsDetailCategory.Text = $"{LocalMapService.FriendlyGroupName(place.Group)} · {LocalMapService.FriendlyLayerName(place.Layer)}";
        MapsDetailDesc.Text = string.IsNullOrWhiteSpace(place.Description) ? "No description available." : place.Description;
        MapsDetailCoords.Text = $"X: {place.X:0.0}  ·  Y: {place.Y:0.0}  ·  Z: {place.Z:0.0}";

        if (!string.IsNullOrWhiteSpace(place.SafeCode))
        {
            MapsDetailCodeBox.Visibility = Visibility.Visible;
            MapsDetailCode.Text = $"Code: {place.SafeCode}" + (string.IsNullOrWhiteSpace(place.CodeClue) ? "" : $" — {place.CodeClue}");
        }
        else
        {
            MapsDetailCodeBox.Visibility = Visibility.Collapsed;
        }

        _mapSuppressDoneChange = true;
        try { MapsDetailDoneCheck.IsChecked = _mapDb?.Completed.Contains(place.Key) == true; }
        finally { _mapSuppressDoneChange = false; }

        _mapSelectedPhoto = _mapPhotos != null && place.PhotoIndices.Length > 0
            ? _mapPhotos.GetPhoto(place.PhotoIndices[0])
            : null;
        if (MapsDetailPhoto != null)
            MapsDetailPhoto.Source = _mapSelectedPhoto;
        if (MapsDetailPhotoWrap != null)
            MapsDetailPhotoWrap.Visibility = _mapSelectedPhoto != null ? Visibility.Visible : Visibility.Collapsed;
        if (MapsEnlargePhotoButton != null)
            MapsEnlargePhotoButton.Visibility = _mapSelectedPhoto != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MapsEnlargePhoto_Click(object sender, RoutedEventArgs e)
    {
        if (_mapSelectedPhoto == null || _mapSelectedPlace == null) return;
        var win = new Window
        {
            Title = _mapSelectedPlace.Name,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x0F, 0x16)),
            Width = 920,
            Height = 620,
            Content = new Grid
            {
                Margin = new Thickness(14),
                Children =
                {
                    new Image
                    {
                        Source = _mapSelectedPhoto,
                        Stretch = Stretch.Uniform,
                    },
                },
            },
        };
        win.KeyDown += (_, ke) => { if (ke.Key == Key.Escape) win.Close(); };
        win.ShowDialog();
    }

    private void MapsDetailDone_Changed(object sender, RoutedEventArgs e)
    {
        if (_mapSuppressDoneChange || _mapDb == null || _mapSelectedPlace == null) return;
        var isDone = MapsDetailDoneCheck.IsChecked == true;
        if (isDone) _mapDb.Completed.Add(_mapSelectedPlace.Key);
        else _mapDb.Completed.Remove(_mapSelectedPlace.Key);
        LocalMapService.SaveCompleted(_mapDb.Completed, _mapSelectedRunnerId);
        UpdateMapProgress();
        if (MapsHideCompletedCheck?.IsChecked == true) ApplyMapFilters();
        else _mapCanvas?.InvalidateVisual();
    }

    private void MapsDetailClose_Click(object sender, RoutedEventArgs e)
    {
        _mapSelectedPlace = null;
        MapsDetailPanel.Visibility = Visibility.Collapsed;
        _mapCanvas?.SetPlaces(_mapVisiblePlaces, null);
    }

    private void UpdateMapProgress()
    {
        if (_mapDb == null || MapsProgressText == null || MapsProgressBar == null) return;
        var total = _mapDb.Places.Count;
        var done = _mapDb.Completed.Count;
        var pct = total > 0 ? (double)done / total * 100.0 : 0.0;
        MapsProgressText.Text = $"{done:N0} / {total:N0}";
        MapsProgressBar.Value = pct;
    }

    /// <summary>
    /// High-performance tiled map viewport rendered via DrawingContext.
    /// World coordinates span [-16384, +16384] in both X and Y (north = +Y).
    /// </summary>
    private sealed class LeonidaMapCanvas : FrameworkElement
    {
        private LocalMapService.MapTileArchive? _archive;
        private List<LocalMapService.MapPlace> _places = [];
        private Dictionary<string, Color> _colors = new();
        private HashSet<string> _completed = new();
        private string? _selectedKey;

        private double _centerX = 0; // world coords
        private double _centerY = 0;
        private double _metresPerPixel = 28.0; // zoomed out default shows whole Leonida

        private bool _dragging;
        private bool _movedDuringDrag;
        private Point _lastDrag;

        private static readonly Brush OceanBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x90, 0xB0)));
        private static readonly Brush DoneBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9B, 0x6B, 0xFF)));
        private static readonly Brush PinBadgeBg = Freeze(new SolidColorBrush(Color.FromArgb(235, 0x1A, 0x18, 0x24)));
        private static readonly Pen PinBorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), 1.0));
        private static readonly Pen BadgeBorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(200, 12, 11, 18)), 1.1));
        private static readonly Pen SelectedPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD)), 2.5));
        private static readonly Pen CheckPen = Freeze(new Pen(Brushes.White, 1.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        private readonly Dictionary<Color, Brush> _brushCache = new();

        public event Action<LocalMapService.MapPlace?>? PlaceSelected;

        public LeonidaMapCanvas()
        {
            Cursor = Cursors.Hand;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            MouseWheel += OnWheel;
            MouseLeftButtonDown += OnDown;
            MouseMove += OnMove;
            MouseLeftButtonUp += OnUp;
            MouseLeave += (_, _) => _dragging = false;
        }

        private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

        public void SetData(LocalMapService.MapTileArchive? archive, Dictionary<string, Color> colors, HashSet<string> completed)
        {
            _archive = archive;
            _colors = colors;
            _completed = completed;
            InvalidateVisual();
        }

        public void SetPlaces(List<LocalMapService.MapPlace> places, string? selectedKey)
        {
            _places = places;
            _selectedKey = selectedKey;
            InvalidateVisual();
        }

        public void ResetView()
        {
            _centerX = 0;
            _centerY = 0;
            _metresPerPixel = 28.0;
            InvalidateVisual();
        }

        public void ZoomBy(double factor)
        {
            _metresPerPixel = Math.Clamp(_metresPerPixel / factor, 0.35, 64.0);
            InvalidateVisual();
        }

        public void FocusPlace(LocalMapService.MapPlace place)
        {
            _centerX = place.X;
            _centerY = place.Y;
            _selectedKey = place.Key;
            if (_metresPerPixel > 4.0) _metresPerPixel = 4.0;
            ClampCenter();
            InvalidateVisual();
        }

        private Point WorldToScreen(double wx, double wy) => new(
            (ActualWidth * 0.5) + (wx - _centerX) / _metresPerPixel,
            (ActualHeight * 0.5) + (_centerY - wy) / _metresPerPixel);

        private (double Wx, double Wy) ScreenToWorld(Point sp) => (
            _centerX + (sp.X - ActualWidth * 0.5) * _metresPerPixel,
            _centerY - (sp.Y - ActualHeight * 0.5) * _metresPerPixel);

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            var pos = e.GetPosition(this);
            var (wxBefore, wyBefore) = ScreenToWorld(pos);
            var factor = e.Delta > 0 ? 1.25 : 1.0 / 1.25;
            _metresPerPixel = Math.Clamp(_metresPerPixel / factor, 0.35, 64.0);
            var (wxAfter, wyAfter) = ScreenToWorld(pos);
            _centerX += wxBefore - wxAfter;
            _centerY += wyBefore - wyAfter;
            ClampCenter();
            InvalidateVisual();
            e.Handled = true;
        }

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            _dragging = true;
            _movedDuringDrag = false;
            _lastDrag = e.GetPosition(this);
            CaptureMouse();
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var pos = e.GetPosition(this);
            var dx = pos.X - _lastDrag.X;
            var dy = pos.Y - _lastDrag.Y;
            if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2) _movedDuringDrag = true;
            _centerX -= dx * _metresPerPixel;
            _centerY += dy * _metresPerPixel;
            ClampCenter();
            _lastDrag = pos;
            InvalidateVisual();
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            ReleaseMouseCapture();
            if (!_movedDuringDrag)
                HitTestPlace(e.GetPosition(this));
        }

        private void ClampCenter()
        {
            _centerX = Math.Clamp(_centerX, -LocalMapService.WorldEdge, LocalMapService.WorldEdge);
            _centerY = Math.Clamp(_centerY, -LocalMapService.WorldEdge, LocalMapService.WorldEdge);
        }

        private void HitTestPlace(Point click)
        {
            const double hitRadiusSq = 10.0 * 10.0;
            LocalMapService.MapPlace? best = null;
            var bestDist = hitRadiusSq;
            foreach (var p in _places)
            {
                var sp = WorldToScreen(p.X, p.Y);
                var dx = sp.X - click.X;
                var dy = sp.Y - click.Y;
                var d = dx * dx + dy * dy;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = p;
                }
            }
            _selectedKey = best?.Key;
            InvalidateVisual();
            PlaceSelected?.Invoke(best);
        }

        private Brush GetPinBrush(string layer)
        {
            var c = _colors.TryGetValue(layer, out var found) ? found : Color.FromRgb(0xFF, 0xD6, 0x0A);
            if (!_brushCache.TryGetValue(c, out var b))
            {
                b = Freeze(new SolidColorBrush(c));
                _brushCache[c] = b;
            }
            return b;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var w = ActualWidth;
            var h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            dc.DrawRectangle(OceanBrush, null, new Rect(0, 0, w, h));

            // Pick best tile zoom level (z = 0..5) matching current metresPerPixel.
            // Prefer equal or higher resolution tiles so the map stays sharp when zoomed in.
            if (_archive != null)
            {
                var z = 0;
                for (var lvl = 0; lvl <= LocalMapService.MaxZoomLevel; lvl++)
                {
                    var mpp = 32.0 / (1 << lvl);
                    if (mpp <= _metresPerPixel) { z = lvl; break; }
                    z = lvl;
                }
                var tileMpp = 32.0 / (1 << z);
                var tileWorld = LocalMapService.TileSize * tileMpp;
                var across = 4 << z;

                var leftWorld = _centerX - w * 0.5 * _metresPerPixel;
                var rightWorld = _centerX + w * 0.5 * _metresPerPixel;
                var topWorld = _centerY + h * 0.5 * _metresPerPixel;
                var bottomWorld = _centerY - h * 0.5 * _metresPerPixel;

                var tx0 = Math.Max(0, (int)Math.Floor((leftWorld + LocalMapService.WorldEdge) / tileWorld));
                var tx1 = Math.Min(across - 1, (int)Math.Floor((rightWorld + LocalMapService.WorldEdge) / tileWorld));
                var ty0 = Math.Max(0, (int)Math.Floor((LocalMapService.WorldEdge - topWorld) / tileWorld));
                var ty1 = Math.Min(across - 1, (int)Math.Floor((LocalMapService.WorldEdge - bottomWorld) / tileWorld));

                for (var ty = ty0; ty <= ty1; ty++)
                {
                    for (var tx = tx0; tx <= tx1; tx++)
                    {
                        var wx = tx * tileWorld - LocalMapService.WorldEdge;
                        var wy = LocalMapService.WorldEdge - ty * tileWorld;
                        var p0 = WorldToScreen(wx, wy);
                        var p1 = WorldToScreen(wx + tileWorld, wy - tileWorld);
                        var x0 = Math.Floor(p0.X);
                        var y0 = Math.Floor(p0.Y);
                        var rect = new Rect(x0, y0, Math.Ceiling(p1.X) - x0, Math.Ceiling(p1.Y) - y0);

                        var (img, flat) = _archive.GetTile(z, tx, ty);
                        if (img != null)
                            dc.DrawImage(img, rect);
                        else
                            dc.DrawRectangle(new SolidColorBrush(flat), null, rect);
                    }
                }
            }

            // Draw only visible pins (real icon sprites when available, otherwise crisp rounded colored badges).
            var useSprites = _archive != null && _archive.IconCount > 0 && _metresPerPixel < 16.0;
            var radius = _metresPerPixel < 3 ? 6.0 : _metresPerPixel < 10 ? 5.0 : 3.8;
            var spriteSize = _metresPerPixel < 3 ? 22.0 : _metresPerPixel < 8 ? 18.0 : 14.0;
            Point? selectedPt = null;
            foreach (var p in _places)
            {
                var sp = WorldToScreen(p.X, p.Y);
                if (sp.X < -16 || sp.Y < -16 || sp.X > w + 16 || sp.Y > h + 16) continue;

                var isDone = _completed.Contains(p.Key);
                var sprite = useSprites ? _archive!.GetIcon(p.IconIndex) : null;
                if (sprite != null)
                {
                    var half = spriteSize * 0.5;
                    var box = new Rect(sp.X - half - 2, sp.Y - half - 2, spriteSize + 4, spriteSize + 4);
                    dc.DrawRoundedRectangle(PinBadgeBg, isDone ? SelectedPen : BadgeBorderPen, box, 5, 5);
                    dc.DrawImage(sprite, new Rect(sp.X - half, sp.Y - half, spriteSize, spriteSize));
                    if (isDone)
                    {
                        var tickCenter = new Point(box.Right - 2, box.Top + 2);
                        dc.DrawEllipse(DoneBrush, PinBorderPen, tickCenter, 5.0, 5.0);
                        dc.DrawLine(CheckPen, new Point(tickCenter.X - 2.3, tickCenter.Y), new Point(tickCenter.X - 0.6, tickCenter.Y + 1.8));
                        dc.DrawLine(CheckPen, new Point(tickCenter.X - 0.6, tickCenter.Y + 1.8), new Point(tickCenter.X + 2.4, tickCenter.Y - 1.9));
                    }
                }
                else
                {
                    var brush = isDone ? DoneBrush : GetPinBrush(p.Layer);
                    dc.DrawEllipse(brush, PinBorderPen, sp, radius, radius);
                }
                if (p.Key == _selectedKey) selectedPt = sp;
            }
            if (selectedPt is { } sel)
                dc.DrawEllipse(null, SelectedPen, sel, (useSprites ? spriteSize * 0.5 + 5 : radius + 4.0), (useSprites ? spriteSize * 0.5 + 5 : radius + 4.0));
        }
    }
}
