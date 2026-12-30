// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Threading.Tasks;

using PcmHacking;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests
{
    /// <summary>
    /// Links in log messages (LogText), the logger extension that sends them, and the ELM's refusal of
    /// CAN, which is the message that carries them.
    /// </summary>
    [TestClass]
    public class LogTextTests
    {
        private const string Address = "https://obdxpro.com/?ref=pcmhacking";

        [TestMethod]
        public void LinkIsMarkdown()
        {
            Assert.AreEqual("[OBDXPro.com](" + Address + ")", LogText.Link("OBDXPro.com", Address));
        }

        [TestMethod]
        public void HasLinksOnlyForHttpAddresses()
        {
            Assert.IsTrue(LogText.HasLinks("Buy one from [OBDXPro.com](" + Address + ")."));
            Assert.IsTrue(LogText.HasLinks("[a](http://example.com)"));
            Assert.IsFalse(LogText.HasLinks("TX: 6C 10 F0 3C 01"));
            Assert.IsFalse(LogText.HasLinks("[a](ftp://example.com)"));
            Assert.IsFalse(LogText.HasLinks("[a] (https://example.com)"));
            Assert.IsFalse(LogText.HasLinks(string.Empty));
        }

        [TestMethod]
        public void ParseSplitsTextAndLinks()
        {
            IReadOnlyList<LogTextSpan> spans = LogText.Parse("Buy one from [OBDXPro.com](" + Address + ") today.");

            Assert.AreEqual(3, spans.Count);
            Assert.AreEqual("Buy one from ", spans[0].Text);
            Assert.IsNull(spans[0].Address);
            Assert.AreEqual("OBDXPro.com", spans[1].Text);
            Assert.AreEqual(Address, spans[1].Address);
            Assert.AreEqual(" today.", spans[2].Text);
            Assert.IsNull(spans[2].Address);
        }

        [TestMethod]
        public void TextWithoutLinksIsUnchanged()
        {
            const string line = "RX: 7E8 06 41 00 BE 3E A8 13";
            Assert.AreSame(line, LogText.ToDisplayText(line));
            Assert.AreSame(line, LogText.ToPlainText(line));
            Assert.AreEqual(0, LogText.FindLinks(line).Count);
        }

        [TestMethod]
        public void DisplayTextDropsTheAddress()
        {
            Assert.AreEqual(
                "Buy one from OBDXPro.com today.",
                LogText.ToDisplayText("Buy one from [OBDXPro.com](" + Address + ") today."));
        }

        [TestMethod]
        public void PlainTextPutsEachAddressOnceAtTheEnd()
        {
            Assert.AreEqual(
                "Use an OBDX Pro from OBDXPro.com (" + Address + ")",
                LogText.ToPlainText("Use an [OBDX Pro](" + Address + ") from [OBDXPro.com](" + Address + ")"));

            Assert.AreEqual(
                "See a and b (http://a.example) (http://b.example)",
                LogText.ToPlainText("See [a](http://a.example) and [b](http://b.example)"));
        }

        [TestMethod]
        public void PlainTextKeepsAddressesOnTheirOwnLine()
        {
            string log = "first\r\nBuy from [OBDXPro.com](" + Address + ")\r\nlast\n";

            Assert.AreEqual(
                "first\r\nBuy from OBDXPro.com (" + Address + ")\r\nlast\n",
                LogText.ToPlainText(log));
        }

        [TestMethod]
        public void FindLinksGivesPositionsInTheDisplayText()
        {
            string message = "Use an [OBDX Pro](" + Address + ") from [OBDXPro.com](" + Address + ")";
            string shown = LogText.ToDisplayText(message);
            IReadOnlyList<LogTextLink> links = LogText.FindLinks(message);

            Assert.AreEqual(2, links.Count);
            Assert.AreEqual("OBDX Pro", shown.Substring(links[0].Start, links[0].Length));
            Assert.AreEqual("OBDXPro.com", shown.Substring(links[1].Start, links[1].Length));
            Assert.AreEqual(Address, links[1].Address);
        }

        [TestMethod]
        public void LoggerThatCannotShowLinksGetsPlainText()
        {
            TestLogger logger = new TestLogger();
            logger.AddUserMessageWithLinks("Buy from [OBDXPro.com](" + Address + ")");

            Assert.AreEqual("Buy from OBDXPro.com (" + Address + ")", logger.UserMessages.ToString().TrimEnd());
        }

        [TestMethod]
        public void LoggerThatShowsLinksGetsTheMarkup()
        {
            LinkLogger logger = new LinkLogger();
            logger.AddUserMessageWithLinks("Buy from [OBDXPro.com](" + Address + ")");

            Assert.AreEqual("Buy from [OBDXPro.com](" + Address + ")", logger.UserMessages.ToString().TrimEnd());
        }

        [TestMethod]
        public async Task ElmRefusesCanAndSaysWhyOnce()
        {
            LinkLogger logger = new LinkLogger();
            ElmDevice device = new ElmDevice(new TestPort(logger), logger);

            Assert.IsTrue(await device.SetProtocol(BusProtocol.VPW), "VPW");
            Assert.IsFalse(await device.SetProtocol(BusProtocol.Can500k), "CAN, first request");
            Assert.IsFalse(await device.SetProtocol(BusProtocol.Can500k), "CAN, second request");

            string expected =
                "ELM, allpro and Scantool devices are not supported for CAN protocol by PCM Hammer. " +
                "The recommended device is [OBDX Pro VX or GT](" + Address + ") from [OBDXPro.com](" + Address + ")";
            Assert.AreEqual(expected, logger.UserMessages.ToString().TrimEnd(), "Logged once, with both links");
            Assert.AreEqual(DeviceCatalog.ObdxProPurchaseUrl, Address, "The referral link");
        }

        // A logger whose views show links.
        private sealed class LinkLogger : TestLogger, ILinkLogger
        {
        }
    }
}
