// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PcmHacking;

namespace Tests
{
    /// <summary>
    /// Step 7 of Docs/comms-layer-design.md: only the protocol core talks to a device. What sends,
    /// receives or sets the interface up for an exchange is <c>protected internal</c> on
    /// <see cref="Device"/>, so an application cannot call it; what manages the interface's lifetime
    /// stays public.
    /// </summary>
    [TestClass]
    public class DeviceSurfaceTests
    {
        /// <summary>The public methods an application may call on a device.</summary>
        private static readonly string[] Lifetime =
        {
            nameof(Device.Initialize),
            nameof(Device.CheckDeviceConnection),
            nameof(Device.GetDeviceType),
            nameof(Device.Dispose),
        };

        /// <summary>The public properties: capabilities, counters and one setting.</summary>
        private static readonly string[] Capabilities =
        {
            nameof(Device.MaxKernelSendSize),
            nameof(Device.MaxFlashWriteSendSize),
            nameof(Device.MaxReceiveSize),
            nameof(Device.MaxCanKernelBlockSize),
            nameof(Device.Supports4X),
            nameof(Device.MonitorableProtocols),
            nameof(Device.SupportsSingleDpidLogging),
            nameof(Device.SupportsStreamLogging),
            nameof(Device.SupportsRowFromStream),
            nameof(Device.ReceivedMessageCount),
            nameof(Device.DroppedMessageCount),
            nameof(Device.Enable4xReadWrite),
        };

        [TestMethod]
        public void OnlyLifetimeMethodsArePublic()
        {
            string[] publicMethods = typeof(Device)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name)
                .Distinct()
                .OrderBy(name => name)
                .ToArray();

            CollectionAssert.AreEquivalent(Lifetime, publicMethods,
                "A new public method on Device lets an application reach the interface around the core: " +
                string.Join(", ", publicMethods.Except(Lifetime)));
        }

        [TestMethod]
        public void OnlyCapabilitiesArePublicProperties()
        {
            string[] publicProperties = typeof(Device)
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(property => property.GetMethod?.IsPublic == true)
                .Select(property => property.Name)
                .OrderBy(name => name)
                .ToArray();

            CollectionAssert.AreEquivalent(Capabilities, publicProperties,
                string.Join(", ", publicProperties.Except(Capabilities)));
        }

        [DataTestMethod]
        [DataRow(nameof(Device.SendMessage))]
        [DataRow(nameof(Device.ReceiveMessage))]
        [DataRow(nameof(Device.ClearMessageQueue))]
        [DataRow(nameof(Device.ClearMessageBuffer))]
        [DataRow(nameof(Device.SetTimeout))]
        [DataRow(nameof(Device.SetProtocol))]
        [DataRow(nameof(Device.SetVPWSpeed))]
        [DataRow(nameof(Device.BeginMonitor))]
        [DataRow(nameof(Device.EndMonitor))]
        [DataRow(nameof(Device.SetBusFilters))]
        [DataRow(nameof(Device.RestoreBusFilters))]
        [DataRow(nameof(Device.FilterInbound))]
        [DataRow(nameof(Device.ReadBroadcastState))]
        [DataRow(nameof(Device.ReadDeviceVoltage))]
        public void CoreOnly(string name)
        {
            MethodInfo[] methods = typeof(Device)
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(method => method.Name == name)
                .ToArray();

            Assert.AreNotEqual(0, methods.Length, name + " is not on Device.");
            foreach (MethodInfo method in methods)
            {
                Assert.IsTrue(method.IsFamilyOrAssembly, $"{method} should be protected internal.");
            }
        }
    }
}
