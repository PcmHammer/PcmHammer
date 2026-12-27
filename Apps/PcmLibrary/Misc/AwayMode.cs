// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// Keeps the computer awake from construction until disposal. Windows and Linux are handled here.
    /// Anything that needs the app itself, such as a phone's screen, goes through <see cref="PlatformHold"/>.
    /// </summary>
    public class AwayMode : IDisposable
    {
        // Windows power requests. Unlike SetThreadExecutionState, which this class used before, a request
        // belongs to its handle rather than to the calling thread, so an AwayMode can be disposed on another
        // thread than the one that created it, as happens when a read or write awaits on the thread pool.
        // With SetThreadExecutionState the creating thread kept the computer awake until the app exited.
        private enum POWER_REQUEST_TYPE
        {
            PowerRequestDisplayRequired = 0,
            PowerRequestSystemRequired = 1,
            PowerRequestAwayModeRequired = 2,
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct REASON_CONTEXT
        {
            public uint Version;
            public uint Flags;
            [MarshalAs(UnmanagedType.LPWStr)]
            public string SimpleReasonString;
        }

        private const uint POWER_REQUEST_CONTEXT_VERSION = 0;
        private const uint POWER_REQUEST_CONTEXT_SIMPLE_STRING = 0x1;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT context);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerSetRequest(IntPtr powerRequest, POWER_REQUEST_TYPE requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PowerClearRequest(IntPtr powerRequest, POWER_REQUEST_TYPE requestType);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        private IntPtr powerRequest = IntPtr.Zero;

        // The power request functions are kernel32, so calling them anywhere but Windows would throw.
        private static readonly bool IsWindows =
            RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        // Android has its own screen rules and no systemd; it uses PlatformHold.
        private static readonly bool IsLinux =
            RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            && !RuntimeInformation.IsOSPlatform(OSPlatform.Create("ANDROID"));

        private static readonly object holdLock = new object();
        private static int holds;

        /// <summary>
        /// Set by an app that has more to do than this class can, such as keeping a phone's screen on.
        /// Called with true when the first AwayMode is created and false when the last one is disposed.
        /// </summary>
        public static Action<bool>? PlatformHold { get; set; }

        private readonly ILogger? logger;
        private Process? sleepLock;
        private volatile bool released;

        public AwayMode()
            : this(null)
        {
        }

        /// <param name="logger">Told if the computer cannot be kept awake. May be null.</param>
        public AwayMode(ILogger? logger)
        {
            this.logger = logger;

            if (IsWindows)
            {
                this.StartPowerRequest();
            }
            else if (IsLinux)
            {
                this.StartSleepLock();
            }

            lock (holdLock)
            {
                if (++holds == 1)
                {
                    this.CallPlatformHold(true);
                }
            }
        }

        // The same requests SetThreadExecutionState made before: the system and the display stay on, and
        // where the computer supports away mode, sleeping enters it instead.
        private void StartPowerRequest()
        {
            REASON_CONTEXT reason = new REASON_CONTEXT
            {
                Version = POWER_REQUEST_CONTEXT_VERSION,
                Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
                SimpleReasonString = "Talking to the vehicle",
            };

            IntPtr handle = PowerCreateRequest(ref reason);
            if (handle == IntPtr.Zero || handle == INVALID_HANDLE_VALUE)
            {
                this.Warn("PowerCreateRequest failed, error " + Marshal.GetLastWin32Error());
                return;
            }

            this.powerRequest = handle;
            if (!PowerSetRequest(handle, POWER_REQUEST_TYPE.PowerRequestSystemRequired))
            {
                this.Warn("PowerSetRequest failed, error " + Marshal.GetLastWin32Error());
            }

            // Not essential; a computer without away mode can refuse it.
            PowerSetRequest(handle, POWER_REQUEST_TYPE.PowerRequestDisplayRequired);
            PowerSetRequest(handle, POWER_REQUEST_TYPE.PowerRequestAwayModeRequired);
        }

        // Safe from the finalizer: only the handle is touched.
        private void EndPowerRequest()
        {
            IntPtr handle = this.powerRequest;
            this.powerRequest = IntPtr.Zero;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            PowerClearRequest(handle, POWER_REQUEST_TYPE.PowerRequestSystemRequired);
            PowerClearRequest(handle, POWER_REQUEST_TYPE.PowerRequestDisplayRequired);
            PowerClearRequest(handle, POWER_REQUEST_TYPE.PowerRequestAwayModeRequired);
            CloseHandle(handle);
        }

        // systemd holds the lock for as long as the command it runs. "cat" runs until its input closes,
        // which happens on disposal and also when the app exits for any reason, so a crash does not leave
        // the computer unable to sleep.
        private void StartSleepLock()
        {
            string app = Assembly.GetEntryAssembly()?.GetName().Name ?? "PCM Hammer";

            ProcessStartInfo start = new ProcessStartInfo(
                "systemd-inhibit",
                "--what=idle:sleep --who=\"" + app + "\" --why=\"Talking to the vehicle\" --mode=block cat")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
            };

            try
            {
                this.sleepLock = Process.Start(start);
                if (this.sleepLock != null)
                {
                    Process started = this.sleepLock;
                    Task.Run(() => this.ReportRefusal(started));
                }
            }
            catch (Win32Exception exception)
            {
                this.Warn("systemd-inhibit: " + exception.Message);
            }
        }

        // The command only ends on its own if the lock was refused.
        private void ReportRefusal(Process process)
        {
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (!this.released && process.ExitCode != 0)
            {
                this.Warn("systemd-inhibit: " + error.Trim());
            }

            process.Dispose();
        }

        private void Warn(string detail)
        {
            this.logger?.AddUserMessage(
                "Unable to stop this computer sleeping. Turn off sleep before a long read or write.");
            this.logger?.AddDebugMessage("AwayMode: " + detail);
        }

        // A failure to keep something awake must never stop a read or a write.
        private void CallPlatformHold(bool hold)
        {
            try
            {
                PlatformHold?.Invoke(hold);
            }
            catch (Exception exception)
            {
                this.logger?.AddDebugMessage("AwayMode: " + exception.Message);
            }
        }

        private void Release()
        {
            this.released = true;

            try
            {
                this.sleepLock?.StandardInput.Close();
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidOperationException)
            {
                // It has already ended.
            }

            lock (holdLock)
            {
                if (--holds == 0)
                {
                    this.CallPlatformHold(false);
                }
            }
        }

        #region IDisposable Support
        private bool disposedValue = false; // To detect redundant calls

        protected virtual void Dispose(bool disposing)
        {
            if (!disposedValue)
            {
                if (disposing)
                {
                    this.Release();
                }

                if (IsWindows)
                {
                    this.EndPowerRequest();
                }

                disposedValue = true;
            }
        }

        /// <summary>
        /// Override finalizer to ensure that 'away mode' is released even if Dispose is not called.
        /// </summary>
        ~AwayMode()
        {
            // Do not change this code. Put cleanup code in Dispose(bool disposing) above.
            Dispose(false);
        }

        // This code added to correctly implement the disposable pattern.
        public void Dispose()
        {
            // Do not change this code. Put cleanup code in Dispose(bool disposing) above.
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion
    }
}
