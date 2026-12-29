# Communications layer: current map and a command-driven design

Status: **in progress.** Section 3 says which steps are in the code.

Section 1 maps how requests and replies flow today. Section 2 proposes the replacement:

- The **device** owns the whole communication layer. Its job is to move packets between the
  transport and two queues, an inbound one and an outbound one, whatever the transport is.
- A background reader empties the interface as fast as data arrives. It drops other traffic at
  line speed, before anything is queued.
- A **protocol core** above the queues is the state machine. It knows each command and what its reply
  looks like, and it decides what every received message is before any decoder sees it.
- **VPW** and **GMLAN** plug into the side of the core. Each supplies its framing rules and a table
  of its commands.

## 1. The layers today

```mermaid
flowchart TD
    OPS["Operations<br/>ReadManager, WriteManager, KernelReader/Writer,<br/>IdentifierSweep, BruteForcer, LoggingController"]
    CMD["Command sets (policy and wire handling mixed)<br/>Vehicle (VPW): partial files Kernel, Properties, Logging, TroubleCodes, ...<br/>CanCommands (GMLAN), VPW/CanKernelSession, KernelVerifier,<br/>ToolPresentNotifier, CanBootLoaderWriter"]
    Q["Query&lt;T&gt; (send, read up to 50, MaxTimeouts, parser decides)<br/>+ hand-rolled loops: WaitForSuccess, ReadMemory, SuppressChatter, CRC poll, 4x refusals"]
    MSG["Builders and parsers<br/>Protocol (VPW partial files), Gmlan (CAN), CanKernelUploadProtocol<br/>Message = byte[] (+timestamp)"]
    DEV["Device (abstract base)<br/>queue, Enqueue + inbound filter (software), ReceiveMessage (swallows 7F xx 78),<br/>SetTimeout(TimeoutScenario), SetBusFilters (hardware), SetProtocol, SetVPWSpeed"]
    DRV["Interface drivers<br/>J2534, OBDX, AVT, ElmDevice (ScanTool / AllPro), SLCAN, USB CAN analyser, Mock<br/>CAN: native ISO-TP or IsoTpTransport over ICanChannel; ICanTarget holds CAN ids"]
    PORT["IPort (serial, Bluetooth, HTTP, J2534 DLL)"]
    OPS -->|IKernelSession / IPcmCommands| CMD
    CMD --> Q
    CMD -->|"~60 direct SendMessage,<br/>~28 direct ReceiveMessage"| DEV
    CMD --> MSG
    Q --> MSG
    Q --> DEV
    DEV --> DRV --> PORT
```

### The same layers by direction

The table runs top to bottom: outbound reads down it, inbound reads up it. The transactional column
covers the ELM interfaces (ScanTool, AllPro), where the reply is collected inside the send. Cells
marked **(D)** are where "is this my reply?" is decided today.

| Layer | Outbound (send) | Inbound (receive) | Transactional (ELM) |
|---|---|---|---|
| **Operation**: ReadManager, WriteManager, LoggingController | Asks for a result | Gets the result or an error | Same |
| **Command set**: Vehicle, CanCommands, kernel sessions, ToolPresentNotifier | Picks the request and sets `TimeoutScenario`. About 60 sends go straight to the device | **(D)** Its own loop: read, parse, retry, listen again, give up | Same |
| **Query&lt;T&gt;** (16 exchanges only) | **(D)** Installs the software filter, then sends | **(D)** Reads up to 50 messages, counts timeouts; the parser decides | Same |
| **Protocol, Gmlan**: beside the path, called by the command set | Builds the bytes when asked | **(D)** The parser decides "is it mine?" and decodes it | Same |
| **Device base**: `Device` | Nothing: `SendMessage` is abstract, so the send goes straight to the driver | **(D)** If the queue is empty, pull from the driver. The inbound filter drops messages; `7F xx 78` is skipped | The queue already holds the replies the send collected |
| **Driver**: J2534, OBDX, AVT, SLCAN, ElmDevice | Wraps the message for the interface. CAN: software ISO-TP splits it | Reads one packet, ISO-TP joins the frames, `Enqueue` | **(D)** Sends STPX with `R:n` guessed from `TimeoutScenario`, and queues the reply lines during the send |
| **Port**: `IPort` (serial), J2534 DLL | Writes bytes | Reads with a timeout | One write, one text reply |
| **Interface** firmware | Transmits. Native ISO-TP on J2534 and OBDX | **(D)** Hardware filter (none on SLCAN). Native ISO-TP joins the frames | Sends, then listens for n replies or a timeout |
| **Bus**: VPW, CAN | The module receives | The module replies, others chatter, broadcasts get many answers | Same, but only heard during the send |

Three things follow from this:

- **Today's `Protocol` is not a layer on the path.** The command set holds `Device` and `Protocol`
  side by side (`new Vehicle(device, protocol, ...)`; `CanCommands` makes its own `Gmlan`). It
  calls one to build the bytes, hands them to the other to send, then hands what comes back to the
  first to parse.
- **Inbound is pulled, not pushed.** Data starts at the bus, but nothing is read until something
  near the top calls `ReceiveMessage`. The device base asks the driver only when its queue is empty.
  Between reads, traffic piles up in the interface and port buffers.
- **Transactional interfaces need the reply plan before the send.** STPX has to be told how many
  replies to wait for when the request goes out, so that knowledge must travel down with the send.
  Today the driver guesses it.

What each layer knows:

| Layer | Knows | Does not know |
|---|---|---|
| **Message** | Raw bytes. On VPW the 3-byte header (priority, destination, source) is in the bytes. On CAN only the UDS payload is: the CAN ids live in the device (`ICanTarget.TxCanId/RxCanId`, set by `Vehicle.SetTarget` and `CanTargetScope`). | What it is, or whether it expects a reply. |
| **Protocol / Gmlan** | How to build each request; how to parse each reply. | Nothing about waiting. Each parser also has to decide "is this even mine?" |
| **Query&lt;T&gt;** | Send, then read until the parser says Success or Error, or timeouts run out. Installs an inbound filter for the exchange. | What the reply looks like; that is the parser's job. |
| **Device base** | One software filter predicate at a time (`FilterInbound`), the receive queue, response-pending skipping (CAN byte layout only), timeout scenario, hardware filters (`BusFilter`). | Which command is in flight. |
| **Drivers** | How to move bytes; what the interface can filter in hardware. | Which command is in flight, except the ELM drivers, which guess (below). |

### Where "what reply am I waiting for" is decided today

It is spread over five places, and every exchange combines them differently:

1. **Hardware filter**, set per bus, not per request. `BusFilters.VPW` = "to the tool from the PCM";
   trouble codes and supported PIDs widen it; the bus monitor opens it.
2. **Software filter** (`Device.FilterInbound`), only inside `Query` and a few loops. By default
   `MessageFilters.RepliesFrom` checks addresses only: to the tool, from the module asked, or from
   anyone for a broadcast. `CanCommands` passes its own: `AcceptAll`, `AcceptResponses`,
   `AcceptMode3D`, `AcceptWriteAck`, and a custom one for memory reads.
3. **The ELM drivers**: ScanTool works out the STPX reply count (`R:n`) from `TimeoutScenario`
   (`DataLogging1..4`), and recognises tool-present by matching `8C FE F0 3F` to send it with `R:0`.
4. **The parser**: matches mode and sub-function, returns `UnexpectedResponse` to mean "not mine,
   keep reading", and turns `7F` into `Error` or `Refused`. `DoSimpleValidation`,
   `TryVerifyInitialBytes`, and per-command lambdas in `CanCommands` all do this differently.
5. **The caller's loop**: retry counts, extra listens after a timeout (the CRC poll), tool-present
   pings while waiting, reading every answer to a broadcast (`SuppressChatter`, the 4x permission).

Coverage: 16 exchanges go through `Query`. About 60 direct `SendMessage` and 28 direct
`ReceiveMessage` calls in the command sets bypass it, so most of the code gets point 1 only.

### Who sends and receives today

- **One conversation at a time, by agreement.** Nothing guarantees it in code.
  - `ToolPresentNotifier` has no timer; it sends only when a loop calls `Notify()`.
  - The logging loop hands the bus to the UI with `LoggingController.BorrowBusAsync`.
  - `AuxiliaryBusLogger` reads a second device, not the main one.
- **Direct holders of `Device`:** `Vehicle`, `CanCommands`, `KernelVerifier`, `BruteForcer`,
  `BusMonitor`, `ToolPresentNotifier`, `Query`. `Vehicle` also passes raw `SendMessage` /
  `ReceiveMessage` through for `VpwExplorer`.
- **Construction:** six front ends build the stack themselves with `new Vehicle(device, protocol, ...)`.
  They are the Avalonia PCM Hammer and Logger, WPF, WinForms, Uno and the CLI.
- **Drivers read their own command replies from the same port as bus traffic.**
  - `OBDXProDevice.ReadDVIPacket` queues network frames (types 08/09) and returns everything else
    to its caller: transmit acks and configuration replies.
  - `AvtDevice.ReadAVTPacket` works the same way.
  - SLCAN's `ReadLine` sees both acks and frames.
- **Waiting for data:**
  - OBDX polls `GetReceiveQueueSize` with `Thread.Sleep(1)`.
  - J2534 reads one message per `ReadMsgs` call.
  - `IPort` offers a data-received callback, which the Windows `StandardPort` and the Android ports
    wire up.

### What each interface can do

| Interface | Receive model | VPW hardware filter | CAN |
|---|---|---|---|
| J2534 | Stream (driver buffers) | Mask and pattern over the leading bytes | Native ISO15765 with a flow-control filter on the response id, or software ISO-TP |
| OBDX Pro | Stream | "To the tool" on or off | Native ISO-TP with an id filter, or software ISO-TP |
| AVT 852 | Stream | One destination byte | Accept id + software ISO-TP |
| ScanTool / AllPro (ELM) | **Transactional**: hears the bus only during the command that sent the request | One receive address (`AT SR`), or auto (`AT AR`) | None. The ScanTool's CAN path (replies captured inline by the STPX) was removed on 2026-12-29: PCM Hammer does not support ELM-based interfaces on CAN, and the driver refuses it and names the recommended interface |
| SLCAN, USB CAN analyser | Stream | n/a | **No hardware filter**: software ISO-TP drops other ids |

Some interfaces filter well in hardware, some coarsely, some not at all. Whatever the hardware does,
the software has to apply the same rule after it, or behaviour differs by interface.

## 2. The design

### 2.1 Layers

```text
Operations              ReadManager, WriteManager, LoggingController, BusMonitor, front ends
   │  IKernelSession / IPcmCommands (unchanged)
Command sets            Vehicle, CanCommands, kernel sessions: what to ask, in what order,
   │                    and what to do when it fails (fresh seed, re-unlock)
   │  Request / Listen / Send
Protocol core           state machine, one exchange at a time, deadlines, keep-alive, target
   │                    ├─ VPW            framing rules, command table, builders and decoders
   │                    └─ GMLAN          framing rules, command table, builders and decoders
   │ takes from                                   puts into
═══╪════════ inbound queue ═════════════ outbound queue ════════╪═══   the boundary
Device base             reader loop, writer, address check, pause, fault, counters
   ├─ reader            transport → decode → arrival time → address check → inbound queue
   ├─ writer            outbound queue → frame → transport → mark it sent
   ├─ own commands      configuration, voltage, speed and protocol changes: replies stay inside
   └─ transport         IPort (serial, Bluetooth, Wi-Fi, Android USB), J2534 DLL, anything new
```

| Layer | Owns | Never deals with |
|---|---|---|
| Command sets | Which request to make, and the judgement calls: attempts, recovery, what a result means for the operation | Bytes on the wire, addressing, waiting, other traffic |
| Protocol core | The exchange: what is in flight, what its reply looks like, the deadline, resends, keep-alive, the current target | How a packet travels; interface commands |
| VPW, GMLAN | Everything that differs between the buses: where the service byte is, addressing, refusal layout, the command table, builders, decoders | Waiting, queues |
| Device | Getting packets from the transport into the inbound queue, and from the outbound queue onto the transport; its own interface commands; the hardware filter; ISO-TP | Which command is in flight, beyond the address rule and reply plan it is handed |

The protocol core is the only holder of the device. Command sets, `KernelVerifier`, `BruteForcer`,
`BusMonitor`, `AuxiliaryBusLogger` and `VpwExplorer` all go through it.

**In the code (step 7).** The device's members that talk to the bus, or set the interface up for an
exchange, are `protected internal`, so nothing outside `PcmLibrary` can call them:

- sending (both `SendMessage` overloads) and receiving (`ReceiveMessage`, `LastReceiveLost`,
  `ClearMessageQueue`, `ClearMessageBuffer`);
- the setup: `SetTimeout`, `SetProtocol`, `SetVPWSpeed`, `BeginMonitor`, `EndMonitor`,
  `FilterInbound`, `SetBusFilters`, `RestoreBusFilters`;
- `ReadBroadcastState` and `ReadDeviceVoltage`.

What stays public manages the interface rather than the bus: `Initialize`, `Dispose`,
`GetDeviceType`, the capabilities and counters, and the `Enable4xReadWrite` setting. So does
`CheckDeviceConnection`: the Uno app uses it to decide whether to reuse an open interface before any
core exists.

- Inside `PcmLibrary` the members can still be reached, so there the rule is a convention.
  `Tests/DeviceSurfaceTests.cs` fails when a send, receive or setup member becomes public again.
- A driver in another assembly (J2534, in `PcmLibraryWindowsApi`) overrides them as `protected`.
  The tests, a friend assembly (`InternalsVisibleTo`), override them as `protected internal`.
- Two device interfaces are still reached through the core:
  - `ICanTarget` (`Protocol.CanTarget`): the command sets set the CAN ids until the core holds
    the target;
  - the raw CAN frames of `IRawCanMonitor`, which the core hands out (`StreamsRawCanFrames`,
    `ReceiveCanFrame`) instead of the device. `IRawCanMonitor` stays public because J2534
    implements it.
- `AuxiliaryBusLogger` reads its second interface through a core of its own. It does not dispose
  that core: the device belongs to whoever opened it.

### 2.2 The device: everything below the queues

**Contract:** move packets from the transport into the inbound queue, and from the outbound queue
onto the transport, whatever the transport is. Nothing above the queues knows whether a packet
travelled over serial, USB, Bluetooth, Wi-Fi or a J2534 DLL.

**Inbound queue**

- Thread-safe and bounded. When it is full it drops the oldest message and counts the drop.
- Holds decoded messages, each stamped with its arrival time (the interface's own timestamp where it
  has one).
- Only messages that pass the **address check** are queued. The core sets the rule: to the tool,
  and from the module being asked or from anyone.
- The check runs in the reader, at line speed, as each packet is decoded. On software ISO-TP it runs
  on the CAN id of each raw frame, before the frames are joined.
- It runs even when the interface filters in hardware:
  - It costs almost nothing. When the hardware filter is exact, nothing reaches it to drop.
  - Hardware filters are often coarse: OBDX has only "to the tool" on or off, and AVT one destination
    byte. SLCAN and the USB CAN analyser have none.
  - A speed change puts some interfaces back to their default filter.
  - Software drops on an interface with an exact hardware filter mean that filter is set wrong.
- Dropped packets are counted, and the last few hundred are kept in a ring buffer
  (`Misc/CircularBuffer.cs`). The core writes them to the debug log when an exchange fails.

**Outbound queue**

- Each item carries the message, its reply plan (for ELM) and a completion that tells the core when
  it went out, or that it could not.
- An item is written as soon as the transport is free. No writer thread is needed: posting an item
  starts the write.
- The device can put its own writes ahead of queued items, such as ISO-TP flow control the moment a
  first frame arrives.
- The core runs one exchange at a time, so the queue stays short: the current request, plus
  keep-alive between exchanges.
- **In the code (step 6), the queue is the send itself.** The reply plan travels with each send
  (`Device.SendMessage(message, plan)`), and the result says whether it went out. A separate queue
  would hold at most one item: the gate lets one exchange run at a time, the keep-alive goes out
  before the request rather than beside it, and the drivers already put their own writes (ISO-TP
  flow control) first under their transport locks. A device that has no use for the plan ignores
  it.

**Reader loop**

- One per device. It starts when `Initialize` succeeds and stops on `Dispose`.
- The target is that the reader is the only thing that reads the transport. It sorts what it reads:
  - bus traffic goes to the address check and the inbound queue;
  - interface replies go to a reply slot inside the device. These are the OBDX non-08/09 packets,
    AVT packet types and SLCAN acks.
- A configuration command or transmit ack waits on that reply slot. Nothing above the device sees
  those replies.
- **Port lock, as a stepping stone:** a driver can start with a simpler arrangement and move to the
  split later.
  - The reader waits for data without holding the transport, and holds it only while reading one
    complete packet.
  - A send or configuration command holds the transport while it writes and reads its own reply,
    as today. Any bus frame it reads on the way goes to the address check like any other.
  - Above the device the two look the same.
- **Waiting for data:**
  - Polling `GetReceiveQueueSize`, as OBDX does today, is no slower than now.
  - Where the port has a data-received callback, the reader can wake on data instead.
- **J2534:** the reader takes up to 32 messages per `ReadMsgs` call instead of one.
- **Faults:** if the transport throws (a cable is pulled), the device marks itself failed. Both
  queues fail at once, so a waiting request ends immediately instead of running through timeouts.
- **Lost CAN replies:** a reply put together from several frames can break part way, when a frame
  goes missing, or stop short of its last frame.
  - The ISO-TP layer waits until the module's frames stop: 250 ms with none, where the frames of a
    reply normally arrive about every quarter of a millisecond. So the request is never sent again
    while the module is still sending the rest of the broken reply. Those frames are dropped, and
    the next first frame starts afresh.
  - The reader then ends the waiting receive as "lost" instead of letting it run through its
    timeouts, and `Query` sends the request again at once.
  - Done in step 3. A lost reply cost about 5 s (five 1 s receive timeouts); now it costs about a
    quarter of a second.
  - VPW messages are single frames, so this never fires on VPW.

**The device's own commands**

- These are `CheckDeviceConnection`, `ReadDeviceVoltage`, `SetVPWSpeed`, `SetProtocol`,
  `SetBusFilters`, `BeginMonitor` / `EndMonitor` and `SetTimeout`.
- Each becomes a wrapper in the base that pauses the reader where needed, then calls the driver's own
  version. `SetVPWSpeed` → `SetVPWSpeedInternal` already has that shape.
- Driver code never takes the base's lock itself. It is not re-entrant, and the driver is already
  inside it when its own code runs.

**Transactional interfaces (ELM)**

- No free-running reader. The interface hears the bus only during a command, so there is nothing to
  empty between sends.
- The write sends STPX with `R:n` from the reply plan. The reply lines go through the same address
  check into the same inbound queue. Done in step 6 for the ScanTool (OBDLink); the rules are in
  2.6.
- The AllPro has no reply count. For a send that gets no reply it drops the timeout to `Minimum` for
  the send and puts it back after, as `ToolPresentNotifier` did for every tool present.
- To the core, an ELM interface looks like any other. Monitor mode could get a reader later.

**Per interface**

| Interface | Reader | Notes |
|---|---|---|
| J2534 | Yes, batch reads | Keeps its own lock around DLL calls, because the reader and writer would call the DLL from two threads and DLLs are not guaranteed thread-safe |
| OBDX Pro | Yes | `ReadDVIPacket` already sorts network frames from interface replies |
| AVT 852 | Yes | `ReadAVTPacket` already sorts by packet type; the 4x switch reads its acks with the reader paused |
| SLCAN, USB CAN analyser | Yes | Acks versus frames in `ReadLine`; the address check by CAN id matters most here, since every frame on the bus reaches the PC |
| ScanTool, AllPro | No | Transactional, as above |
| Mock | Yes | So tests can inject other traffic on a timer |

**What the driver writes:** reading and decoding one packet (today's `Receive()` and its helpers),
writing one packet, its own interface commands, and its capabilities: what it can filter in hardware,
and whether it runs a reader or is transactional.

### 2.3 The protocol core

**API**

```text
Request(request)    send one known command; wait for its reply; return a result
Listen(rule)        a stream of matching messages: logging rows, the bus monitor
Send(request)       a command with no reply (tool present, A1, A5 03)
Raw(bytes)          an unknown command: looked up by its bytes, else the generic rule
```

Results mean what they say: Positive (with the decoded value), Refused (with the code), Timeout,
Cancelled or Faulted. "UnexpectedResponse, keep reading" no longer exists above the core.

**One exchange at a time.** An async gate in the core. The logging loop's hand-over
(`BorrowBusAsync`) becomes taking the gate, rather than an agreement each caller keeps.

**An exchange, step by step**

1. Take the gate.
2. Run anything left in the inbound queue through the checks and log it. A late reply to the
   previous exchange shows up here.
3. Give the device the address rule for this command and, if the addressing class changed, the
   hardware filter.
4. Post the request to the outbound queue with its reply plan.
5. Take messages from the inbound queue until the deadline, and run each through the checks (2.5).
   "Still working" extends the deadline.
6. On timeout, send again if the table says a resend is safe and attempts remain.
7. Return the result and release the gate.

The deadline is wall-clock time from the command's timing, not "read timeout × attempts". A dropped
packet never reaches the core, so it can never be mistaken for silence.

**Keep-alive.** A timer in the core sends tool-present when the bus has been idle for 2 s and the
command sets have switched keep-alive on. It sends only between exchanges, through the gate. The
`notifier.Notify()` calls scattered through loops go away.

**Keep-alive in the code (step 6).** The `Notify()` calls and `ToolPresentNotifier` are gone, but
there is no timer yet:

- **Why no timer:** before step 8, the streams, the monitors and `ConfigureDpids` reached the device
  without the gate, and a timer thread could have written in the middle of them. They take the gate
  now, but the interface's own commands (an ELM `STPTO`, the 4x switch) and the raw sends whose
  replies nobody reads still do not. So the check before each send stays.
- **Instead, the core checks before each send it makes:** `Request`, `RequestAll` and the raw
  `SendMessage`. A keep-alive goes out first when all of these hold:
  - keep-alive is on;
  - something other than a keep-alive went out since the last one;
  - 2 s have passed since the last one.
- **The message:** VPW `8C FE F0 3F` (tool present) or CAN `3E` (tester present), sent with reply
  plan None and without the gate.
- **Slow interfaces:** an interface that sends long frames slowly gets one before every send, as
  `Vehicle` forced before. That means no 4x and frames over 600 bytes: the ScanTool LX, MX and SX.
- **On** with:
  - `SuppressChatter` (after the `28`);
  - `UnlockEcu`, at its start, since security access lasts only while tool presents keep coming;
  - the VPW kernel session;
  - the CAN brute forcer's sweep (`ISecurityAccess.KeepSessionAlive`).
- **Off** with:
  - `ExitKernel`;
  - `SetProtocol` when the bus changes;
  - the end of the CAN sweep.
- **Waiting:** a request with `keepAliveWhileWaiting` sends one after each empty receive window, on
  or off, as the old `whileWaiting` callback and `ForceNotify` did. That covers the unlock's seed,
  the upload ack and `Vehicle.Request`.
- **Explicit sends stay where they do a job:**
  - the read kernel's tool present between blocks (`VPWKernelSession.KeepAlive`);
  - `SuppressChatter`'s send right after the `28`;
  - the 4x settle and the ELM listen tricks;
  - `WritePayload`, which asks for one before its 50 ms pause, so the pause still falls between the
    tool present and the block.
- **Long idle gaps** (a user prompt, a wait for a security delay) send nothing. They sent nothing
  before either: the PCM-type prompt comes before the bus is silenced, and the unlock and brute
  force waits had no calls.

**Target and bus.**
- The core holds the current target. It gives the VPW id to `VPW` and the CAN ids to the
  device (`ICanTarget`), which needs them for ISO-TP and its hardware filter.
- `SetProtocol` swaps the active side, VPW or GMLAN, and switches the device.

**In the code (step 5).** `Protocol.Request<T>` runs steps 1 to 7 above, with these limits for now:

- **Gate:** a `SemaphoreSlim`. Requests take it. Since step 8 so do the streams, `Send`, `Raw`, the
  broadcast listen and a monitor run (2.3, step 8). The raw `SendMessage`, the keep-alive and the
  interface's own commands do not.
- **Leftovers:** taken from the queue and checked against the exchange before. A reply to it is
  logged (`Left over from the ... exchange`), the rest only counted. Then the interface's own buffer
  is emptied, as `Query` did, unless the caller passes `clearInterface: false`.
- **Deadline:** still counted in receive windows of the device's timeout for its `TimeoutScenario`
  (`maxTimeouts`, default 5), with at most 50 reads a send, because timing is not in the tables yet.
- **Resend:** at most one more send (`sends`, default 2), as `Query` did, after `maxTimeouts`
  windows with nothing or a CAN reply lost part way. The table's `ResendSafe` is reported, not
  enforced: an `Exchange check:` debug line names a second send of a command it calls unsafe
  (decision 3 is open).
- **Keep-alive:** a `whileWaiting` callback ran between empty windows, as the `ToolPresentNotifier`
  did in each loop. In step 6 it became `keepAliveWhileWaiting` (above).
- **Decoder:** given the reply and refusals. Its result stands, except `UnexpectedResponse` or
  `Truncated` for what the table took as the reply. Then the check takes its verdict back
  (`ExchangeCheck.RejectLast`), the request reads on, and an `Exchange check:` line says the table's
  rule is broader than the decoder's. For a refusal the result is then `Refused`.
- **Results** map onto `ResponseStatus`: Positive is `Success` (or what the decoder says), Refused
  `Refused`, Timeout `Timeout`, Cancelled `Cancelled`, Faulted `Error` (no send went out, or "still
  working" past 50).
- **Requests the check cannot follow** (a message too short for a service byte, or a command with
  Reply=None) are left to the decoder, as before.

`Query<T>` is retired. Its callers call `Request` with what `Query` gave it: the same receive
windows, address rule and keep-alive, two sends, and the interface's buffer emptied first
(`Vehicle.Request` adds the forced tool present between empty windows, as `Vehicle.CreateQuery`
did; `CanCommands` passes its `Accept*` rules). These pass their own receive windows and sends,
and keep their own retry policy around `Request`:

- the VPW unlock (`UnlockEcu`);
- the kernel block read (`Vehicle.ReadMemory`: one send, the kernel reader retries);
- the kernel upload ack (`SendAndWaitForSuccess`, which replaced `WaitForSuccess`);
- the kernel probe (`GetKernelVersion`);
- the CAN trouble code read (one reply, one receive window, sent once);
- the VIN and serial, read as a sequence of three blocks (`ReadBlockSequence`): each block is one
  request, sent once with one receive window, as before. The check now drops a late reply for another
  block, where the first message from the PCM used to be taken whatever it was;
- the VPW CRC poll (`KernelVerifier`): each poll is one request, sent once, with six receive windows
  and no tool presents between them, as the loop listened. A tool present goes before a poll when
  one is due (since step 6, from the core; before that the verifier sent one before every poll).
  The verifier pauses between polls and gives up after six polls in a row with no answer;
- the brute forcer's VPW seed and key: one send each, four receive windows, as before;
- the PID read the crank relearn polls with (`GetPid`) and the CAN parameter read the CAN logger
  polls with (`ReadCanParameter`): one send, one receive window, as before;
- the test kernel's probes (`Vehicle.TestKernel.cs`), which run only when a `test-kernel.bin` is
  present: one send and one receive window each, as before.

`Protocol.RequestAll<T>` is AllUntilQuiet as a request. It takes the gate and checks leftovers as
`Request` does, sends once, and collects every reply and refusal the check passes until one receive
window with nothing, a time limit, a read limit (300 unless the caller says), or a reply the caller's
`isLast` marks: a list's terminator, or a refusal that settles it. The address rule follows the
table: every module when the command is functional or broadcast (`ReplyFrom.Any`), else the module
asked. A reply the decoder cannot read is read past; a refusal it cannot read is collected as
`Refused`. Callbacks after the send, after each reply and after a dropped message keep the tool
presents and pauses the old loops had for ELM interfaces. On it:

- `SuppressChatter`: every module's reply, for up to a second. It used to stop at the first and
  leave the rest for the next exchange;
- the 4x permission broadcast and the begin-4x listen (500 ms). `A0` and `A1` now list mode `75`
  as a reply, which the parsers always took as a refusal; the decoder tells `E0` and `75` apart. A
  `7F A0` refusal that the parser cannot read (another priority byte) now counts as a refusal and
  keeps the bus at 1x, where it was skipped;
- trouble codes by status (to the terminator or a refusal), and the generic services (stored,
  pending, permanent: up to 10 messages each, ending at a refusal as before);
- supported PIDs: up to 5 messages a block, ending at the first mask. A refusal does not end it,
  since it may be another module's.

These loops did not clear the interface's buffer before, and still do not (`clearInterface: false`).

**In the code (step 8).** What read the bus without a request of its own now does it through the
core, and takes the gate:

- **Streams** (VPW data logging):
  - `StartStream` sends a command with the Stream reply kind (`2A`) with its reply plan, once the
    leftovers are checked as for a request. `RequestDpids` sends one for a single row, or the two
    streaming rates one after the other.
  - `ReadRow` takes one row at a time: the next message the check takes as a reply to the stream
    that the row parser can read. It reads up to four messages and ends at the first window with
    nothing, as `ReadLogData` did. Refusals are logged and read past, since a PCM refuses each
    streaming rate and streams anyway. Other traffic is dropped and only counted, since a stream can
    run for hours; the count is logged when the stream stops or the next one starts.
  - `StopStream` sends the halt, which gets no reply, and empties the queue.
  - **A PCM with no one-row request.** The P08 refuses `2A 01` in every form with code 12
    (sub-function not supported), so the slow logger used to ask for every row and get nothing.
    It now asks once at the start (`Vehicle.TakesOneRowRequests`, where `ReadRow` is told that
    code 12 means no rows will come). After that refusal, each row is taken from stream 1:
    `RequestRowFromStream` (`2A 14`), the refusal (code 23) and one row of each DPID, then
    `HaltRowStream`. The P08 refuses the halt that names DPIDs and keeps streaming, so this halt
    names none (`2A 00`), which the P08 answers `6A 00`. An interface that cannot be told how many
    replies to wait for (the AllPro) cannot take one row of a stream; with such a PCM it stops
    with a message instead (`Device.SupportsRowFromStream`).
  - `Send` is a command whose replies nobody reads, sent between exchanges: the data logger's
    present notification. A command with no reply leaves the stream in flight.
  - No address rule is in force for the rows, as before: they arrive between row reads, when no
    exchange holds a rule.
  - The row reads take the gate one row at a time. A request between two rows (trouble codes while
    logging) never reads a row as its reply; a row in the queue is logged as left over from the
    stream. `LoggingController`'s bus hand-over still pauses the loop and halts the stream, so the
    PCM is not streaming while another reader asks it something.
- **The DPID configuration** (`ConfigureDpids`): each `2C` is a request, sent once, that waits two
  seconds by time (`Request`'s `waitFor`) instead of counting receive windows. Rows from a stream
  that was just halted arrive between it and its answer, and over Bluetooth a read can come back
  early with part of a frame. The check drops the rows, where the loop skipped them by their mode
  byte. A refusal drops the parameter, as before.
- **Monitors:** `BeginMonitor` holds the gate until `EndMonitor`, so a request made while
  `BusMonitor` or `AuxiliaryBusLogger` runs waits for it to stop instead of running with the
  monitor's filters. The VPW monitor's second `BeginMonitor` after a speed change sets monitor mode
  again without taking the gate twice. `Listen` hands out everything the interface passes, unchecked,
  and nothing when no monitor runs. Raw CAN frames still come from `ReceiveCanFrame`.
- **Recovery detection:** `ReadBroadcastState` takes the gate around the interface's own listen, so
  no request's address rule is in force while it listens. How to listen stays the interface's: most
  read one receive window, an ELM interface uses its own monitor mode, and some cannot hear the
  broadcast at all.
- **The explorer** (`VpwExplorer`): `Raw` sends what was typed, with the table's reply plan, and
  hands back everything heard until a window with nothing. Nothing is dropped. The debug log names
  each message the check would have dropped. What was already queued is logged as leftovers instead
  of shown as the reply. `Vehicle.SendMessage` and `Vehicle.ReceiveMessage` are gone; `Vehicle.SendRaw`
  calls `Raw`.

Left on the raw path, with the check in shadow mode: `Protocol.SendMessage`, for the sends whose
replies nobody reads. These are the exit-kernel and clear-codes broadcasts, the CAN programming-mode
steps and tester presents, the VPW block write, clearing trouble codes, and the test kernel. They
run between exchanges and could go through `Send`. That is left for later, since it changes nothing
about what is read. The raw `ReceiveMessage` is internal: nothing in the library reads that way any
more, and the tests use it to pin what shadow mode logs. A listener for unsolicited messages between
exchanges (2.5) is not built: recovery detection, its one use, asks for its listen.

### 2.4 The two sides: VPW and GMLAN

Each side is three things: framing rules, a command table, and the builders and decoders.

**Framing rules.** VPW and CAN both follow the OBD-II request and reply rules, so the core is written
once and asks the active side about the differences:

| | VPW | CAN (UDS / GMLAN) |
|---|---|---|
| Service byte | byte 3 (after priority, destination, source) | byte 0 |
| Who it is addressed to | destination byte; F0-FE = functional or broadcast | the transmit id: 7DF or 101+FE = functional, else physical |
| Reply came from | source byte | receive id (checked on each raw frame, or by the interface's ISO-TP) |
| Positive reply | service \| 0x40 | service \| 0x40 |
| Negative reply | 7F and the request mode, then echoed request bytes and a code | 7F, SID, NRC |
| Still working | 7F .. 78 (rare) | 7F SID 78 |

Keeping the framing rules apart from the command table means a CAN module that is not GM could
later reuse the CAN framing with a table of its own.

**What a command definition holds**

```text
Command
  Name            "VPW seed request", for logs
  Matches         service byte (+ sub-function bytes) of the request
  Reply           None | One | Sequence(step, step, ...) | AllUntilQuiet | Stream(until halt)
  From            the addressed module | any module (functional / broadcast request)
  Positive        default: service | 0x40, plus N echoed request bytes; or a custom matcher
  Negative        default: 7F <service>; code table, e.g. 78 = still working (wait on),
                  37 = security delay, 35 = invalid key
  Timing          timeout scenario (the device turns it into milliseconds for its speed);
                  whether "still working" extends the wait
  Resend          safe (idempotent read) | never (a flash write, a key attempt)
  Decoder         optional: reply -> value. Commands without one get a generic result
                  (positive/negative + the payload bytes).
```

Most commands need only the generic rule, and their table entry is one line. A few need code:

- The VPW key reply carries its status inside a positive frame (`67 02 34` allowed, `67 02 35`
  invalid key), so it has a decoder.
- The CAN kernel launch ack has its own matcher.

**Typed requests.** Builders return a request that carries its command definition and decoder
(`Request<T>`), so most sends need no lookup. The raw path looks the command up by its bytes and
falls back to the generic rule. That covers `VpwExplorer`, `BruteForcer` and anything not yet
converted.

**Example table entries**

| Bus | Request | Reply | Positive | Notes |
|---|---|---|---|---|
| VPW | `3F` tool present (broadcast) | None | | Keep-alive |
| VPW | `28 00` disable comms (broadcast) | AllUntilQuiet, any module | `68 00` | Replaces the `SuppressChatter` loop |
| VPW | `27 01` seed | One | `67 01` + seed | Decoder handles `67 01 37` (unlocked or delay) |
| VPW | `27 02` key | One, never resend | `67 02` + status | Decoder maps 34/35/36/37/33 |
| VPW | `3C nn` read block | One | `7C nn` | |
| VPW | `34` upload request | One | `74` | |
| VPW | `36` upload block | One, never resend | `76` | |
| VPW | `35` kernel read | One, custom | `36` data block (priority 6D) | Reply is not `35 \| 40` |
| VPW | `A0` 4x permission (broadcast) | AllUntilQuiet, any module | `E0`, or `75` (a refusal) | Replaces `RequestHighSpeedPermission`'s loop |
| VPW | `A1` begin 4x (broadcast) | AllUntilQuiet, any module | `75` (a refusal) | Only refusals come back; collected for 500 ms |
| VPW | `2A` start stream | Stream until `2A 00` | log rows | Logging |
| CAN | `27 01` / `27 02` | One | `67 01` / `67 02` | NRC 37 = delay, 35 = invalid key |
| CAN | `1A did` / `3B did` | One | `5A did` / `7B did` | |
| CAN | `10 02`, `28`, `A5 01` (sent to all nodes) | One, from the PCM | `50`, `68` or `60`, `E5` | Only the PCM's response id is received |
| CAN | `A5 03` | None | | No positive reply, by GMW3110 |
| CAN | `34` / `36` copy block | One | `74` / `76` | |
| CAN | `36 80` executing block | One, never resend | `99` (kernel started) or `76` | `76` from boot loaders that ack every block alike |
| CAN | `35` memory read | Sequence | `75` ack, then `36` data | Replaces the custom filter in `ReadMemoryBlock` |
| CAN | `3D xx` kernel query | One | `7D xx` | |
| CAN | `20` return to normal | One | `60` | Not the unsolicited `98` |
| CAN | `04` clear codes (7DF) | None (replies ignored) | | |

A request with no entry gets the generic rule (one reply, service | 0x40 or 7F) and a debug line
naming it, so missing entries show up in logs instead of failing.

**In the code (step 4).** The types are in `Messages/CommandDefinition.cs`: `CommandDefinition`,
`ReplyStep` (the service bytes a positive reply may start with, and how many request bytes it
echoes), `CommandTable` (lookup by the request's bytes; the longest sub-function wins) and
`Framing`. The tables are `VPW.Commands` and `GMLAN.Commands`, with `VPW.FramingRules` and
`GMLAN.FramingRules`, in `Messages/VPW.Commands.cs` and `Messages/GMLAN.Commands.cs`. Two flags
stand in for decoders until step 5: `DecoderDecides`, for a command whose positive reply can carry
a failure (VPW key, kernel erase) or whose refusal is data (CAN `1A`), and `ResendSafe`. Timing
is not in the tables yet; each request's receive windows and the device still own it.

### 2.5 The state machine

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Idle: send, Reply=None (tool present, A1, A5 03)
    Idle --> Awaiting: send, Reply=One or Sequence
    Idle --> Collecting: send, Reply=AllUntilQuiet
    Idle --> Streaming: send, Reply=Stream
    Awaiting --> Awaiting: other traffic, dropped and counted
    Awaiting --> Awaiting: still working, deadline extended
    Awaiting --> Awaiting: sequence step matched, next step
    Awaiting --> Awaiting: deadline passed and Resend=safe, sent again
    Awaiting --> Idle: positive, refused, timeout, cancelled or faulted
    Collecting --> Idle: quiet window or time limit, all replies returned
    Streaming --> Streaming: row returned
    Streaming --> Idle: halt sent, queue emptied
    Idle --> Idle: unsolicited message, to a listener if one is registered, else logged
```

Each received message goes through the checks in this order. The first runs in the device's
reader; the rest run in the core.

1. **Address** (device): not addressed to us, or from the wrong module. Drop and count.
2. **Refusal:** a negative reply to the request's service. "Still working" extends the deadline; any
   other code completes the exchange as Refused, with the code.
3. **Reply:** matches the positive rule (or the current sequence step). Complete, or move on to the
   next step.
4. **Late:** matches the previous exchange's reply. Log it and drop it.
5. **Anything else:** drop and count, with one debug line.

Checks 2 to 5 are `ExchangeCheck` (`ExchangeCheck.cs`). Details the injected-traffic tests pin
down:

- A send whose command gets no reply (tool present, `A5 03`, the CAN clear-codes broadcast, the
  VPW stream halt) leaves the exchange in flight as it was. Stream rows still on their way after
  the halt belong to the stream until the next request.
- A command with one answer (One, Sequence) is over once its reply or a refusal comes. Anything
  more for it, such as a duplicate reply or a second acknowledgement, is late. Broadcasts and
  streams take every reply until the next request, refusals included.
- A VPW refusal repeats the request, so one that repeats the previous request (`7F 3C 08 31`
  while `3C 0A` is in flight) is late, not a refusal of this one. One that repeats neither is taken
  as this one's. A CAN refusal repeats only the service, so a refusal meant for the previous
  request of the same service cannot be told apart and refuses this one.
- A reply to the request before the previous one is "anything else", not late.

**Shadow mode (step 4, now the raw path only).** In step 4 the core ran the check on every
message `ReceiveMessage` returned and acted on none of it; `Query` reported each parser verdict
back, and a debug line starting `Exchange check:` marked where they disagreed. Since step 5 the
check decides for requests, so shadow mode is left only on the raw path, for callers not moved
yet. Since step 8 that is the raw sends and the internal receive the tests drive (2.3). It writes an
`Exchange check:` line when:

- a caller reading the device itself took a message the check would drop;
- a request has no table entry (once per service and first sub-function byte), on either path.

Requests add two more: a decoder that cannot read what the table took as the reply, and a second
send of a command the table calls unsafe to resend. `Raw` (the explorer) writes one for each message
it hands back that the check would drop, and a stream started with a command the table does not
call a stream writes one. A clean read writes none. Nothing is logged while a bus monitor runs.

**Tested with injected traffic.** `Tests/ExchangeStateMachineTests.cs` stands in for an in-car
log. Short TX/RX scripts drive the check with chatter, late and duplicate replies, refusals of this
request and of others, "still working", truncated and garbage messages, broadcasts, streams,
unsolicited messages and bus switches. A seeded run of 20,000 random messages checks every verdict
against the rules. Through the core, with the real parsers, the tests pin what a request does with
the traffic; `Tests/VPWRequestTests.cs` does the same for the VPW loops moved onto requests.

Step 4 found five places where the parsers and the check disagreed. The first two were fixed in
the parser on develop by #233 (2026-12-28), after a late reply to the previous operation's
clear-codes broadcast made PCM detection fail. Step 5 makes the check's verdict the
one that counts for the other three:

| Traffic | Before step 5 (the parser decided) | Since step 5 (the check decides) |
|---|---|---|
| VPW block read (`3C`): any other message from the PCM | Fixed by #233: reads on (before: Error, the read failed) | Other: read on |
| VPW block read: the late reply for another block | Fixed by #233: reads on (before: Success, took the other block's value) | Late: read on |
| VPW refusal of this request, where the parser calls it Refused (upload request) | reads on, times out, sends again; the caller got Error | Refused: ends it at once |
| CAN: a refusal of another service (`7F 1A 31` during `3D 00`) | Error: the query fails | Other: read on |
| CAN: `7F xx 78` past the core's limit of 50 | Error (kernel queries): the query fails | Error, after waiting through 50 |

Refusals that `Query` used to read past now end the request with `Refused`. One caller gains from
that: `CanCommands.SeedQuery` returns Refused for a security delay (`7F 27 37`) so that `Unlock`
waits it out and asks again, but `Query` read past Refused, so the caller only ever saw Error and
gave up.

The VPW unlock changes in one place. Before step 5, a key reply that never came ended the unlock,
while a mangled one started over with a fresh seed. The check drops a mangled frame, so the two
look the same, and both now start over (at most three rounds, within the unlock's time limit).

The broadcasts moved onto `RequestAll` change in two places. `SuppressChatter` collects every
module's reply, where it used to take the first and leave the rest queued. A `7F A0` refusal of the
4x permission that the parser cannot read is a refusal, where it was skipped. Trouble codes and
supported PIDs read as before. The begin-4x listen still never stops the switch: its parser answers
Success for a refusal, and the code that would act on one tests for the opposite. That is left as
it was; stopping there, after the modules have switched, would leave the interface at 1x.

The last loops moved change little:

- **CRC poll.** When the message it read was not its range's CRC (a late reply for the range
  before, say), the loop sent the next poll at once. Now the request reads past it and keeps
  listening, so the kernel is not asked again while it is busy. The table cannot tell one range's
  `7D 02` from another's, so it takes the late one as the reply; the decoder rejects it, and an
  `Exchange check:` line says so. A poll that cannot be sent now counts as one with no answer, so a
  link that has gone ends the check after six, where the loop tried again without end.
- **Brute forcer seed and key, `GetPid`, `ReadCanParameter`.** Each message that was not the reply
  used up one of the loop's reads; now the check reads past it and only empty windows count. A
  refusal ends the seed or the key at once, with the result running out of reads gave (Failure,
  NoResponse). A send the interface fails is no longer tried again at once (up to ten times) by
  `GetPid` or the brute forcer: the poll fails, and the brute forcer counts a failure as it does
  a missing reply.

**The E38 kernel's first `20`.** The E38 kernel answers its first `20` (return to normal) with a
bare `98` and nothing more. The request waits out its windows (about 1.5 s with 3 windows), sends
`20` again, and gets `60`, as before step 5. Taking `98` as the kernel's answer to `20` would save
the wait. That is a table decision; it is not made here.

### 2.6 Filtering, in three stages

| Stage | Where | Granularity | Cost to change |
|---|---|---|---|
| Hardware filter | Interface | Addressing class: physical reply to the tool, functional replies, monitor | A round trip on serial interfaces, so it changes only when the class changes |
| Address check | Device reader, at line speed | Each command's From and the current target | None: the core swaps the rule |
| Exchange check | Core | Service, sub-function, sequence step, refusal codes | None |

The hardware filter saves work on the serial link, which software cannot. The address check makes
behaviour the same on every interface. The exchange check is what the parsers do today, done once.

For the ELM interfaces the reply plan supplies what they guess today: `R:0` for Reply=None, `R:n` for
a known count, and no count (wait out the timeout) for AllUntilQuiet. That removes the
`TimeoutScenario`-to-count switch and the tool-present byte match.

Done in step 6. `CommandDefinition.PlanFor` gives the plan from the table, and the core hands it
over with every send:

| Reply kind | Plan | Examples |
|---|---|---|
| None | `R:0` | Tool present, `A5 03`, the stream halt (`2A 00`) |
| One | `R:1` on VPW. No count on CAN: a module may answer `7F xx 78` first, and the STN counts it as a reply | VPW block read, CAN `1A` |
| Sequence | The number of steps | CAN kernel read `35`: `R:2`, the acknowledgement and the data, as `ReadMemoryBlock` sent before |
| AllUntilQuiet | No count | `28`, `A0` |
| Stream | The table's count | VPW `2A 01` (one row): the number of DPIDs that are not `FF` padding. A streaming rate (`2A 14`, `2A 24`): the refusal and one row of each DPID that is not `00` padding, so the STN takes one row of the stream |
| Unknown command | As One | |

The ScanTool is the only interface that uses the plan, and since 2026-12-29 it has no CAN path, so
the CAN rows apply to no interface today. They stay in the table for any interface that counts
replies on CAN.

The raw path and the streams look their command up the same way, so the streams get their counts
from the table too. What changes on VPW:

- **AllUntilQuiet commands now get no count.** They had `R:1`, so the STN stopped at the first
  module's reply and the rest were never heard. Now it collects replies until the bus is quiet.
  These are:
  - the `28`;
  - the 4x permission and begin-4x broadcasts;
  - clearing trouble codes;
  - the trouble code reads;
  - mode `01` (supported PIDs).
- **The stream halt (`2A 00`) gets `R:0`.** It had `R:1`; `StopDpidStream` empties the queue
  after it anyway.
- **A streaming rate gets a count (2026-12-29).** It had none, which on the STN means listening
  until the bus is quiet, and a running stream never is. The ScanTool never streams, but the slow
  logger takes each row of a PCM with no one-row request (the P08) from stream 1: it starts it,
  takes the refusal and one row of each DPID, and halts it. See "A PCM with no one-row request"
  in 2.3.
- **The data-logging scenarios** (`DataLogging1` to `4`) no longer set the count; the request does.
  The slow logger set `DataLogging{n}` from its number of DPID groups, which is the request's number
  of DPIDs that are not `FF`, so its counts do not change.

The `ScanTool` driver no longer looks at `TimeoutScenario` for a count. A send with no plan, from a
caller outside the core, gets `R:1` on VPW and no count on CAN.

### 2.7 Threading rules

- **Never wake a waiting caller on the reader thread.**
  - If a caller resumes there, its next send waits for the transport the reader is holding, and the
    device deadlocks against itself.
  - The queues must complete waits asynchronously. `System.Threading.Channels` does this, and
    supports netstandard2.0, which `PcmLibrary` targets. The alternative is a
    `TaskCompletionSource` created with `RunContinuationsAsynchronously`.
- **Logging from the reader must not block.** Each front end's `ILogger` needs checking for
  synchronous calls onto a UI thread.
- **The base's lock is taken only by the base's public methods,** never by driver code.
- **Driver state is touched by the reader and the writer only while holding the transport.** That
  covers buffers such as OBDX's `pendingRawCanFrames` and the current speed. Settings the base reads
  without it are changed with the reader paused.

### 2.8 Unlock, as an example

```text
seed = Request(VPW seed)      -> Positive(seed) | Refused(37: delay) | Timeout
key  = Request(VPW key, seed) -> Positive(status 34) | Positive(35 invalid, 36, 37) | Refused | Timeout
```

- Other modules' `68 00` never reach the core: the address check drops them in the reader.
- Anything else from the PCM that is not `67 02` or `7F 27` is dropped by the exchange check.
- A second key reply arriving after a timeout is logged as late.
- What is left in `UnlockEcu` is policy: how many attempts, when to wait out a delay, and whether a
  lost reply means "send a fresh seed request".

### 2.9 What stays, what moves, what is new

**Stays where it is**

| Piece | Note |
|---|---|
| Operations, `IKernelSession`, `IPcmCommands` | Unchanged |
| Drivers' decoding and framing, `IsoTpTransport`, `IPort`, the J2534 wrapper | Called by the reader and writer instead of by the caller |
| `BusFilter` / `BusFilters`, `ICanTarget`, `IRawCanMonitor`, `SetVPWSpeed`, `BeginMonitor`, `Initialize` | Device mechanisms; the core decides when to call them |
| Address check (`Enqueue` and its predicate), the inbound queue, `DroppedMessageCount` | Stay in the device base; the queue becomes thread-safe and bounded, and the core sets the rule |
| `Message`, `Target`, `CanId`, `BlockId`, `DeviceId` / `Priority` / `Mode` | Unchanged |
| Builder methods in `Protocol.*` and `Gmlan` | Code stays; the classes are renamed (section 4) |
| `TimeoutScenario` | Still how the device works out a duration for its speed; no longer doubles as a reply count |
| Recovery policy in the command sets | E.g. "key refused: get a fresh seed and try once more" |

**Moves**

| What | From | To |
|---|---|---|
| Choosing the address rule (`RepliesFrom`, `FilterInbound` scopes, `CanCommands.Accept*`) | `Query`, `MessageFilters`, `CanCommands` | Core, from the command table and the current target |
| `ReceiveMessage` and its `7F xx 78` loop (CAN layout only today) | `Device` base | Core, as "still working extends the deadline", for VPW and CAN |
| Send, read, count timeouts, resend | `Query<T>` | Core; `Query` retires |
| "Is it mine?" (`UnexpectedResponse`, `TryVerifyInitialBytes`, `DoSimpleValidation`) | Parsers | Command tables; parsers keep only the decoding and become decoders |
| `WaitForSuccess`, `ReadMemory`, `SuppressChatter`, the CRC listen, the 4x permission, the unlock loop | Command sets, `KernelVerifier` | Reply kinds in the table; policy stays behind |
| `R:n` from `TimeoutScenario`, the `8C FE F0 3F` match | ScanTool driver | Reply plan. Done in step 6 |
| Keep-alive timing | `ToolPresentNotifier` and its callers | Core timer. Step 6 moved it to the core as a check before each send, without the timer (2.3) |
| Current target (`TargetVPWId`, `ToolId`, `SetTarget`, `CanTargetScope`) | `Protocol`, `Vehicle` | Core |
| Holding `Device` | `Vehicle`, `CanCommands`, `KernelVerifier`, `BruteForcer`, `BusMonitor`, `ToolPresentNotifier`, `Query` | Core only. Since step 7 the compiler enforces it outside `PcmLibrary` (2.1) |
| Raw `SendMessage` / `ReceiveMessage` on `Vehicle` | `Vehicle` | Core's raw path. Gone in step 8: logging reads a stream, and `VpwExplorer` calls `Raw` through `Vehicle.SendRaw` (2.3) |
| Construction | Six front ends: `new Vehicle(device, new Protocol(), ...)` | `new Vehicle(new Protocol(device, logger), ...)` |

**New**

| What | Why |
|---|---|
| Protocol core: `Request`, `Listen`, `Send`, `Raw`, exchange gate, deadlines, keep-alive timer | The state machine. Step 8 added `Listen`, `Send`, `Raw` and the stream calls (`StartStream`, `ReadRow`, `StopStream`); the deadlines are still receive windows, except `Request`'s `waitFor` (2.3) |
| Command definition type and one table for each side | What each command expects back |
| Framing rules for VPW and CAN | The only VPW/CAN difference the core sees |
| `Request<T>` | Builders tag their command, so most sends need no lookup |
| Reader loop in the device base: start, stop, pause, fault | Empties the interface as data arrives; drops at line speed |
| Outbound queue with a reply plan and a completion for each item | The device owns all writes; ELM stops guessing. Step 6 hands the plan over with each send, with no separate queue (2.2) |
| Interface reply slot in the device base | The device's own commands get their replies without racing the reader |
| Public wrappers for the device's own commands | Pause the reader around configuration |
| Ring buffer of dropped packets | Debug log on failure |

**Goes away**

- The read-past-filtered loops in J2534, SLCAN, OBDX and AVT (from #201 and before): the reader
  keeps reading regardless.
- `Query<T>`, `MessageFilters`, `ToolPresentNotifier`, and `ClearMessageQueue` before each exchange
  (leftovers are checked and logged instead). `Query<T>` went in step 5, `ToolPresentNotifier` in
  step 6.
- The hand-rolled receive loops in `ConfigureDpids`, `ReadLogData` and `VpwExplorer`, and
  `Vehicle.SendMessage` / `Vehicle.ReceiveMessage`. Gone in step 8.

## 3. Getting there safely

Every step is tested on hardware with J2534, OBDX, AVT, ScanTool and SLCAN interfaces before the next. Steps marked
"none" are meant to change no behaviour.

| Step | Work | Behaviour change |
|---|---|---|
| 1 | Add the core as a pass-through with today's `SendMessage` / `ReceiveMessage`. Every holder of `Device` switches to it; the six front ends construct it. Make the device's inbound queue thread-safe. | None. Every direct call now passes through the core. |
| 2 | The core takes over setting the address rule from `Query`, and the `7F xx 78` handling from `ReceiveMessage`. | None. |
| 3 | Background reader, one driver at a time, port lock first: SLCAN (gains most, simplest protocol), then J2534, OBDX, AVT. ELM unchanged. | Interfaces emptied continuously; read-past loops removed. A CAN reply that breaks part way is resent once the module stops sending, not after 5 s. |
| 4 | Command tables and framing rules in **shadow mode**: the core logs what it would accept or drop next to what the parsers decide. Unit tests from real and injected traffic (section 2.5). | None. Mismatch lines show where a table is wrong. |
| 5 | Turn the exchange check on. `Request` API; move every `Query` caller and the hand-rolled loops onto it; parsers become decoders. | Hand-rolled loops removed. Done (2026-12-29). `Query` is retired; every request goes through `Request`, or `RequestAll` (AllUntilQuiet) for the broadcasts, trouble codes and supported PIDs (2.3). The parsers serve as the decoders: a request hands them only what the check took. Their own "is it mine?" checks stay; several go further than the table can (the CRC's range, the PID, the block id), and a disagreement is an `Exchange check:` line. Not yet tested on hardware: the 4x paths, supported PIDs, the brute forcer and `GetPid` (the crank relearn). |
| 6 | Outbound queue with reply plans (ELM `R:n` from the table); keep-alive timer in the core. | ELM stops guessing; `Notify()` calls removed. Done (2026-12-29), with two departures from the design. The plan goes with each send, with no separate queue (2.2). The keep-alive is a check before each send, with no timer, until step 7 puts everything behind the core (2.3). The counts are in 2.6. On the ScanTool the keep-alive adds one tool present between the unlock's seed and key: it sends one before every send while keep-alive is on. Not yet tested on hardware: the CAN brute forcer's keep-alive, the AllPro, and the 4x paths. |
| 7 | Make the device's send and receive reachable only from the core. | None; the compiler stops new direct calls. Done (2026-12-29): the send, receive and setup members are `protected internal`, the tests are a friend assembly, and `AuxiliaryBusLogger` reads its second interface through a core of its own (2.1). |
| 8 | Streams and unsolicited listeners on the core: logging, bus monitor, recovery detection. | Logging and the monitor read from the queue. Done (2026-12-29), as 2.3 describes. Data logging is a stream on the core (start, rows, halt), and `ConfigureDpids` is a request that waits by time. The monitors hold the gate while they listen, recovery detection listens through the gate, and `VpwExplorer` uses `Raw`. A listener for unsolicited messages is not built (2.3). Known, and as before: an OBDX over a Bluetooth link that has sat idle can answer a command after the driver has given up, and nothing clears that late reply, so each later command takes the reply to the one before. Not yet tested on hardware: streaming logging (`FastLogger`), recovery detection, `VpwExplorer` and a VPW monitor. |
| Later | Drivers move from the port lock to the full split (reader is the only reader), where the port lock shows problems. | None visible above the device. |

**Writes.** Not yet tested on hardware: a write that changes the image, a VPW write that erases,
and a boot-loader write.

## 4. Naming

New names write bus acronyms in capitals: VPW (Variable Pulse Width), GMLAN (General Motors Local
Area Network).

| Today | Becomes |
|---|---|
| `Protocol` (the VPW builders and parsers) | `VPW`, freeing `Protocol` for the core. Done in step 1. |
| `Gmlan` | `GMLAN`. Done in step 1. |
| `CanKernelUploadProtocol` | Part of the GMLAN side |
| `VpwKernelSession.cs` (the class is already `VPWKernelSession`) | `VPWKernelSession.cs` |
| `VpwExplorer` project | `VPWExplorer` |

The two sides are plain `VPW` and `GMLAN` rather than `VPWProtocol` and `GMLANProtocol`:
`GMLANProtocol` is already taken, by an enum in `Messages/CanKernelUploadProtocol.cs` and a
`PcmInfo` property of that type.

Existing names that do not follow the rule are left as they are until there is a reason to touch
them: `GmlanTests`, `CanId.GmlanAllNodesRequest`, `GmlanPollingLogger`.

Whether CAN gets the same treatment (`CanCommands`, `CanId`, `CanKernelSession`,
`BusProtocol.Can500k`) is open.

## 5. Decisions

### Settled

1. The state machine is a protocol core between the command sets and the device, and is the only
   holder of the device.
2. The device owns the whole communication layer. The boundary is an inbound queue and an outbound
   queue.
3. A background reader in the device base empties the interface. The address check runs in the
   reader at line speed, even when the interface filters in hardware.
4. One exchange at a time, enforced by a gate in the core.
5. VPW and GMLAN in capitals in new names.
6. PR #201 was closed on 2026-12-12. The readers replace its driver loops, and its unlock tests
   become table tests.

### Open

1. **Lookup by bytes, or builders tag their request.** Recommended: both. Builders tag, and the byte
   lookup catches the raw path and anything untagged.
2. **Unknown commands.** Recommended: the generic rule plus a debug line. Alternative: refuse to send.
3. **Who owns retries.** Recommended: the table says whether a resend is safe and how many; the
   command sets own recovery that needs judgement (fresh seed, re-unlock, kernel probe). Step 5
   keeps the resends as they were and logs a second send of a command the table calls unsafe. The
   step 4 table marks the VPW upload request (`34`) and the CAN request download (`34`) unsafe,
   though the examples in 2.4 do not say "never resend" for them; settle those with this.
4. **Hardware filters per addressing class, not per command.** Recommended, for serial round-trip
   cost.
5. **`67 01 37`** (unlocked, or delay active) stays a decoder decision; the table cannot tell them
   apart.
6. **Port lock or full split per driver.** Recommended: port lock first, full split where it shows
   problems. In step 3 the full split turned out simpler for SLCAN, J2534 and OBDX: once the
   interface is ready the reader is its only reader. OBDX device replies (transmit acks, settings
   answers) go to a reply queue that the driver's own commands wait on, and AVT does the same.
   J2534 calls into the vendor DLL one at a time, under a lock in the wrapper, because the standard
   does not promise a DLL can be called from two threads at once. Some adapters take tens of
   milliseconds over every `ReadMsgs`, even with a zero timeout, so a J2534 reader that read all
   the time made each send wait for the lock. The J2534 reader therefore
   reads only while something waits for traffic (a receive, a CAN monitor, or software ISO-TP part
   way through a message or waiting for Flow Control). The adapter buffers whatever arrives
   meanwhile.
7. **Reader wake-up.** Polling as OBDX does today, or the port's data-received callback where there
   is one. Step 3 polls: the queue size on serial ports (a blocking read with a timeout leaves a
   read running on some ports, which takes the next bytes), and a zero-timeout `ReadMsgs` on J2534.
   Within 500 ms of traffic the reader checks continuously, yielding between checks; after that it
   sleeps a millisecond between checks.
8. **Keep-alive.** Between exchanges only (recommended), or also during long waits on VPW when the
   interface is not ELM. Step 6 keeps the tool presents during long waits where the loops had them
   (`keepAliveWhileWaiting`), so this stays open. It checks before each send rather than on a timer
   (2.3).
9. **Inbound queue limit,** and whether to drop the oldest or the newest when it is full.
10. **CAN naming,** as in section 4.
