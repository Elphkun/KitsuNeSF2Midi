using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

// The 11.x drag-and-drop API still works; DataTransfer replaces it in Avalonia 12.
#pragma warning disable CS0618

namespace NsfToMidi.Gui;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = ViewModel;
        Roll.ColorOf = ViewModel.ColorOf;
        ViewModel.Channels.CollectionChanged += (_, e) =>
        {
            foreach (ChannelRow row in e.NewItems ?? Array.Empty<ChannelRow>())
                row.PropertyChanged += ChannelVisibilityChanged;
            UpdateHidden();
        };
        // The step box's arrows: 0.5 frames, 0.01 with Ctrl, 0.001 with Shift. The increment is
        // set from the modifier keys just before a click or arrow key reaches the box.
        StepBox.AddHandler(PointerPressedEvent, (_, e) => SetStepIncrement(e.KeyModifiers), RoutingStrategies.Tunnel, true);
        StepBox.AddHandler(PointerWheelChangedEvent, (_, e) => SetStepIncrement(e.KeyModifiers), RoutingStrategies.Tunnel, true);
        StepBox.AddHandler(KeyDownEvent, (_, e) => SetStepIncrement(e.KeyModifiers), RoutingStrategies.Tunnel, true);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None);
    }

    private void SetStepIncrement(KeyModifiers mods) =>
        StepBox.Increment = mods.HasFlag(KeyModifiers.Shift) ? 0.001m : mods.HasFlag(KeyModifiers.Control) ? 0.01m : 0.5m;

    // Channels left out of both outputs are hidden from the preview.
    private void ChannelVisibilityChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ChannelRow.InMidi) or nameof(ChannelRow.InSheet)) UpdateHidden();
    }

    private void UpdateHidden() =>
        Roll.Hidden = ViewModel.Channels.Where(c => !c.InSheet && !c.InMidi).Select(c => c.Name).ToHashSet();

    private async void OnOpen(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open NSF",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("NES Sound Format") { Patterns = new[] { "*.nsf" } }, FilePickerFileTypes.All },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is string path) ViewModel.Open(path);
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var file = e.Data.GetFiles()?.FirstOrDefault();
        if (file?.TryGetLocalPath() is string path) ViewModel.Open(path);
    }

    private async void OnBrowse(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Save to", AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is string path) ViewModel.OutputFolder = path;
    }

    private void OnAutoGrid(object? sender, RoutedEventArgs e) => ViewModel.ResetGrid();

    private void OnAll(object? sender, RoutedEventArgs e) => ViewModel.SelectAll(true);
    private void OnNone(object? sender, RoutedEventArgs e) => ViewModel.SelectAll(false);

    private async void OnExport(object? sender, RoutedEventArgs e)
    {
        // While exporting, the same button cancels.
        if (ViewModel.Exporting) ViewModel.CancelExport();
        else await ViewModel.ExportAsync();
    }

    private void OnOpenScore(object? sender, RoutedEventArgs e) => Launch(ViewModel.WriteTempScore());
    private async void OnListen(object? sender, RoutedEventArgs e) => await ViewModel.ListenAsync();

    private void Launch(string? path)
    {
        if (path == null) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { ViewModel.Status = $"Couldn't open {Path.GetFileName(path)}: {ex.Message}"; }
    }
}
