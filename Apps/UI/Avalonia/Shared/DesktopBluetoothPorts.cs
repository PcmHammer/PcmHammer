// SPDX-License-Identifier: GPL-3.0-only
// Desktop (non-Android) native Bluetooth integration for the Avalonia apps, shared by PcmHammer and
// PcmLogger. Android already reaches a paired adapter directly over an RFCOMM socket
// (Platforms/Android/BluetoothSerialPort.Android.cs); on desktop a paired Bluetooth SPP device is
// otherwise only reachable through the two virtual COM ports Windows synthesizes for it (one per
// channel direction), which are the "stale Bluetooth COM port" ports PortDiscovery and StandardPort
// already work around. This class also lists paired OBDX and OBDLink adapters natively, via BluetoothLib
// (the same library the Uno client used). The virtual COM ports stay in the list: they are the only way
// to reach any other or renamed Bluetooth adapter, and some users already have one saved.
#if !ANDROID
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using InTheHand.Net.Sockets;

namespace PcmHacking;

public static class DesktopBluetoothPorts
{
    // Marks a native entry's embedded connect address, independent of the address's own format: Android
    // renders a Bluetooth address with colons ("AA:BB:CC:DD:EE:FF"), but InTheHand.Net.Bluetooth's
    // BluetoothAddress.ToString() renders it as plain hex with no separators ("AABBCCDDEEFF"), so the
    // address cannot be told apart from the device name by shape alone - it has to be anchored instead.
    private const string BluetoothSuffix = " [Bluetooth]";
    private static readonly Regex AddressPattern =
        new(@"\(([^()]+)\)\s*\[Bluetooth\]$", RegexOptions.Compiled);

    /// <summary>
    /// The plain COM-port list, plus one native entry per paired adapter BluetoothLib recognises
    /// (OBDX/OBDLink). Selecting a native entry connects over RFCOMM directly via CreateSerialDevice/
    /// AutoDetectSerialDevice below; everything else is unchanged.
    /// </summary>
    public static IEnumerable<SerialPortInfo> AugmentPortList(IEnumerable<SerialPortInfo> plainPorts, ILogger logger)
    {
        List<SerialPortInfo> result = plainPorts.ToList();

        try
        {
            foreach (BluetoothDeviceInfo info in SerialBluetoothDiscovery.GatherPairedDevices())
            {
                string address = info.DeviceAddress?.ToString() ?? string.Empty;
                if (address.Length == 0)
                {
                    continue;
                }

                result.Add(new SerialPortInfo($"{info.DeviceName} ({address}){BluetoothSuffix}"));
            }
        }
        catch (Exception exception)
        {
            logger.AddDebugMessage("Bluetooth device enumeration failed: " + exception);
        }

        return result;
    }

    /// <summary>Pulls the connect address back out of a native entry's display/port name.</summary>
    private static bool TryGetAddress(string? portName, out string address)
    {
        Match match = AddressPattern.Match(portName ?? string.Empty);
        address = match.Success ? match.Groups[1].Value : string.Empty;
        return match.Success;
    }

    /// <summary>
    /// DeviceFactory.CreateSerialDevice, except a native Bluetooth entry (as added by AugmentPortList)
    /// is opened over RFCOMM via BluetoothLib instead of being handed to StandardPort, which cannot
    /// make sense of its embedded MAC address.
    /// </summary>
    public static Task<Device?> CreateSerialDevice(string? serialPortName, string? serialPortDeviceType, ILogger logger) =>
        TryGetAddress(serialPortName, out string address)
            ? BluetoothDeviceFactory.CreateBluetoothDevice(address, serialPortDeviceType, logger)
            : Task.FromResult(DeviceFactory.CreateSerialDevice(serialPortName, serialPortDeviceType, logger));

    /// <summary>DeviceFactory.AutoDetectSerialDevice, with the same native-Bluetooth routing.</summary>
    public static Task<Device?> AutoDetectSerialDevice(string serialPortName, ILogger logger) =>
        TryGetAddress(serialPortName, out string address)
            ? BluetoothDeviceFactory.CreateBluetoothDevice(address, null, logger)
            : DeviceFactory.AutoDetectSerialDevice(serialPortName, logger);
}
#endif
