using System.Drawing.Drawing2D;
using Microsoft.Win32;
using MutePad.Core;

namespace MutePad;

/// <summary>Tray icon showing the mic and board state, with autostart and quit.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "MutePad";

    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _worker;
    private readonly Dictionary<Color, Icon> _icons = new();
    private readonly Settings _settings = Settings.Load();
    private readonly ToolStripMenuItem _micMenu;
    private volatile CoreAudioMicrophone? _mic;  // created on the worker thread
    private readonly PadRunner _runner;
    private volatile PadOptions _options;        // read by the session on the worker thread
    private readonly ToolStripMenuItem _modeMenu;
    private readonly ToolStripMenuItem _brightnessMenu;
    private readonly ToolStripMenuItem _updateMenu;
    private readonly ToolStripMenuItem _themeMenu;
    private readonly ToolStripMenuItem _rotationMenu;
    private PadStatus? _status;   // UI thread
    private bool _updating;       // UI thread
    private byte[]? _bundled;     // loaded on first use
    private bool _bundledLoaded;

    private static readonly int[] BrightnessSteps = { 5, 10, 20, 30, 40, 60, 80, 100 };

    public TrayContext()
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _options = _settings.ToPadOptions();

        _statusItem = new ToolStripMenuItem("Starting...") { Enabled = false };
        _micMenu = new ToolStripMenuItem("Microphone");
        _micMenu.DropDownItems.Add("(loading)");  // so the submenu arrow shows; filled on open
        _micMenu.DropDownOpening += (_, _) => FillMicMenu();
        _modeMenu = new ToolStripMenuItem("Pad press");
        _modeMenu.DropDownItems.Add("(loading)");
        _modeMenu.DropDownOpening += (_, _) => FillModeMenu();
        _brightnessMenu = new ToolStripMenuItem("Pad brightness");
        _brightnessMenu.DropDownItems.Add("(loading)");
        _brightnessMenu.DropDownOpening += (_, _) => FillBrightnessMenu();
        _themeMenu = new ToolStripMenuItem("Pad theme");
        _themeMenu.DropDownItems.Add("(loading)");
        _themeMenu.DropDownOpening += (_, _) => FillThemeMenu();
        _rotationMenu = new ToolStripMenuItem("Pad orientation");
        _rotationMenu.DropDownItems.Add("(loading)");
        _rotationMenu.DropDownOpening += (_, _) => FillRotationMenu();
        _updateMenu = new ToolStripMenuItem("Update pad firmware");
        _updateMenu.DropDownItems.Add("(loading)");
        _updateMenu.DropDownOpening += (_, _) => FillUpdateMenu();
        _autostartItem = new ToolStripMenuItem("Start with Windows", null, OnToggleAutostart)
        {
            Checked = IsAutostartEnabled(),
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_micMenu);
        menu.Items.Add(_modeMenu);
        menu.Items.Add(_brightnessMenu);
        menu.Items.Add(_themeMenu);
        menu.Items.Add(_rotationMenu);
        menu.Items.Add(_updateMenu);
        menu.Items.Add(_autostartItem);
        menu.Items.Add("Quit", null, (_, _) => Quit());

        _tray = new NotifyIcon
        {
            Icon = IconFor(Color.Gray),
            Text = "MutePad: starting",
            ContextMenuStrip = menu,
            Visible = true,
        };

        var runner = _runner = new PadRunner(
            new PadConnector(new WmiPortFinder(), new SerialTransportFactory(), new SystemClock(), () => _options),
            () => _mic = new CoreAudioMicrophone(_settings.DeviceId));
        runner.StatusChanged += s =>
        {
            AppLog.Write($"status: link={s.Link} port={s.Port ?? "-"} pad=v{s.Pad?.Version.ToString() ?? "-"} fw={s.Pad?.Firmware ?? "-"} mic={s.Mic} device={s.MicName ?? "-"}");
            _ui.Post(_ => Show(s), null);
        };
        runner.LinkLost += ex => AppLog.Write($"link lost: {ex.GetType().Name}: {ex.Message}");
        AppLog.Write($"start {Environment.ProcessPath}");

        _worker = new Thread(() => runner.Run(_cts.Token))
        {
            IsBackground = true,
            Name = "MutePad link",
        };
        _worker.SetApartmentState(ApartmentState.MTA);  // Core Audio COM objects live here
        _worker.Start();

        // Sleep can leave an open COM port handle and Core Audio endpoints stale without any
        // error, so rebuild both around suspend and resume instead of waiting for a failure.
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is not (PowerModes.Suspend or PowerModes.Resume))
        {
            return;
        }
        AppLog.Write($"power: {e.Mode}");
        _mic?.Invalidate();
        _runner.RequestReconnect(e.Mode.ToString().ToLowerInvariant());
    }

    private void Show(PadStatus s)
    {
        _status = s;
        if (_updating)
        {
            return;  // the update's progress owns the tray text until it finishes
        }
        string mic = s.Mic switch
        {
            MicState.Muted => "Muted",
            MicState.Live => "Live",
            _ => s.MicName is null ? "No microphone" : "Microphone not connected",
        };
        string board = s.Link switch
        {
            PadLinkState.Connected => s.Pad?.Firmware is string fw ? $"pad on {s.Port}, fw {fw}" : $"pad on {s.Port}, fw 1.x",
            PadLinkState.Busy => "updating pad",
            _ => "pad not found",
        };

        Color color = s.Mic switch
        {
            MicState.NoDevice => Color.Orange,
            _ when s.Link != PadLinkState.Connected => Color.Gray,
            MicState.Muted => Color.Red,
            _ => Color.LimeGreen,
        };

        _tray.Icon = IconFor(color);
        // NotifyIcon.Text is limited to 127 characters
        string text = $"MutePad: {mic}, {board}";
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _statusItem.Text = s.MicName is null ? $"{mic} | {board}" : $"{mic} ({s.MicName}) | {board}";
    }

    // ---------- pad firmware update ----------

    private void FillUpdateMenu()
    {
        _updateMenu.DropDownItems.Clear();
        if (!_bundledLoaded)
        {
            _bundled = PadUpdater.LoadBundled();
            _bundledLoaded = true;
        }
        string? padFw = _status?.Pad?.Firmware;
        if (_bundled is byte[] bundled)
        {
            string label = $"Install bundled firmware {PadUpdater.AppVersion}";
            if (padFw == PadUpdater.AppVersion)
            {
                label += " (already on the pad)";
            }
            _updateMenu.DropDownItems.Add(new ToolStripMenuItem(label, null,
                (_, _) => StartUpdate(bundled, $"bundled {PadUpdater.AppVersion}"))
            {
                Enabled = !_updating,
            });
        }
        _updateMenu.DropDownItems.Add(new ToolStripMenuItem("From file...", null, (_, _) => UpdateFromFile())
        {
            Enabled = !_updating,
        });
    }

    private void UpdateFromFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose MutePad firmware",
            Filter = "MutePad firmware (mutepad-firmware*.bin)|mutepad-firmware*.bin|All .bin files (*.bin)|*.bin",
        };
        if (dlg.ShowDialog() != DialogResult.OK)
        {
            return;
        }
        byte[] image;
        try
        {
            image = File.ReadAllBytes(dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Couldn't read the file:\n{ex.Message}", "MutePad", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        StartUpdate(image, Path.GetFileName(dlg.FileName));
    }

    private async void StartUpdate(byte[] image, string source)
    {
        if (_updating)
        {
            return;
        }
        try
        {
            EspImage.ValidateMergedEsp32S3(image);
            if (PadUpdater.RefuseReason(_status?.Port, _status?.Pad) is string reason)
            {
                throw new EspFlashException(reason);
            }
        }
        catch (EspFlashException ex)
        {
            MessageBox.Show(ex.Message, "MutePad: can't update the pad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string current = _status?.Pad?.Firmware ?? (_status?.Pad?.Version == 1 ? "1.x" : "unknown");
        var answer = MessageBox.Show(
            $"Update the pad's firmware?\n\n" +
            $"Pad now: {current}\nNew: {source} ({image.Length / 1024} KB)\n\n" +
            "The pad restarts into its bootloader for about half a minute. Don't unplug it until " +
            "the tray says it's done. If anything goes wrong, run the update again: the bootloader " +
            "itself can't be damaged.",
            "MutePad", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
        if (answer != DialogResult.OK)
        {
            return;
        }

        _updating = true;
        _tray.ShowBalloonTip(3000, "MutePad", "Updating the pad's firmware. Don't unplug it.", ToolTipIcon.Info);
        var progress = new Progress<double>(p =>
        {
            _tray.Text = $"MutePad: updating pad {p:P0}";
            _statusItem.Text = $"Updating pad firmware: {p:P0}";
        });
        try
        {
            await _runner.RunExclusiveAsync((port, pad) => PadUpdater.Flash(port, pad, image, progress));
            _tray.ShowBalloonTip(4000, "MutePad", "Pad updated. It reconnects in a few seconds.", ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Write($"pad update failed: {ex.GetType().Name}: {ex.Message}");
            MessageBox.Show(
                $"The update didn't finish:\n{ex.Message}\n\n" +
                "Run the update again; the pad's bootloader can't be damaged. If the pad shows " +
                "nothing, unplug it and plug it back in first.",
                "MutePad: pad update failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _updating = false;
            if (_status is PadStatus s)
            {
                Show(s);
            }
        }
    }

    private void FillMicMenu()
    {
        _micMenu.DropDownItems.Clear();
        string? current = _settings.DeviceId;

        var def = new ToolStripMenuItem("Windows default (communications)", null, (_, _) => SelectMic(null))
        {
            Checked = current is null,
        };
        _micMenu.DropDownItems.Add(def);
        _micMenu.DropDownItems.Add(new ToolStripSeparator());

        bool currentPresent = current is null;
        foreach (var (id, name) in CoreAudioMicrophone.ListCaptureDevices())
        {
            string chosen = id;
            _micMenu.DropDownItems.Add(new ToolStripMenuItem(name, null, (_, _) => SelectMic(chosen))
            {
                Checked = id == current,
            });
            currentPresent |= id == current;
        }
        if (!currentPresent)
        {
            // the saved mic is unplugged or disabled: still show it as the selection
            _micMenu.DropDownItems.Add(new ToolStripMenuItem("Saved microphone (not connected)")
            {
                Checked = true,
                Enabled = false,
            });
        }
    }

    private void FillModeMenu()
    {
        _modeMenu.DropDownItems.Clear();
        AddModeItem("Tap to toggle", PressMode.Toggle);
        AddModeItem("Hold to talk (push-to-talk)", PressMode.HoldToTalk);
    }

    private void AddModeItem(string text, PressMode mode)
    {
        _modeMenu.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) =>
        {
            _settings.PressMode = mode;
            ApplySettings($"press mode: {mode}");
        })
        {
            Checked = _settings.PressMode == mode,
        });
    }

    private void FillBrightnessMenu()
    {
        _brightnessMenu.DropDownItems.Clear();
        AddBrightnessSubmenu("Live", () => _settings.BrightnessLive, v => _settings.BrightnessLive = v);
        AddBrightnessSubmenu("Muted", () => _settings.BrightnessMuted, v => _settings.BrightnessMuted = v);
        AddBrightnessSubmenu("No host / no mic", () => _settings.BrightnessNoHost, v => _settings.BrightnessNoHost = v);
    }

    private void AddBrightnessSubmenu(string state, Func<int> get, Action<int> set)
    {
        int current = get();
        var sub = new ToolStripMenuItem($"{state} ({current}%)");
        foreach (int step in BrightnessSteps.Union(new[] { current }).Order())
        {
            int value = step;
            sub.DropDownItems.Add(new ToolStripMenuItem($"{value}%", null, (_, _) =>
            {
                set(value);
                ApplySettings($"brightness {state}: {value}%");
            })
            {
                Checked = value == current,
            });
        }
        _brightnessMenu.DropDownItems.Add(sub);
    }

    /// <summary>v3 settings need 3.0 pad firmware; say so in the menu instead of failing silently.</summary>
    private string V3Note => _status?.Pad is { Version: < 3 } ? " (needs pad firmware 3.0)" : "";

    private void FillThemeMenu()
    {
        _themeMenu.DropDownItems.Clear();
        string current = PadTheme.ByName(_settings.Theme).Name;
        foreach (PadTheme theme in PadTheme.BuiltIn)
        {
            string name = theme.Name;
            _themeMenu.DropDownItems.Add(new ToolStripMenuItem(name + (name == current ? V3Note : ""), null, (_, _) =>
            {
                _settings.Theme = name;
                ApplySettings($"theme: {name}");
            })
            {
                Checked = name == current,
            });
        }
    }

    private void FillRotationMenu()
    {
        _rotationMenu.DropDownItems.Clear();
        string[] labels = { "Normal", "Rotated 90° clockwise", "Upside down", "Rotated 90° anticlockwise" };
        int current = ((_settings.Rotation % 4) + 4) % 4;
        for (int i = 0; i < 4; i++)
        {
            int turns = i;
            _rotationMenu.DropDownItems.Add(new ToolStripMenuItem(labels[i] + (i == current ? V3Note : ""), null, (_, _) =>
            {
                _settings.Rotation = turns;
                ApplySettings($"rotation: {turns * 90} degrees");
            })
            {
                Checked = i == current,
            });
        }
    }

    private void ApplySettings(string what)
    {
        _settings.Save();
        _options = _settings.ToPadOptions();
        _runner.Nudge();  // the session sends changed B lines on its next pass
        AppLog.Write($"setting changed: {what}");
    }

    private void SelectMic(string? id)
    {
        _settings.DeviceId = id;
        _settings.Save();
        CoreAudioMicrophone? mic = _mic;
        if (mic is not null)
        {
            mic.TargetId = id;
        }
        AppLog.Write($"microphone selected: {id ?? "Windows default (communications)"}");
    }

    private Icon IconFor(Color color)
    {
        if (_icons.TryGetValue(color, out var cached))
        {
            return cached;
        }
        var size = SystemInformation.SmallIconSize;
        using var bmp = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(color);
            using var pen = new Pen(Color.FromArgb(160, 0, 0, 0), 1);
            g.FillEllipse(brush, 1, 1, size.Width - 3, size.Height - 3);
            g.DrawEllipse(pen, 1, 1, size.Width - 3, size.Height - 3);
        }
        var icon = (Icon)Icon.FromHandle(bmp.GetHicon()).Clone();
        _icons[color] = icon;
        return icon;
    }

    private static bool IsAutostartEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
        return key?.GetValue(RunValueName) is string;
    }

    private void OnToggleAutostart(object? sender, EventArgs e)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
        if (_autostartItem.Checked)
        {
            key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
        else
        {
            key.SetValue(RunValueName, $"\"{Environment.ProcessPath}\"");
        }
        _autostartItem.Checked = IsAutostartEnabled();
    }

    private void Quit()
    {
        _cts.Cancel();
        _worker.Join(TimeSpan.FromSeconds(2));
        _tray.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;  // static event: must unhook
            _tray.Dispose();
            foreach (var icon in _icons.Values)
            {
                icon.Dispose();
            }
            _cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
