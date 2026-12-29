#region Copyright (c) 2010, Michael Kelly
/* 
 * Copyright (c) 2010, Michael Kelly
 * michael.e.kelly@gmail.com
 * http://michael-kelly.com/
 * 
 * All rights reserved.
 * Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met:
 * Redistributions of source code must retain the above copyright notice, this list of conditions and the following disclaimer.
 * Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.
 * Neither the name of the organization nor the names of its contributors may be used to endorse or promote products derived from this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
 * "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
 * LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
 * A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR
 * CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
 * EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
 * PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
 * PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
 * LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
 * NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 * 
 */
#endregion License
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace J2534DotNet
{
    public class J2534 : IJ2534
    {
        private J2534Device device = null!;
        private J2534DllWrapper wrapper = null!;

        // One call into the driver at a time. A background reader polls ReadMsgs while the
        // application sends and sets filters on another thread, and the J2534 API does not promise
        // that a vendor's DLL can take calls from two threads at once.
        private readonly object sync = new object();

        public bool LoadLibrary(J2534Device device)
        {
            lock (this.sync)
            {
                this.device = device;
                wrapper = new J2534DllWrapper();
                return wrapper.LoadJ2534Library(this.device.FunctionLibrary);
            }
        }

        public bool FreeLibrary()
        {
            lock (this.sync)
            {
                if (wrapper == null)
                {
                    return false;
                }
                return wrapper.FreeLibrary();
            }
        }

        public J2534Err Open(ref int deviceId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr DeviceNamePtr = IntPtr.Zero;
            IntPtr DeviceIDPtr = Marshal.AllocHGlobal(4);
            Marshal.WriteInt32(DeviceIDPtr, deviceId);
            J2534Err returnValue;
            lock (this.sync)
            {
                returnValue = (J2534Err)wrapper.Open!(DeviceNamePtr, DeviceIDPtr);
            }
            if (returnValue == J2534Err.STATUS_NOERROR)
            {
                deviceId = Marshal.ReadInt32(DeviceIDPtr);
            }
            Marshal.FreeHGlobal(DeviceNamePtr);
            return returnValue;
        }

        public J2534Err Close(int deviceId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            try
            {
                lock (this.sync)
                {
                    return (J2534Err)wrapper.Close!(deviceId);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error closing device: {ex.Message}");
                return J2534Err.ERR_FAILED; // Return a generic error code
            }
        }

        public J2534Err Connect(int deviceId, ProtocolID protocolId, ConnectFlag flags, BaudRate baudRate, ref int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }

            lock (this.sync)
            {
                return (J2534Err)wrapper.Connect!(deviceId, (int)protocolId, (int)flags, (int)baudRate, ref channelId);
            }
        }

        public J2534Err Connect(int deviceId, ProtocolID protocolId, ConnectFlag flags, int baudRate, ref int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }

            lock (this.sync)
            {
                return (J2534Err)wrapper.Connect!(deviceId, (int)protocolId, (int)flags, baudRate, ref channelId);
            }
        }

        public J2534Err Disconnect(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            lock (this.sync)
            {
                return (J2534Err)wrapper.Disconnect!(channelId);
            }
        }

        public J2534Err ReadMsgs(int channelId, ref List<PassThruMsg> msgs, ref int numMsgs, int timeout)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            // Room for as many messages as were asked for; the driver fills them one after another.
            int requested = Math.Max(1, numMsgs);
            int size = Marshal.SizeOf(typeof(UnsafePassThruMsg));
            IntPtr pMsgs = Marshal.AllocHGlobal(size * requested);
            try
            {
                numMsgs = requested;
                J2534Err returnValue;
                lock (this.sync)
                {
                    returnValue = (J2534Err)wrapper.ReadMsgs!(channelId, pMsgs, ref numMsgs, timeout);
                }

                // The messages read are valid on success, and also when the driver reports that its
                // buffer overflowed (messages were lost, not these), or that a timed read got some but
                // not all of what was asked for. A driver that does not update the count on a timeout
                // leaves it at what was asked, which is read as none.
                int returned = 0;
                if (returnValue == J2534Err.STATUS_NOERROR || returnValue == J2534Err.ERR_BUFFER_OVERFLOW)
                {
                    returned = Math.Min(numMsgs, requested);
                }
                else if (returnValue == J2534Err.ERR_TIMEOUT && numMsgs < requested)
                {
                    returned = Math.Max(0, numMsgs);
                }

                for (int i = 0; i < returned; i++)
                {
                    UnsafePassThruMsg uMsg = Marshal.PtrToStructure<UnsafePassThruMsg>(IntPtr.Add(pMsgs, size * i));
                    msgs.Add(ConvertPassThruMsg(uMsg));
                }

                numMsgs = returned;
                return returnValue;
            }
            finally
            {
                Marshal.FreeHGlobal(pMsgs);
            }
        }

        public J2534Err WriteMsgs(int channelId, ref PassThruMsg msg, ref int numMsgs, int timeout)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }

            UnsafePassThruMsg uMsg = ConvertPassThruMsg(msg);
            // TODO: change function to accept a list? of PassThruMsg
            lock (this.sync)
            {
                return (J2534Err)wrapper.WriteMsgs!(channelId, ref uMsg, ref numMsgs, timeout);
            }
        }

        public J2534Err StartPeriodicMsg(int channelId, ref PassThruMsg msg, ref int msgId, int timeInterval)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            UnsafePassThruMsg uMsg = ConvertPassThruMsg(msg);
            lock (this.sync)
            {
                return (J2534Err)wrapper.StartPeriodicMsg!(channelId, ref uMsg, ref msgId, timeInterval);
            }
        }

        public J2534Err StopPeriodicMsg(int channelId, int msgId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            lock (this.sync)
            {
                return (J2534Err)wrapper.StopPeriodicMsg!(channelId, msgId);
            }
        }

        public J2534Err StartMsgFilter
        (
            int channelid,
            FilterType filterType,
            ref PassThruMsg maskMsg,
            ref PassThruMsg patternMsg,
            ref PassThruMsg flowControlMsg,
            ref int filterId
        )
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            UnsafePassThruMsg uMaskMsg = ConvertPassThruMsg(maskMsg);
            UnsafePassThruMsg uPatternMsg = ConvertPassThruMsg(patternMsg);
            UnsafePassThruMsg uFlowControlMsg = ConvertPassThruMsg(flowControlMsg);
            lock (this.sync)
            {
                return (J2534Err)wrapper.StartMsgFilter!
                        (
                            channelid,
                            (int)filterType,
                            ref uMaskMsg,
                            ref uPatternMsg,
                            ref uFlowControlMsg,
                            ref filterId
                        );
            }
        }

        public J2534Err StartMsgFilter
        (
            int channelid,
            FilterType filterType,
            ref PassThruMsg maskMsg,
            ref PassThruMsg patternMsg,
            ref int filterId
        )
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            int nada = 0;
            UnsafePassThruMsg uMaskMsg = ConvertPassThruMsg(maskMsg);
            UnsafePassThruMsg uPatternMsg = ConvertPassThruMsg(patternMsg);
            lock (this.sync)
            {
                return (J2534Err)wrapper.StartPassBlockMsgFilter!
                        (
                            channelid,
                            (int)filterType,
                            ref uMaskMsg,
                            ref uPatternMsg,
                            nada,
                            ref filterId
                        );
            }
        }

        public J2534Err StopMsgFilter(int channelId, int filterId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            lock (this.sync)
            {
                return (J2534Err)wrapper.StopMsgFilter!(channelId, filterId);
            }
        }

        public J2534Err SetProgrammingVoltage(int deviceId, PinNumber pinNumber, int voltage)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            lock (this.sync)
            {
                return (J2534Err)wrapper.SetProgrammingVoltage!(deviceId, (int)pinNumber, voltage);
            }
        }

        public J2534Err ReadVersion(int deviceId, ref string firmwareVersion, ref string dllVersion, ref string apiVersion)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr pFirmwareVersion = Marshal.AllocHGlobal(120);
            IntPtr pDllVersion = Marshal.AllocHGlobal(120);
            IntPtr pApiVersion = Marshal.AllocHGlobal(120);
            J2534Err returnValue;
            lock (this.sync)
            {
                returnValue = (J2534Err)wrapper.ReadVersion!(deviceId, pFirmwareVersion, pDllVersion, pApiVersion);
            }
            if (returnValue == J2534Err.STATUS_NOERROR)
            {
                firmwareVersion = Marshal.PtrToStringAnsi(pFirmwareVersion) ?? string.Empty;
                dllVersion = Marshal.PtrToStringAnsi(pDllVersion) ?? string.Empty;
                apiVersion = Marshal.PtrToStringAnsi(pApiVersion) ?? string.Empty;
            }

            Marshal.FreeHGlobal(pFirmwareVersion);
            Marshal.FreeHGlobal(pDllVersion);
            Marshal.FreeHGlobal(pApiVersion);

            return returnValue;
        }

        public J2534Err GetLastError(ref string errorDescription)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr pErrorDescription = Marshal.AllocHGlobal(120);
            J2534Err returnValue;
            lock (this.sync)
            {
                returnValue = (J2534Err)wrapper.GetLastError!(pErrorDescription);
            }
            if (returnValue == J2534Err.STATUS_NOERROR)
            {
                errorDescription = Marshal.PtrToStringAnsi(pErrorDescription) ?? string.Empty;
            }

            Marshal.FreeHGlobal(pErrorDescription);

            return returnValue;
        }

        public J2534Err GetConfig(int channelId, ref List<SConfig> config)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.GET_CONFIG, input, output);
            }
        }

        public J2534Err SetConfig(int channelId, ref List<SConfig> config)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.SET_CONFIG, input, output);
            }
        }

        public J2534Err ReadBatteryVoltage(int deviceId, ref int voltage)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = Marshal.AllocHGlobal(8);

            J2534Err returnValue;
            lock (this.sync)
            {
                returnValue = (J2534Err)wrapper.Ioctl!(deviceId, (int)Ioctl.READ_VBATT, input, output);
            }
            if (returnValue == J2534Err.STATUS_NOERROR)
            {
                voltage = Marshal.ReadInt32(output);
            }

            Marshal.FreeHGlobal(output);

            return returnValue;
        }

        public J2534Err FiveBaudInit(int channelId, byte targetAddress, ref byte keyword1, ref byte keyword2)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            J2534Err returnValue;
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            SByteArray inputArray = new SByteArray();
            SByteArray outputArray = new SByteArray();
            inputArray.NumOfBytes = 1;
            unsafe
            {
                //inputArray.BytePtr[0] = targetAddress;
                outputArray.NumOfBytes = 2;

                Marshal.StructureToPtr(inputArray, input, true);
                Marshal.StructureToPtr(outputArray, output, true);

                lock (this.sync)
                {
                    returnValue = (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.FIVE_BAUD_INIT, input, output);
                }

                Marshal.PtrToStructure(output, outputArray);
            }
            return returnValue;
        }

        public J2534Err FastInit(int channelId, PassThruMsg txMsg, ref PassThruMsg rxMsg)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;
            UnsafePassThruMsg uTxMsg = ConvertPassThruMsg(txMsg);
            UnsafePassThruMsg uRxMsg = new UnsafePassThruMsg();

            Marshal.StructureToPtr(uTxMsg, input, true);
            Marshal.StructureToPtr(uRxMsg, output, true);

            J2534Err returnValue;
            lock (this.sync)
            {
                returnValue = (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.FAST_INIT, input, output);
            }
            if (returnValue == J2534Err.STATUS_NOERROR)
            {
                Marshal.PtrToStructure(output, uRxMsg);
            }

            rxMsg = ConvertPassThruMsg(uRxMsg);
            return returnValue;
        }

        public J2534Err ClearTxBuffer(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.CLEAR_TX_BUFFER, input, output);
            }
        }

        public J2534Err ClearRxBuffer(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.CLEAR_RX_BUFFER, input, output);
            }
        }

        public J2534Err ClearPeriodicMsgs(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.CLEAR_PERIODIC_MSGS, input, output);
            }
        }

        public J2534Err ClearMsgFilters(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.CLEAR_MSG_FILTERS, input, output);
            }
        }

        public J2534Err ClearFunctMsgLookupTable(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;

            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.CLEAR_FUNCT_MSG_LOOKUP_TABLE, input, output);
            }
        }

        public J2534Err AddToFunctMsgLookupTable(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;
            // TODO: fix this
            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.ADD_TO_FUNCT_MSG_LOOKUP_TABLE, input, output);
            }
        }

        public J2534Err DeleteFromFunctMsgLookupTable(int channelId)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            IntPtr input = IntPtr.Zero;
            IntPtr output = IntPtr.Zero;
            // TODO: fix this
            lock (this.sync)
            {
                return (J2534Err)wrapper.Ioctl!(channelId, (int)Ioctl.DELETE_FROM_FUNCT_MSG_LOOKUP_TABLE, input, output);
            }
        }

        private UnsafePassThruMsg ConvertPassThruMsg(PassThruMsg msg)
        {
            if (wrapper == null || device == null)
            {
                throw new NullReferenceException("J2534 wrapper object is null.");
            }
            UnsafePassThruMsg uMsg = new UnsafePassThruMsg
            {
                ProtocolID = (int)msg.ProtocolID,
                RxStatus = (int)msg.RxStatus,
                Timestamp = msg.Timestamp,
                TxFlags = (int)msg.TxFlags,
                ExtraDataIndex = msg.ExtraDataIndex,
                DataSize = msg.Data.Length
            };
            unsafe
            {
                for (int i = 0; i < msg.Data.Length; i++)
                {
                    uMsg.Data[i] = msg.Data[i];
                }
            }

            return uMsg;
        }

        private static PassThruMsg ConvertPassThruMsg(UnsafePassThruMsg uMsg)
        {
            PassThruMsg msg = new PassThruMsg
            {
                ProtocolID = (ProtocolID)uMsg.ProtocolID,
                RxStatus = (RxStatus)uMsg.RxStatus,
                Timestamp = uMsg.Timestamp,
                TxFlags = (TxFlag)uMsg.TxFlags,
                ExtraDataIndex = uMsg.ExtraDataIndex,
                Data = new byte[uMsg.DataSize]
            };
            unsafe
            {
                for (int i = 0; i < uMsg.DataSize; i++)
                {
                    msg.Data[i] = uMsg.Data[i];
                }
            }

            return msg;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct SByteArray
        {
            public int NumOfBytes;
            public fixed byte BytePtr[2];
        }
    }
}
