using Avalonia.Controls;
using Avalonia.Platform.Storage;
using VRCVideoCacher.ViewModels;

namespace VRCVideoCacher.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is not SettingsViewModel vm)
            return;
        vm.PickExecutable = async tool =>
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage == null)
                return null;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"Select {tool}",
                AllowMultiple = false,
            });
            return files.Count > 0 ? files[0].TryGetLocalPath() : null;
        };
    }
}
