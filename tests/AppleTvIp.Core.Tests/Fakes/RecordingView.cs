using AppleTvIp.Core.Controller;

namespace AppleTvIp.Core.Tests.Fakes;

/// <summary>Keeps the last value of each controller output, plus every status text in order.</summary>
public sealed class RecordingView : IControllerView
{
    private readonly object _lock = new();
    private readonly List<string> _statusHistory = new();
    private volatile bool _connected;

    public StatusCode StatusCode { get; private set; } = (StatusCode)(-1);
    public string StatusText { get; private set; }
    public bool IsConnected => _connected;
    public string DeviceNameShown { get; private set; }
    public string CredentialsShown { get; private set; }
    public bool PinNeededShown { get; private set; }
    public MediaFlags AvailabilityShown { get; private set; }
    public bool KeyboardActive { get; private set; }
    public string KeyboardText { get; private set; }
    public Dictionary<int, string> AppSlots { get; } = new();
    public IReadOnlyList<string> InstalledAppsShown { get; private set; }

    /// <summary>Called by a test to simulate a view that throws (for example a broken SIMPL+ glue layer).</summary>
    public Action<bool> OnConnected { get; set; }

    /// <summary>Called after each status is recorded (a test may throw from it).</summary>
    public Action<StatusCode, string> OnStatus { get; set; }

    public List<string> StatusHistory
    {
        get { lock (_lock) return new List<string>(_statusHistory); }
    }

    public void Status(StatusCode code, string text)
    {
        lock (_lock)
        {
            StatusCode = code;
            StatusText = text;
            _statusHistory.Add(text);
        }
        OnStatus?.Invoke(code, text);
    }

    public void Connected(bool on)
    {
        _connected = on;
        OnConnected?.Invoke(on);
    }

    public void DeviceName(string name) => DeviceNameShown = name;

    public void Credentials(string text) => CredentialsShown = text;

    public void PinNeeded(bool on) => PinNeededShown = on;

    public void Availability(MediaFlags flags) => AvailabilityShown = flags;

    public void Keyboard(bool active, string text)
    {
        KeyboardActive = active;
        if (text != null)
        {
            KeyboardText = text;
        }
    }

    public void AppSlot(int slot, string name) => AppSlots[slot] = name;

    public void InstalledApps(IReadOnlyList<string> names) => InstalledAppsShown = names;
}
