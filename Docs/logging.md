# Logging: intended behaviour

PCM Hammer writes two streams of messages: one for the person running the app, and one for whoever
reads a debug log afterwards. A debug log is only useful if every layer writes the same kind of
event in the same form, from the same place. Then a log from one interface reads like a log from
any other, and nothing is missing or written twice.

This document is the specification. When you change what the library or a front end logs, check
the change against it. If a change alters any behaviour described here on purpose, update this
document in the same change.

- **Intended behaviour** is set by the maintainer. Do not change it to match the code.
- **Current state** records what the code actually does, as of the version named there. When a
  deviation is fixed, move it out of that list.
- **Open decisions** are not yet specified. Do not settle them in code without the maintainer.

## The two streams

Both go through `ILogger` (`Apps/PcmLibrary/Misc/ILogger.cs`).

| Stream | Call | For | Written as |
|---|---|---|---|
| User | `AddUserMessage` | Progress, results, what went wrong and what to do about it | Short sentences |
| Debug | `AddDebugMessage` | What went over the wire, and what the code decided about it | One event per line, in the forms below |

Each front end shows them like this:

| Front end | User messages | Debug messages |
|---|---|---|
| WinForms PCM Hammer | Results pane, and the debug pane | Debug pane |
| WinForms PCM Logger | Debug pane (it has no results pane) | Debug pane |
| WinForms VPW Explorer | Its log text box | Its log text box |
| WPF PCM Hammer | Results pane, and the debug pane | Debug pane |
| Avalonia PCM Hammer | Results pane, and the debug pane | Debug pane |
| Avalonia PCM Logger | Status line, and the debug view | Debug view |
| Uno | The page's log (Read, Write, Dump RAM), and the Log page | The Log page |
| CLI | Console | Console, with `--debug` |

A user message is copied into the debug pane, where the front end has one, so that the debug log
reads as one story.

Every line in a desktop or phone pane starts with the time it was logged, `[HH:mm:ss.fff]` and two
spaces, stamped where the message is produced. A user message carries the same stamp in both panes.
Two front ends differ, for a reason:

- **The CLI writes no time.** Its output is compared line by line between builds, and a time on
  every line would make every line differ. Debug lines start `[DEBUG] `.
- **Uno shows the time in a column of its own** on the Log page. Its saved log has the date and
  time.

## Who logs what

The rule: one kind of event is logged in one place, in one form, for every interface. A layer logs
differently only for a technical reason, and the reason is written down where it does.

### The protocol core

The core (`Apps/PcmLibrary/Protocol.cs`) runs each exchange, so it is the only layer that knows what
reply was expected. It logs the outcome of each exchange, to the debug stream only:

- timeouts and resends: "Receive timed out. Attempt #…", "No {name} reply within N ms",
  "Send failed.", "Reply lost part way. Sending the request again.";
- refusals: "{name} refused, code XX.";
- response pending: "Response pending (7F..78); waiting for the final response.", and the limit;
- messages that were not the reply: "Dropped …", "Read past …", "Left over from the {name}
  exchange: …";
- the keep-alive: on, off, and each send;
- `Exchange check:` lines, for a command missing from the table or one resent though the table
  says a resend is not safe.

The core does not log message bytes; the driver does. It does not write user messages either: the
command layer (`Vehicle`, `CanCommands`, `WriteManager` and the rest) decides what the user hears,
because only it knows what the operation was for.

### The drivers

What fits the drivers is what only they know: what went to the interface and what came back.

1. **TX: one line per message, at the send point, in the form that went to the interface.**
   `Device` writes the line, so every driver writes the same one:
   - VPW, `LogSent`: `TX: 6C 10 F0 3C 01`.
   - CAN, `LogSentCan`: the CAN id, then the whole payload, before ISO-TP splits it into frames:
     `TX: 7E0 3E 00`. On an extended-addressed conversation the address extension follows the id:
     `TX: 7E0 F1 3E 00`.
   - The ELM logs its command, `TX: STPX H:6C10F0, R:1, D:3C01`, because the command is what the
     interface acted on, reply count included.
2. **RX: once, in `Device.Enqueue`, as the message is queued.** The default line is
   `RX: 6C F0 10 7C 01`. A CAN device passes `DescribeReceivedCan`, which adds the CAN id, and the
   address extension when there is one: `RX: 7E8 06 41 00`. The line is written before the message
   is queued, so it comes before anything the application logs about the message, even when a
   reader thread queues it. Drivers write no `RX:` line of their own, and no other line starts
   `TX:` or `RX:`.
3. **Messages a filter drops are counted, not logged** (`DroppedMessageCount`). In a car the
   other modules' traffic would bury the log.
4. **Interface traffic that is not a vehicle message goes to the debug stream with the interface's
   prefix.** This covers setup commands and their replies, and errors the interface reports:
   `XPro: …`, `AVT: bad packet status: …`, `AVT CAN config: …`, the ELM's `AT` commands,
   "NO DATA in response to …".
5. **No exchange outcomes.** Timeouts, resends, refusals and stale replies belong to the core,
   which knows what was expected. A driver logs a failure of the interface itself: the port
   closed, or the interface rejected a command.
6. **User messages only for what the user needs at setup or must act on.** That means the
   interface found, its firmware and the battery voltage; initialisation that failed; and a bus
   the interface cannot use, with what to use instead.

### Interfaces that cannot use a bus

When the app asks an interface for a bus it cannot use, the device refuses, and the first refusal
tells the user why. Detection asks again at every connection poll, so the reason is given once per
device, not once per request.

- **ELM-based interfaces (OBDLink / ScanTool, AllPro) on CAN.** PCM Hammer does not support
  them on CAN, and the driver has no CAN path. `ElmDevice.SetProtocol` refuses CAN and logs:

  > ELM, allpro and Scantool devices are not supported for CAN protocol by PCM Hammer. The
  > recommended device is [OBDX Pro VX or GT](https://obdxpro.com/?ref=pcmhacking) from
  > [OBDXPro.com](https://obdxpro.com/?ref=pcmhacking)

- **AVT 838 on CAN.** `AvtDevice.SetProtocol` refuses CAN and logs:

  > The AVT 838 is VPW only and cannot be used with CAN-bus PCMs. For CAN, use an AVT 842 or 852,
  > or the recommended device, [OBDX Pro VX or GT](https://obdxpro.com/?ref=pcmhacking) from
  > [OBDXPro.com](https://obdxpro.com/?ref=pcmhacking)

Both messages link the recommended interface through `DeviceCatalog.RecommendedDeviceLinks`.

During detection, `Vehicle.ReportUnusableBus` then says, once per bus, what detection does about
it: "This device does not support the CAN bus, skipping the CAN bus scan." The device says why and
what to use instead; the vehicle says what it skips. Both lines stay.

## Links in messages

A user message can carry links. The markup is Markdown's, `[text](address)`. Only http and https
addresses are links. `LogText.Link(text, address)` builds one.

- **Send a message with links through `logger.AddUserMessageWithLinks(message)`.** A logger that
  implements `ILinkLogger` gets the markup. Any other logger gets the plain text from
  `LogText.ToPlainText`: the link text, then each address once, in brackets, at the end of the
  line. The CLI therefore prints "… from OBDXPro.com (https://obdxpro.com/?ref=pcmhacking)".
- **A logger implements `ILinkLogger` only when every view of its messages shows links,** or
  converts the markup with `ToPlainText` where it cannot.
- **A view that shows links shows the link text underlined, and a click opens the address in the
  system browser.** A copy or a save of the log gives the plain text, with the addresses.
- **Links to OBDX Pro use the referral link,** `DeviceCatalog.ObdxProPurchaseUrl`, as the help,
  the credits and the ReadMe do.
- **Debug messages carry no links.** `AddDebugMessage` has no link path.

How each front end does it:

| Front end | Shows links with | Copy and save |
|---|---|---|
| WinForms PCM Hammer and PCM Logger | `LogListView` draws link runs and finds the link under the pointer | Plain text |
| WPF | `LogListBehaviors.LinkText` builds `Hyperlink` inlines in each line | Plain text |
| Avalonia PCM Hammer and PCM Logger | `LogLinks.Text` (`Apps/UI/Avalonia/Shared/LogLinks.cs`) builds underlined runs and hit-tests the text layout | Plain text |
| Uno | `LogLinks.Text` builds `Hyperlink` inlines | The saved HTML log has anchors |
| CLI, VPW Explorer | Not a link logger: plain text | Plain text |

## Current state (2026-12-29)

No known deviations.

Not yet checked: each driver's other debug and user lines, one by one, against rules 4 to 6 above
(an interface's prefix on its own traffic, no exchange outcomes, user messages only for setup and
what the user must act on).

## Settled (2026-12-29)

1. **The unusable-bus reason is given once per device,** not once per request: detection asks at
   every connection poll.
2. **Both lines stay:** the device's reason, then the vehicle's line saying the scan is skipped.
3. **The AVT 838 message names the recommended interface** with the referral link, as the ELM's
   does.
4. **Every front end with a debug view copies user messages into it.**
5. **One time stamp,** `[HH:mm:ss.fff]` and two spaces, in every desktop and phone pane; the CLI
   and Uno differ for the reasons given above.

## Open decisions

None.

## Where it lives

| Piece | File |
|---|---|
| `ILogger`, `ILinkLogger`, `AddUserMessageWithLinks` | `Apps/PcmLibrary/Misc/ILogger.cs` |
| Link markup: parse, display text, plain text | `Apps/PcmLibrary/Misc/LogText.cs` |
| Saved WinForms and WPF logs as plain text | `Apps/PcmLibrary/Misc/LogLineBuffer.cs` (`Snapshot`) |
| The TX and RX lines | `Apps/PcmLibrary/Devices/Device.cs` (`LogSent`, `LogSentCan`, `Enqueue`, `DescribeReceivedCan`) |
| Exchange outcomes | `Apps/PcmLibrary/Protocol.cs` |
| The recommended interface, linked | `Apps/PcmLibrary/Devices/DeviceCatalog.cs` (`RecommendedDeviceLinks`) |
| The CAN refusals | `ElmDevice.SetProtocol`, `AvtDevice.SetProtocol` |
| The skipped-bus line | `Apps/PcmLibrary/Vehicle.Detection.cs` (`ReportUnusableBus`) |
| WinForms view | `Apps/UI/WindowsForms/PcmLibraryWindowsForms/LogListView.cs` |
| WPF view | `Apps/UI/WPF/PCMHammer/Helpers/LogListBehaviors.cs` |
| Avalonia view | `Apps/UI/Avalonia/Shared/LogLinks.cs` |
| Uno view and saved log | `Apps/UI/UnoUI/PcmHacking.UnoUI/Utilities/LogLinks.cs`, `Presentation/LogModel.cs` |
| Tests | `Apps/Tests/LogTextTests.cs` |

## Checking a change against this document

- A new driver logs TX at its send point through `LogSent` or `LogSentCan`, and passes received
  messages to `Enqueue`, with `DescribeReceivedCan` if it is a CAN device. It writes no `TX:` or
  `RX:` line of its own and no exchange outcomes.
- A new time stamp, or a new pane, uses `[HH:mm:ss.fff]` and two spaces.
- A new exchange outcome is logged in the core, not in a driver.
- A user message with a link goes through `AddUserMessageWithLinks`, never `AddUserMessage` with
  the markup in it.
- A new front end, or a new view of an existing logger's messages, shows links or converts them
  with `ToPlainText`, before that logger implements `ILinkLogger`.
- A copy or save of a log that can hold links goes through `ToPlainText`.
