// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text;

namespace PcmHacking
{
    public partial class Protocol
    {
        /// <summary>
        /// Create a request to read the given block of PCM memory.
        /// </summary>
        public Message CreateReadRequest(byte Block)
        {
            byte[] Bytes = new byte[] { Priority.Physical0, TargetVPWId, ToolId, Mode.ReadBlock, Block };
            return new Message(Bytes);
        }

        /// <summary>
        /// Create a request to read the PCM's operating system ID.
        /// </summary>
        /// <returns></returns>
        public Message CreateOperatingSystemIdReadRequest()
        {
            return CreateReadRequest(BlockId.OperatingSystemID);
        }

        /// <summary>
        /// Create a request to read the PCM's operating system ID via EngineCalID 3C 0B service.
        /// Used as a fallback for PCMs that return 0xFFFFFFFF to block 0x0A.
        /// </summary>
        public Message CreateEngineCalIDReadRequest()
        {
            return CreateReadRequest(BlockId.EngineCalID);
        }

        /// <summary>
        /// Create a request to read the PCM's Calibration ID.
        /// </summary>
        /// <returns></returns>
        public Message CreateCalibrationIdReadRequest()
        {
            return CreateReadRequest(BlockId.CalibrationID);
        }

        /// <summary>
        /// Create a request to read the PCM's Hardware ID.
        /// </summary>
        /// <returns></returns>
        public Message CreateHardwareIdReadRequest()
        {
            return CreateReadRequest(BlockId.HardwareID);
        }

        /// <summary>
        /// Parse the 32-bit (or 24-bit) value that follows the response mode and submode of a reply.
        /// </summary>
        /// <remarks>
        /// The submode is checked as well as the mode, so a late reply to an earlier request (another
        /// block, or another kernel query) is never taken as the reply to this one. A message that is
        /// not this reply is reported as unexpected, so the query reads past it and keeps listening:
        /// the previous operation can leave a reply in flight (its clear-codes broadcast is answered
        /// after it stops listening), and the next operation then receives it first. A negative
        /// response (0x7F) is still reported as an error, so a block the PCM does not support fails
        /// at once instead of waiting out the timeouts.
        /// </remarks>
        private Response<UInt32> ParseUInt32Reply(Message message, byte responseMode, byte submode)
        {
            byte[] bytes = message.GetBytes();
            int result = 0;

            byte[] expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, responseMode, submode };
            if (!TryVerifyInitialBytes(bytes, expected, out ResponseStatus status))
            {
                return Response.Create(status, (UInt32)result);
            }
            if (bytes.Length < 8)
            {
                return Response.Create(ResponseStatus.Truncated, (UInt32)result);
            }
            if (bytes.Length == 8) // 3 byte value
            {
                result += bytes[5] << 16;
                result += bytes[6] << 8;
                result += bytes[7];
            }
            else // 4 byte value
            {
                result = bytes[5] << 24;
                result += bytes[6] << 16;
                result += bytes[7] << 8;
                result += bytes[8];
            }

            return Response.Create(ResponseStatus.Success, (UInt32)result);
        }

        /// <summary>
        /// Parse the reply to a request to read the given block.
        /// </summary>
        public Response<UInt32> ParseUInt32FromBlockReadResponse(Message message, byte block)
        {
            return ParseUInt32Reply(message, Mode.ReadBlock + Mode.Response, block);
        }

        #region VIN

        /// <summary>
        /// Create a request to read the first segment of the PCM's VIN.
        /// </summary>
        public Message CreateVinRequest1()
        {
            return CreateReadRequest(BlockId.Vin1);
        }

        /// <summary>
        /// Create a request to read the second segment of the PCM's VIN.
        /// </summary>
        public Message CreateVinRequest2()
        {
            return CreateReadRequest(BlockId.Vin2);
        }

        /// <summary>
        /// Create a request to read the thid segment of the PCM's VIN.
        /// </summary>
        public Message CreateVinRequest3()
        {
            return CreateReadRequest(BlockId.Vin3);
        }

        /// <summary>
        /// Parse the responses to the three requests for VIN information.
        /// </summary>
        public Response<string> ParseVinResponses(byte[] response1, byte[] response2, byte[] response3)
        {
            string result = "Unknown";

            byte[] expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Vin1 };
            if (!TryVerifyInitialBytes(response1, expected, out ResponseStatus status))
            {
                return Response.Create(status, result);
            }

            expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Vin2 };
            if (!TryVerifyInitialBytes(response2, expected, out status))
            {
                return Response.Create(status, result);
            }

            expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Vin3 };
            if (!TryVerifyInitialBytes(response3, expected, out status))
            {
                return Response.Create(status, result);
            }

            byte[] vinBytes = new byte[17];
            Buffer.BlockCopy(response1, 6, vinBytes, 0, Math.Min(5, response1.Length));
            Buffer.BlockCopy(response2, 5, vinBytes, 5, Math.Min(6, response2.Length));
            Buffer.BlockCopy(response3, 5, vinBytes, 11, Math.Min(6, response3.Length));
            string vin = System.Text.Encoding.ASCII.GetString(vinBytes);
            return Response.Create(ResponseStatus.Success, vin);
        }

        #endregion

        #region Serial

        /// <summary>
        /// Create a request to read the first segment of the PCM's Serial Number.
        /// </summary>
        public Message CreateSerialRequest1()
        {
            return CreateReadRequest(BlockId.Serial1);
        }

        /// <summary>
        /// Create a request to read the second segment of the PCM's Serial Number.
        /// </summary>
        public Message CreateSerialRequest2()
        {
            return CreateReadRequest(BlockId.Serial2);
        }

        /// <summary>
        /// Create a request to read the thid segment of the PCM's Serial Number.
        /// </summary>
        public Message CreateSerialRequest3()
        {
            return CreateReadRequest(BlockId.Serial3);
        }

        /// <summary>
        /// Parse the responses to the three requests for Serial Number information.
        /// </summary>
        public Response<string> ParseSerialResponses(Message response1, Message response2, Message response3)
        {
            string result = "Unknown";

            byte[] expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Serial1 };
            if (!TryVerifyInitialBytes(response1, expected, out ResponseStatus status))
            {
                return Response.Create(status, result);
            }

            expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Serial2 };
            if (!TryVerifyInitialBytes(response2, expected, out status))
            {
                return Response.Create(status, result);
            }

            expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.Serial3 };
            if (!TryVerifyInitialBytes(response3, expected, out status))
            {
                return Response.Create(status, result);
            }

            // P05 returns 4 data bytes for response1, 1 data byte for response2 and 5 data bytes for response 3.
            // This code is tuned to use min of data payload size to avoid read overflows, and max of 5 bytes to prevent target buffer overflow (15 bytes).
            byte[] serialBytes = new byte[15];
            Buffer.BlockCopy(response1.GetBytes(), 5, serialBytes, 0, Math.Min(response1.GetBytes().Length - 5, 5));
            Buffer.BlockCopy(response2.GetBytes(), 5, serialBytes, 4, Math.Min(response2.GetBytes().Length - 5, 5));
            Buffer.BlockCopy(response3.GetBytes(), 5, serialBytes, 8, Math.Min(response3.GetBytes().Length - 5, 5));

            byte[] printableBytes = Utility.GetPrintable(serialBytes);
            string serial = System.Text.Encoding.ASCII.GetString(printableBytes);

            return Response.Create(ResponseStatus.Success, serial);
        }

        #endregion

        #region BCC

        /// <summary>
        /// Create a request to read the Broad Cast Code (BCC).
        /// </summary>
        public Message CreateBCCRequest()
        {
            return CreateReadRequest(BlockId.BCC);
        }

        public Response<string> ParseBCCresponse(Message responseMessage)
        {
            string result = "Unknown";
            byte[] response = responseMessage.GetBytes();

            byte[] expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.BCC };
            if (!TryVerifyInitialBytes(response, expected, out ResponseStatus status))
            {
                return Response.Create(status, result);
            }

            byte[] BCCBytes = new byte[4];
            Buffer.BlockCopy(response, 5, BCCBytes, 0, 4);

            byte[] printableBytes = Utility.GetPrintable(BCCBytes);
            string BCC = System.Text.Encoding.ASCII.GetString(printableBytes);

            return Response.Create(ResponseStatus.Success, BCC);
        }

        #endregion

        #region MEC

        /// <summary>
        /// Create a request to read the Broad Cast Code (MEC).
        /// </summary>
        public Message CreateMECRequest()
        {
            return CreateReadRequest(BlockId.MEC);
        }

        public Response<string> ParseMECresponse(Message responseMessage)
        {
            string result = "Unknown";
            byte[] response = responseMessage.GetBytes();

            byte[] expected = new byte[] { Priority.Physical0, ToolId, TargetVPWId, Mode.ReadBlock + Mode.Response, BlockId.MEC };
            if (!TryVerifyInitialBytes(response, expected, out ResponseStatus status))
            {
                return Response.Create(status, result);
            }

            string MEC = response[5].ToString();

            return Response.Create(ResponseStatus.Success, MEC);
        }

        #endregion
    }
}
