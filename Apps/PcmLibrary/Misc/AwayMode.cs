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
        [FlagsAttribute]
        public enum EXECUTION_STATE : uint
        {
            ES_SYSTEM_REQUIRED = 0x00000001,
            ES_DISPLAY_REQUIRED = 0x00000002,
            // Legacy flag, should not be used.
            // ES_USER_PRESENT   = 0x00000004,
            ES_AWAYMODE_REQUIRED = 0x00000040,
            ES_CONTINUOUS = 0x80000000,
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern EXECUTION_STATE SetThreadExecutionState(EXECUTION_STATE esFlags);

        private EXECUTION_STATE previousState;

        // SetThreadExecutionState is kernel32, so calling it anywhere but Windows would throw.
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
                this.previousState = SetThreadExecutionState(
                    EXECUTION_STATE.ES_CONTINUOUS
                    | EXECUTION_STATE.ES_DISPLAY_REQUIRED
                    | EXECUTION_STATE.ES_SYSTEM_REQUIRED
                    | EXECUTION_STATE.ES_AWAYMODE_REQUIRED);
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
                this.Warn(exception.Message);
            }
        }

        // The command only ends on its own if the lock was refused.
        private void ReportRefusal(Process process)
        {
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (!this.released && process.ExitCode != 0)
            {
                this.Warn(error.Trim());
            }

            process.Dispose();
        }

        private void Warn(string detail)
        {
            this.logger?.AddUserMessage(
                "Unable to stop this computer sleeping. Turn off sleep before a long read or write.");
            this.logger?.AddDebugMessage("systemd-inhibit: " + detail);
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
                    SetThreadExecutionState(this.previousState);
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
