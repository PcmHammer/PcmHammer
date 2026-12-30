// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Threading.Tasks;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// A device whose bus traffic is a script. Each read of the interface puts the scripted messages
    /// through the base class's address check, as a real driver does with each packet it decodes,
    /// and reads on past the ones the check drops until one is queued, as the J2534 driver does. An
    /// empty script reads as silence (a receive timeout).
    /// </summary>
    class ScriptedDevice : Device
    {
        // A null entry is a read that finds nothing: a receive timeout in the middle of the traffic.
        private readonly Queue<Message?> script = new Queue<Message?>();

        public ScriptedDevice(ILogger logger) : base(logger)
        {
        }

        /// <summary>Make the interface one that can switch the VPW bus to 4x, with 4x enabled.</summary>
        public void AllowFourX()
        {
            this.Supports4X = true;
            this.Enable4xReadWrite = true;
        }

        /// <summary>Scripted messages the interface has not read yet.</summary>
        public int Unread => this.script.Count;

        /// <summary>Messages the core sent, in order.</summary>
        public List<Message> Sent { get; } = new List<Message>();

        /// <summary>The reply plan the core gave with each send, in order.</summary>
        public List<ReplyPlan> Plans { get; } = new List<ReplyPlan>();

        /// <summary>
        /// Make the interface one that sends long frames slowly: no 4x, frames over 600 bytes, as the
        /// ScanTool LX, MX and SX are.
        /// </summary>
        public void SendLongFramesSlowly()
        {
            this.Supports4X = false;
            this.MaxSendSize = 4096;
            this.MaxReceiveSize = 4096;
        }

        /// <summary>Add messages to arrive, one per read of the interface. A null is a read that times out.</summary>
        public void Script(params byte[]?[] messages)
        {
            foreach (byte[]? bytes in messages)
            {
                this.script.Enqueue(bytes == null ? null : new Message(bytes));
            }
        }

        /// <summary>
        /// Messages that are already queued, as a background reader leaves them between exchanges.
        /// </summary>
        public void Arrive(params byte[][] messages)
        {
            foreach (byte[] bytes in messages)
            {
                this.Enqueue(new Message(bytes));
            }
        }

        protected override Task Receive()
        {
            while (this.script.Count > 0)
            {
                Message? next = this.script.Dequeue();
                if (next == null || this.Enqueue(next))
                {
                    break;
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>Takes either bus, so CAN traffic can be scripted through the core.</summary>
        protected internal override Task<bool> SetProtocol(BusProtocol protocol) => Task.FromResult(true);

        protected internal override Task<bool> SendMessage(Message message)
        {
            this.Sent.Add(message);
            return Task.FromResult(true);
        }

        protected internal override Task<bool> SendMessage(Message message, ReplyPlan plan)
        {
            this.Plans.Add(plan);
            return this.SendMessage(message);
        }

        public override Task<bool> Initialize() => Task.FromResult(true);

        protected internal override Task<TimeoutScenario> SetTimeout(TimeoutScenario scenario)
        {
            TimeoutScenario previous = this.currentTimeoutScenario;
            this.currentTimeoutScenario = scenario;
            return Task.FromResult(previous);
        }

        protected internal override Task<byte?> ReadBroadcastState(byte command) => Task.FromResult<byte?>(null);

        public override string GetDeviceType() => "Scripted";

        public override Task<bool> CheckDeviceConnection() => Task.FromResult(true);

        protected internal override void ClearMessageBuffer()
        {
        }

        protected override Task<bool> SetVPWSpeedInternal(VPWSpeed newSpeed) => Task.FromResult(true);

        protected override void Dispose(bool disposing)
        {
        }
    }
}
