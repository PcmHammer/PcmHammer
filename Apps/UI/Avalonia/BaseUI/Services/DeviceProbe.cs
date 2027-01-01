using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace PcmSuite.Base.UI.Services;

/// <summary>A serial port to offer in the device picker. Shown by its name; the port name is what a connection opens.</summary>
public sealed record DevicePort(string? PortName, string? Name)
{
    public override string ToString() => Name ?? PortName ?? string.Empty;
}

/// <summary>What the picker asks a probe to open: a serial port (with a device type, or null to auto-detect) or a J2534 device.</summary>
public sealed record DeviceProbeTarget(bool Serial, string? PortName, string? SerialType, string? J2534Device);

public enum ProbeStatus
{
    /// <summary>Found, or opened and initialized.</summary>
    Ok,

    /// <summary>The scan finished and nothing compatible answered.</summary>
    NotFound,

    /// <summary>Opening or scanning the port took too long.</summary>
    TimedOut,

    /// <summary>The device opened but did not finish initializing in time.</summary>
    TestTimedOut,

    /// <summary>No device could be created for the choice.</summary>
    CouldNotCreate,

    /// <summary>The device opened but did not initialize.</summary>
    Failed,

    /// <summary>Something threw; <see cref="ProbeResult.Message"/> says what.</summary>
    Error,
}

public sealed record ProbeResult(ProbeStatus Status, string? DeviceType = null, string? Message = null);

/// <summary>
/// What the device picker needs from a module's device layer. The picker (in the Base) draws the choices and reports what
/// happened; the module (the Logger today, the Hammer later) owns the device types, opens the port, and releases it again.
/// </summary>
public interface IDeviceProbe
{
    /// <summary>The serial device types to offer, not counting Auto-detect.</summary>
    IReadOnlyList<string> SerialDeviceTypes { get; }

    /// <summary>The serial device types for a second (auxiliary) bus; the first is the default.</summary>
    IReadOnlyList<string> AuxiliaryDeviceTypes { get; }

    /// <summary>Where the recommended interface can be bought, or null for no link.</summary>
    string? PurchaseUrl { get; }

    /// <summary>Scans a serial port for a compatible device and releases the port again.</summary>
    Task<ProbeResult> AutoDetectAsync(string portName);

    /// <summary>
    /// Opens the target and runs its initialization, so a bad choice shows up before Connect, then releases it.
    /// <paramref name="status"/> is told what the test is doing.
    /// </summary>
    Task<ProbeResult> TestAsync(DeviceProbeTarget target, Action<string> status);
}
