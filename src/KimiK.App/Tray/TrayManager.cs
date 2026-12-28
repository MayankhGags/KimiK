using System.Drawing;
using System.Windows.Forms;
using KimiK.Core.Models;

namespace KimiK.App.Tray;

public sealed class TrayManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _wallpaperToggle;
    private readonly Dictionary<VinylScene, ToolStripMenuItem> _sceneItems = new();

    public event Action? OpenRequested;
    public event Action? ToggleWallpaperRequested;
    public event Action<VinylScene>? SceneSelected;
    public event Action? ExitRequested;

    public TrayManager(bool wallpaperEnabled, VinylScene activeScene)
    {
        _menu = new ContextMenuStrip();
        _menu.Items.Add("Open KimiK", null, (_, _) => OpenRequested?.Invoke());
        _wallpaperToggle = new ToolStripMenuItem("Live Desktop Wallpaper", null, (_, _) => ToggleWallpaperRequested?.Invoke())
        {
            Checked = wallpaperEnabled
        };
        _menu.Items.Add(_wallpaperToggle);
        _menu.Items.Add(new ToolStripSeparator());

        var sceneMenu = new ToolStripMenuItem("Scene");
        foreach (var (scene, label) in new[]
        {
            (VinylScene.Hygge, "Hygge"),
            (VinylScene.AfterHours, "After Hours"),
            (VinylScene.ListeningRoom, "Listening Room"),
            (VinylScene.Turntable, "Turntable")
        })
        {
            var item = new ToolStripMenuItem(label, null, (_, _) => SceneSelected?.Invoke(scene))
            {
                Checked = scene == activeScene
            };
            _sceneItems[scene] = item;
            sceneMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(sceneMenu);

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("Exit KimiK", null, (_, _) => ExitRequested?.Invoke());

        _notifyIcon = new NotifyIcon
        {
            Text = "KimiK",
            Icon = LoadAppIcon(),
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void UpdateState(bool wallpaperEnabled, VinylScene activeScene)
    {
        _wallpaperToggle.Checked = wallpaperEnabled;
        foreach (var (scene, item) in _sceneItems)
            item.Checked = scene == activeScene;
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/kimik.ico");
            var streamInfo = System.Windows.Application.GetResourceStream(uri);
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                return new Icon(stream);
            }
        }
        catch { }

        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
