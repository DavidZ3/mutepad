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
        string mic = s.Mic switch
        {
            MicState.Muted => "Muted",
            MicState.Live => "Live",
            _ => s.MicName is null ? "No microphone" : "Microphone not connected",
        };
        string board = s.Link != PadLinkState.Connected
            ? "pad not found"
            : s.Pad?.Firmware is string fw ? $"pad on {s.Port}, fw {fw}" : $"pad on {s.Port}, fw 1.x";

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
