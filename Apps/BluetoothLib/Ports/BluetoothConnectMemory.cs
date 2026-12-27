// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Text.Json;

namespace PcmHacking
{
    /// <summary>
    /// The connect method that last worked for each Bluetooth adapter, so the next connect tries it
    /// first. Kept in the user's application data, beside the security key store, and shared by the
    /// Flasher and the Logger, which reach the same adapters. BluetoothPort records a method only once
    /// the adapter has replied over it. A file that cannot be read or written costs nothing but time:
    /// every method is still tried, in the default order.
    /// </summary>
    internal static class BluetoothConnectMemory
    {
        private static readonly string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PcmHammer",
            "bluetooth-connect.json");

        private static readonly object Gate = new();

        public static string? Get(string address)
        {
            lock (Gate)
            {
                return Load().TryGetValue(Normalize(address), out string? label) ? label : null;
            }
        }

        public static void Set(string address, string label)
        {
            lock (Gate)
            {
                try
                {
                    Dictionary<string, string> methods = Load();
                    string key = Normalize(address);
                    if (methods.TryGetValue(key, out string? current) && current == label)
                    {
                        return;
                    }

                    methods[key] = label;
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(methods, new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception exception)
                {
                    Debug.WriteLine($"BluetoothConnectMemory: could not remember the method: {exception.Message}");
                }
            }
        }

        private static Dictionary<string, string> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new();
                }
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"BluetoothConnectMemory: could not read the remembered methods: {exception.Message}");
            }

            return new();
        }

        private static string Normalize(string address) => address.ToUpperInvariant();
    }
}
