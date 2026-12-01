using System.Runtime.InteropServices;
using MutePad.Core;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace MutePad;

/// <summary>
/// Mute state of one capture endpoint: a specific device chosen by ID, or (when the target
/// is null) the default *communications* capture endpoint. The endpoint is re-resolved
/// whenever Windows reports a device change or the target changes. A chosen device that is
/// missing or disabled counts as no device, so the pad never silently controls another mic.
///
/// <see cref="Changed"/> fires from Core Audio's own threads on any mute/volume change of the
/// endpoint and on device changes, so the daemon reacts at once instead of polling.
/// Create and use it on one MTA thread (the runner thread); <see cref="TargetId"/> and
/// <see cref="Invalidate"/> may be called from any thread.
/// </summary>
internal sealed class CoreAudioMicrophone : IMicrophone, IMMNotificationClient, IDisposable
{
    private const DataFlow Flow = DataFlow.Capture;
    private const Role DeviceRole = Role.Communications;

    private readonly MMDeviceEnumerator _enumerator = new();
    private MMDevice? _device;
    private string? _name;  // name of the target, kept even while it is unplugged
    private volatile bool _stale = true;  // set from Core Audio's notification threads
    private volatile string? _targetId;

    public CoreAudioMicrophone(string? targetId)
    {
        _targetId = targetId;
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    public event Action? Changed;

    /// <summary>Endpoint ID to control, or null for the Windows default communications mic.</summary>
    public string? TargetId
    {
        get => _targetId;
        set
        {
            _targetId = value;
            Invalidate();
        }
    }

    /// <summary>Re-resolve the endpoint on next use (e.g. after resume) and wake listeners.</summary>
    public void Invalidate()
    {
        _stale = true;
        Changed?.Invoke();
    }

    /// <summary>Active capture endpoints as (ID, friendly name). Usable from any thread.</summary>
    public static IReadOnlyList<(string Id, string Name)> ListCaptureDevices()
    {
        var list = new List<(string, string)>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (MMDevice d in enumerator.EnumerateAudioEndPoints(Flow, DeviceState.Active))
            {
                using (d)
                {
                    list.Add((d.ID, d.FriendlyName));
                }
            }
        }
        catch (COMException)
        {
        }
        return list;
    }

    public bool? IsMuted
    {
        get
        {
            try
            {
                return Device?.AudioEndpointVolume.Mute;
            }
            catch (COMException)
            {
                _stale = true;  // device went away between resolve and use
                return null;
            }
        }
    }

    /// <summary>
    /// Name of the target mic. For a chosen mic this stays set while it is unplugged or
    /// disabled (Windows keeps the name), so the pad can say which mic is missing.
    /// </summary>
    public string? DeviceName
    {
        get
        {
            _ = Device;  // resolve if stale
            return _name;
        }
    }

    public float? PeakLevel
    {
        get
        {
            try
            {
                return Device?.AudioMeterInformation.MasterPeakValue;
            }
            catch (COMException)
            {
                _stale = true;
                return null;
            }
        }
    }

    public float PeakGain
    {
        get
        {
            try
            {
                AudioEndpointVolume? volume = Device?.AudioEndpointVolume;
                if (volume is null || volume.HardwareSupport.HasFlag(EEndpointHardwareSupport.Volume))
                {
                    return 1f;  // scaled before the converter: full scale is still 1
                }
                return (float)Math.Pow(10, volume.MasterVolumeLevel / 20.0);  // dB to linear
            }
            catch (COMException)
            {
                _stale = true;
                return 1f;
            }
        }
    }

    public int? VolumePercent
    {
        get
        {
            try
            {
                float? scalar = Device?.AudioEndpointVolume.MasterVolumeLevelScalar;
                return scalar is float s ? (int)Math.Round(Math.Clamp(s, 0f, 1f) * 100f) : null;
            }
            catch (COMException)
            {
                _stale = true;
                return null;
            }
        }
    }

    public void SetMuted(bool muted)
    {
        try
        {
            MMDevice? device = Device;
            if (device is not null)
            {
                device.AudioEndpointVolume.Mute = muted;
            }
        }
        catch (COMException)
        {
            _stale = true;
        }
    }

    private MMDevice? Device
    {
        get
        {
            if (_stale)
            {
                _stale = false;
                ReleaseDevice();
                try
                {
                    string? target = _targetId;
                    if (target is null)
                    {
                        if (_enumerator.HasDefaultAudioEndpoint(Flow, DeviceRole))
                        {
                            _device = _enumerator.GetDefaultAudioEndpoint(Flow, DeviceRole);
                            _name = _device.FriendlyName;
                        }
                    }
                    else
                    {
                        MMDevice d = _enumerator.GetDevice(target);
                        _name = TryGetName(d);
                        if (d.State == DeviceState.Active && d.DataFlow == Flow)
                        {
                            _device = d;
                        }
                        else
                        {
                            d.Dispose();
                        }
                    }
                    if (_device is not null)
                    {
                        // fires on Core Audio's thread for mute and volume changes on this endpoint
                        _device.AudioEndpointVolume.OnVolumeNotification += OnVolumeNotification;
                    }
                }
                catch (COMException)
                {
                    ReleaseDevice();  // unknown ID (device uninstalled) or transient failure
                }
            }
            return _device;
        }
    }

    private void ReleaseDevice()
    {
        if (_device is not null)
        {
            try
            {
                _device.AudioEndpointVolume.OnVolumeNotification -= OnVolumeNotification;
            }
            catch (COMException)
            {
            }
            _device.Dispose();
            _device = null;
        }
        _name = null;
    }

    private void OnVolumeNotification(AudioVolumeNotificationData data) => Changed?.Invoke();

    private static string? TryGetName(MMDevice d)
    {
        try
        {
            return d.FriendlyName;
        }
        catch (COMException)
        {
            return null;  // property store unavailable for this device state
        }
    }

    // IMMNotificationClient: called on Core Audio threads; flag for re-resolve and wake.
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == Flow)
        {
            Invalidate();
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => Invalidate();

    public void OnDeviceAdded(string pwstrDeviceId) => Invalidate();

    public void OnDeviceRemoved(string deviceId) => Invalidate();

    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
    }

    public void Dispose()
    {
        try
        {
            _enumerator.UnregisterEndpointNotificationCallback(this);
        }
        catch (COMException)
        {
        }
        ReleaseDevice();
        _enumerator.Dispose();
    }
}
