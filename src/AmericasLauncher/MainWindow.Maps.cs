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
    private bool _mapPhotosDownloading;
    private readonly HashSet<string> _mapEnabledLayers = new(StringComparer.Ordinal);
    private List<LocalMapService.MapPlace> _mapVisiblePlaces = [];
    private LocalMapService.MapPlace? _mapSelectedPlace;
    private LeonidaMapCanvas? _mapCanvas;
    private bool _mapDownloading;
    private bool _mapInitialized;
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
        if (!_mapInitialized)
            _ = LoadMapsDataAsync();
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
            RefreshMapsPhotosButton();
            _mapDb = LocalMapService.LoadDatabase(_config.Language);
            _mapEnabledLayers.Clear();
            foreach (var layer in _mapDb.Layers)
                _mapEnabledLayers.Add(layer.Name);

            BuildMapLayerFilters();
            _mapCanvas?.SetData(_mapArchive, _mapDb.LayerColors, _mapDb.Completed);
            ApplyMapFilters();
            UpdateMapProgress();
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
        MapsDownloadStatus.Text = "Starting download (~19 MB)...";
        _mapCts = new CancellationTokenSource();

        try
        {
            var progress = new Progress<(double Fraction, string Status)>(p =>
            {
                MapsDownloadProgress.Value = p.Fraction * 100.0;
                MapsDownloadStatus.Text = p.Status;
            });
            await LocalMapService.DownloadAsync(progress, _mapCts.Token);
            MapsDownloadStatus.Text = "Map data downloaded.";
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
                "Remove downloaded offline map data (~19 MB)? Your completion checklist progress will also be deleted.",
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
        foreach (var exp in MapsLayersPanel.Children.OfType<Expander>())
            if (exp.Content is StackPanel inner)
                foreach (var cb in inner.Children.OfType<CheckBox>())
                    yield return cb;
    }

    private void BuildMapLayerFilters()
    {
        MapsLayersPanel.Children.Clear();
        if (_mapDb == null) return;

        foreach (var grp in _mapDb.Layers.GroupBy(l => l.Group).OrderBy(g => g.Key))
        {
            var inner = new StackPanel { Margin = new Thickness(4, 2, 0, 4) };
            foreach (var layer in grp)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Border
                {
                    Width = 9,
                    Height = 9,
                    CornerRadius = new CornerRadius(5),
                    Background = new SolidColorBrush(layer.Accent),
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(new TextBlock
                {
                    Text = $"{layer.Name} ({layer.Count})",
                    FontSize = 11.5,
                    Foreground = ThemeBrushes.Get("Text.Body"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 158,
                    VerticalAlignment = VerticalAlignment.Center,
                });

                var cb = new CheckBox
                {
                    Content = row,
                    IsChecked = true,
                    Tag = layer.Name,
                    Margin = new Thickness(0, 0, 0, 4),
                    ToolTip = $"{layer.Group} — {layer.Name}",
                };
                cb.Checked += (_, _) => { _mapEnabledLayers.Add(layer.Name); ApplyMapFilters(); };
                cb.Unchecked += (_, _) => { _mapEnabledLayers.Remove(layer.Name); ApplyMapFilters(); };
                inner.Children.Add(cb);
            }

            var groupHeader = new TextBlock
            {
                Text = $"{grp.Key} ({grp.Sum(l => l.Count)})",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeBrushes.Get("Text.Secondary"),
            };
            var exp = new Expander
            {
                Header = groupHeader,
                Content = inner,
                IsExpanded = true,
                Margin = new Thickness(0, 0, 0, 6),
            };
            MapsLayersPanel.Children.Add(exp);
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
                                new TextBlock { Text = $"{place.Group} · {place.Layer}", FontSize = 10, Foreground = ThemeBrushes.Get("Text.Muted"), TextTrimming = TextTrimming.CharacterEllipsis },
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
            var added = LocalMapService.ImportCompleted(dlg.FileName, _mapDb.Completed, valid);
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
        MapsDetailCategory.Text = $"{place.Group} · {place.Layer}";
        MapsDetailDesc.Text = string.IsNullOrWhiteSpace(place.Description) ? "No description available." : place.Description;
        MapsDetailCoords.Text = $"X: {place.X:0.0}  ·  Y: {place.Y:0.0}  ·  Z: {place.Z:0.0}";

        if (!string.IsNullOrWhiteSpace(place.SafeCode))
        {
            MapsDetailCodeBox.Visibility = Visibility.Visible;
            MapsDetailCode.Text = $"Code: {place.SafeCode}" + (string.IsNullOrWhiteSpace(place.CodeClue) ? "" : $"\n{place.CodeClue}");
        }
        else
        {
            MapsDetailCodeBox.Visibility = Visibility.Collapsed;
        }

        MapsDetailDoneCheck.IsChecked = _mapDb?.Completed.Contains(place.Key) == true;

        if (MapsDetailPhoto != null)
        {
            var bmp = _mapPhotos != null && place.PhotoIndices.Length > 0
                ? _mapPhotos.GetPhoto(place.PhotoIndices[0])
                : null;
            if (bmp != null)
            {
                MapsDetailPhoto.Source = bmp;
                MapsDetailPhoto.Visibility = Visibility.Visible;
            }
            else
            {
                MapsDetailPhoto.Source = null;
                MapsDetailPhoto.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void RefreshMapsPhotosButton()
    {
        if (MapsPhotosButton == null) return;
        if (_mapPhotosDownloading)
        {
            MapsPhotosButton.IsEnabled = false;
            return;
        }
        MapsPhotosButton.IsEnabled = true;
        MapsPhotosButton.Content = LocalMapService.HasPhotoPack
            ? $"Photos ready ({_mapPhotos?.PhotoCount ?? 0:N0})"
            : "Download photos (~680 MB)";
    }

    private async void MapsDownloadPhotos_Click(object sender, RoutedEventArgs e)
    {
        if (_mapPhotosDownloading) return;
        if (LocalMapService.HasPhotoPack)
        {
            LocBox.Show($"Photo pack is already downloaded ({_mapPhotos?.PhotoCount ?? 0:N0} photos).\n{LocalMapService.PhotoPackPath}",
                "Maps - Photos", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (LocBox.Show(
                "Download the optional photo pack (v5.0.0 JPEG format, ~680 MB, 8,200+ place photos)?\n\n" +
                "Saved to %LOCALAPPDATA%\\AmericasLauncher\\maps\\local_achievements.pak",
                "Maps - Photo Pack", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
            return;

        _mapPhotosDownloading = true;
        MapsPhotosButton.IsEnabled = false;
        MapsPhotosProgress.Visibility = Visibility.Visible;
        MapsPhotosProgress.Value = 0;
        try
        {
            var progress = new Progress<(double Fraction, string Status)>(p =>
            {
                MapsPhotosProgress.Value = p.Fraction * 100.0;
                MapsPhotosButton.Content = p.Status;
            });
            await LocalMapService.DownloadPhotoPackAsync(progress);
            _mapPhotos?.Dispose();
            _mapPhotos = LocalMapService.PhotoPackArchive.Open(LocalMapService.PhotoPackPath);
            if (_mapSelectedPlace != null) OnMapPlaceSelected(_mapSelectedPlace);
        }
        catch (Exception ex)
        {
            LocBox.Show("Photo pack download failed: " + ex.Message, "Maps - Photos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _mapPhotosDownloading = false;
            MapsPhotosProgress.Visibility = Visibility.Collapsed;
            RefreshMapsPhotosButton();
        }
    }

    private void MapsDetailDone_Changed(object sender, RoutedEventArgs e)
    {
        if (_mapDb == null || _mapSelectedPlace == null) return;
        var isDone = MapsDetailDoneCheck.IsChecked == true;
        if (isDone) _mapDb.Completed.Add(_mapSelectedPlace.Key);
        else _mapDb.Completed.Remove(_mapSelectedPlace.Key);
        LocalMapService.SaveCompleted(_mapDb.Completed);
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
        MapsProgressText.Text = $"{done:N0} / {total:N0} ({pct:0.0}%)";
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
        private static readonly Brush DoneBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x30, 0xD1, 0x58)));
        private static readonly Pen PinBorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(200, 10, 10, 14)), 1.0));
        private static readonly Pen SelectedPen = Freeze(new Pen(Brushes.White, 2.2));
        private readonly Dictionary<Color, Brush> _brushCache = new();

        public event Action<LocalMapService.MapPlace?>? PlaceSelected;

        public LeonidaMapCanvas()
        {
            Cursor = Cursors.Hand;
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

            // Pick best tile zoom level (z = 0..4) matching current metresPerPixel.
            if (_archive != null)
            {
                var z = 0;
                for (var lvl = 0; lvl <= LocalMapService.MaxZoomLevel; lvl++)
                {
                    var mpp = 32.0 / (1 << lvl);
                    if (mpp <= _metresPerPixel * 1.15) { z = lvl; break; }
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
                        var rect = new Rect(p0.X, p0.Y, Math.Ceiling(p1.X - p0.X) + 0.5, Math.Ceiling(p1.Y - p0.Y) + 0.5);

                        var (img, flat) = _archive.GetTile(z, tx, ty);
                        if (img != null)
                            dc.DrawImage(img, rect);
                        else
                            dc.DrawRectangle(new SolidColorBrush(flat), null, rect);
                    }
                }
            }

            // Draw only visible pins.
            var radius = _metresPerPixel < 3 ? 5.5 : _metresPerPixel < 10 ? 4.5 : 3.5;
            Point? selectedPt = null;
            foreach (var p in _places)
            {
                var sp = WorldToScreen(p.X, p.Y);
                if (sp.X < -10 || sp.Y < -10 || sp.X > w + 10 || sp.Y > h + 10) continue;

                var isDone = _completed.Contains(p.Key);
                var brush = isDone ? DoneBrush : GetPinBrush(p.Layer);
                dc.DrawEllipse(brush, PinBorderPen, sp, radius, radius);
                if (p.Key == _selectedKey) selectedPt = sp;
            }
            if (selectedPt is { } sel)
                dc.DrawEllipse(null, SelectedPen, sel, radius + 3.5, radius + 3.5);
        }
    }
}
