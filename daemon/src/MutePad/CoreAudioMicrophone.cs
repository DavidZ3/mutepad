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
/// Create and use it on one MTA thread (the runner thread); <see cref="TargetId"/> may be
/// set from any thread.
/// </summary>
internal sealed class CoreAudioMicrophone : IMicrophone, IMMNotificationClient, IDisposable
{
    private const DataFlow Flow = DataFlow.Capture;
    private const Role DeviceRole = Role.Communications;

    private readonly MMDeviceEnumerator _enumerator = new();
    private MMDevice? _device;
    private volatile bool _stale = true;  // set from Core Audio's notification threads
    private volatile string? _targetId;

    public CoreAudioMicrophone(string? targetId)
    {
        _targetId = targetId;
        _enumerator.RegisterEndpointNotificationCallback(this);
    }

    /// <summary>Endpoint ID to control, or null for the Windows default communications mic.</summary>
    public string? TargetId
    {
        get => _targetId;
        set
        {
            _targetId = value;
            _stale = true;
        }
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

    public string? DeviceName
    {
        get
        {
            try
            {
                return Device?.FriendlyName;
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
                _device?.Dispose();
                _device = null;
                try
                {
                    string? target = _targetId;
                    if (target is null)
                    {
                        if (_enumerator.HasDefaultAudioEndpoint(Flow, DeviceRole))
                        {
                            _device = _enumerator.GetDefaultAudioEndpoint(Flow, DeviceRole);
                        }
                    }
                    else
                    {
                        MMDevice d = _enumerator.GetDevice(target);
                        if (d.State == DeviceState.Active && d.DataFlow == Flow)
                        {
                            _device = d;
                        }
                        else
                        {
                            d.Dispose();
                        }
                    }
                }
                catch (COMException)
                {
                    _device = null;  // unknown ID (device uninstalled) or transient failure
                }
            }
            return _device;
        }
    }

    // IMMNotificationClient: called on Core Audio threads; only flag for re-resolve.
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId)
    {
        if (flow == Flow)
        {
            _stale = true;
        }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _stale = true;

    public void OnDeviceAdded(string pwstrDeviceId) => _stale = true;

    public void OnDeviceRemoved(string deviceId) => _stale = true;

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
        _device?.Dispose();
        _enumerator.Dispose();
    }
}
