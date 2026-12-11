# PCM Logger

Watch and record live data from your PCM. This page describes the PCM Logger you are running.

1. [What it does](#what-it-does)
2. [Quick start](#quick-start)
3. [The window, tab by tab](#the-window-tab-by-tab)
4. [Recording and playing back logs](#recording-and-playing-back-logs)
5. [Profiles](#profiles)
6. [Dashboards](#dashboards)
7. [On an Android phone](#on-an-android-phone)
8. [Troubleshooting](#troubleshooting)
9. [Where things are kept](#where-things-are-kept)

---

### What it does

PCM Logger reads live data from a supported GM PCM through an OBD2 interface (for example an OBDX Pro or an OBDLink adapter, or a J2534 device) and shows it as numbers, gauges and strip charts. It can record what it reads to a CSV file and play a recording back later.

> **Logging only reads.** PCM Logger never writes to the PCM's flash and has no flashing functions. (**Clear Codes** on the Trouble Codes tab sends the standard clear-trouble-codes request and asks you first.) Use PCM Hammer for reading and writing flash.

The PCMs that can be logged are listed in the Supported PCMs table in the PCM Hammer help and ReadMe.

### Quick start

1. On the **Configuration** tab press **Select OBD2 Device…**. Choose **Serial port** or **J2534**, pick your interface (or press **Auto Detect**) and press **OK**. **Test** checks that the interface answers. **Enable 4x communication** is ticked by default and makes VPW logging faster.
2. Press **Connect** in the top row. The logger finds the PCM, asks which parameters it supports and loads the profile you used last (the built-in **Overview** the first time). With **Auto start logging** ticked (the default) it begins reading at once; otherwise press **Start Logging**.
3. Watch the data on **Live Values**, the **Dashboard** or **Monitors**.
4. Press **Record** to capture and **Stop Recording** to finish, then **Save Log** to choose where to keep it (see [Recording and playing back logs](#recording-and-playing-back-logs)).
5. Press **Disconnect** when you are done. Do not unplug the interface while it is logging.

### The window, tab by tab

On the desktop, hold **Alt** to see a letter underlined on each button and tick box on the screen; Alt and that letter press it (for example Alt+C connects and Alt+L starts or stops logging).

#### Top row

**Connect / Disconnect**, **Start Logging / Stop Logging**, **Record / Stop Recording** and **Save Log**, which keeps the last recording once it has stopped. The title bar shows the current profile, what the logger is doing (Logging, Recording or Playback) and a `*` when the profile has unsaved changes. The line along the bottom shows status messages.

#### Configuration

- **Devices**: **Select OBD2 Device…** chooses the interface for the PCM. While **Auxiliary bus** is ticked under View, **Select Auxiliary Device…** chooses a second interface for aftermarket CAN sensors (see [Auxiliary Bus](#auxiliary-bus)).
- **Paths**: **Set Log Folder…** chooses the log folder, where **Save Log** starts and auto-save recordings are written; **Open Log Folder** shows it.
- **View**: which tabs are shown (Debug, Dashboard, Monitors, PIDs, Zoom), **Auxiliary bus** (off by default; see [Auxiliary Bus](#auxiliary-bus)) and the **Theme** (System, Light or Dark). These choices are remembered.
- **Options**: **Auto start logging**, and **Auto-save**: record automatically only while the accelerator pedal is above 80, knock retard is above 0, or the cruise Set button is pressed. Each needs its parameter ticked on the Parameters tab, and the two seconds before are kept.

#### Parameters

Everything the PCM can report. **Enable** logs a parameter, **Zoom** shows it large on the Zoom tab, and **Units** picks its units. Type in the search box to filter and click a column heading to sort.

- Rows that look dimmed are parameters this PCM said it does not have; they cannot be ticked.
- Rows that are ticked and locked are needed by the dashboard on screen (hover to see why).
- The profile buttons (**New Profile**, **Open Profile**, **Save Profile**, **Save As…** and **Recent**) are described under [Profiles](#profiles).

#### Auxiliary Bus

Shown while **Auxiliary bus** is ticked under View, which also switches the second bus on. It lists the parameters that aftermarket CAN sensors (for example an AEM wideband) broadcast, with a **Units** choice for each (remembered) and the bus each one needs. Choose the second interface with **Select Auxiliary Device…** on the Configuration tab; it must be different hardware from the PCM's interface. The line at the top of the tab says what the auxiliary bus is doing; it starts when the PCM is connected.

#### Live Values

The enabled parameters with their current values and units, plus **Query time**, how long one full pass of reading took.

#### Debug

Timestamped messages and the raw traffic between the logger and the PCM. Useful when something will not connect; copy it when asking for help.

#### Dashboard

Gauges. See [Dashboards](#dashboards).

#### Monitors

Strip charts, each with several traces. Choose a monitor from the list at the top left. **Window** − and + (or the mouse wheel) change how many seconds are shown, **Pause** freezes the chart, and **Traces** shows or hides individual traces. Hover over the chart to read the values at that moment. The line under the toolbar summarises the monitors ("2 monitors, 10 traces, 10 shown, 0 unbound"). **Clear Log** empties the chart and **Load Log…** plays back a saved recording (see below).

#### Zoom and PIDs

Optional (tick them under **View**). Zoom shows the parameters flagged Zoom as a big readout; PIDs is a side list of the live values.

#### Trouble Codes

Connect first. **Read Codes** lists any stored codes, with a description where the logger has one, and says "No trouble codes." when there are none; **Clear Codes** asks before clearing them.

### Recording and playing back logs

- **Record** becomes available once logging is running. The status line counts frames while recording ("Recording frame 1,234") and says how many were recorded when you stop.
- A recording is kept in a temporary folder until you press **Save Log**, which asks where to save it, starting in the log folder. Starting another recording, or closing the window, while a recording is unsaved asks **Save**, **Discard** or **Cancel**. If the save fails, the recording is kept and you can press **Save Log** again.
- Auto-save recordings, and every recording on the phone, go straight into the log folder.
- If the logger closes unexpectedly while recording (a crash, or the computer losing power), what was recorded is still in the temporary folder (see [Where things are kept](#where-things-are-kept)). The next time the logger starts it says so and offers to **Save…** each recording, **Delete** them (after asking again), open the folder, or leave them for later with **Not now**. Nothing is deleted unless you choose Delete. The last few seconds before the crash may be missing.
- Each recording is a CSV file named `PcmLog_` followed by the date and time, with one row per frame and one column per enabled parameter (for example `PID 000C: Engine Speed (RPM)`). It opens in a spreadsheet.
- **Playback:** on the **Monitors** tab press **Load Log…** and choose a CSV (stop logging first; the logger says so if you forget). Every column becomes a trace. Move through the log with the slider or the buttons beside it: to the start, one frame back, play / pause, one frame forward and to the end. Play runs at the log's own speed. After clicking the chart, Left and Right step one frame, Home and End jump to the ends, and Space plays or pauses. The times shown are time into the recording.
- Starting to log again leaves playback and returns to live data.

### Profiles

A profile is the set of parameters (and their units) you want to log. Profiles are `.LogProfile` files.

- On connect the logger loads the profile you opened or saved last. If there is none, or its file is missing, damaged or has nothing this PCM supports, it loads the built-in **Overview** profile instead.
- **New Profile** starts empty; tick the parameters you want. **Open Profile** and **Recent** load a saved one; **Save Profile** and **Save As…** write it. A profile with unsaved changes shows a `*` in the title bar, and closing the window asks whether to save it.
- If a profile mentions a parameter this PCM or operating system does not have, the others still load and the logger tells you which one was skipped.

### Dashboards

- The **Dashboard** button (it shows the dashboard's name, with a `*` when it has unsaved changes) opens a list of your saved dashboards. **Default (built-in)** is always first. **Load from file…** opens one from anywhere, including a TunerPro `.adx` dashboard, and **Open dashboards folder** shows where they are kept. An imported `.adx` counts as unsaved until you save it, so switching to another dashboard asks first, and so does closing the window while a dashboard has unsaved changes.
- **Add Gauge…** adds a gauge. Double-click a gauge to edit it or choose its parameter, drag it to move it, and right-click to remove it. A gauge with no parameter shows dashes until you bind one.
- **Save…** asks for a name, and you can pick an existing dashboard from the list to replace it. The built-in Default is rewritten each time the logger starts, so keep your own under another name.
- Parameters a dashboard needs are ticked and locked on the Parameters tab while it is on screen.
- The dashboard file format is described in `Docs/pcmlogger-file-format.md` in the source.

### On an Android phone

The phone version has the same engine with a touch layout: tabs along the bottom (**Live**, **Params**, **Dash**, **Monitors**, **DTCs**, **Debug** and **Help**) and the settings in the menu behind the **☰** button at the top right. Pair a Bluetooth interface in Android's Bluetooth settings first, then choose it with **Select OBD2 Device…**. Recordings are saved straight into the log folder, with no Save Log step; on the phone the log folder is in the app's own storage unless you choose another with **Set Log Folder…** (the menu shows where it is). Playback has the slider only, and there is no auxiliary bus on the phone. This help page is the **Help** tab at the right-hand end of the bottom row.

### Troubleshooting

| You see | What it means |
|---|---|
| No interface selected | Choose a device with Select OBD2 Device first. |
| No PCM found on VPW or CAN / No supported interface found | Check the cable, that the ignition is on, and that you chose the right device. |
| AVT device not found or failed reset | The interface did not answer. For a Bluetooth interface, check it is paired and powered. An OBDX Pro that is also connected to a computer by its USB cable may not answer over Bluetooth until that cable is unplugged. |
| "N parameters are not supported by this PCM" | Those rows are dimmed on the Parameters tab. This is normal. |
| "Parameter X is not supported by this operating system" | A profile mentioned a parameter this PCM lacks. The rest of the profile still loaded. |
| "Unable to load profile …" | The profile file is damaged or empty. Open another, or use New Profile. At connect the logger loads Overview instead. |
| "Logging error: Unable to start logging" | The PCM refused one of the requested parameters. Untick the parameter you added last and press Start Logging again. |
| "Stop logging before loading a saved log" | Press Stop Logging, then Load Log. |
| "Not saved - the recording is kept, press Save Log to try again." | The file could not be written there, for example because it is open in another program. Close it, or choose another name, and press Save Log again. |
| "… is the PCM's interface. The auxiliary bus needs its own." | The auxiliary bus was given the PCM's interface. Choose a second interface with Select Auxiliary Device… on the Configuration tab. |

If something else goes wrong, open the **Debug** tab and keep its contents when asking for help.

### Where things are kept

| What | Where (Windows; on the phone see the menu) |
|---|---|
| Saved recordings | Wherever you save them with Save Log (it starts in the log folder) |
| Auto-save recordings | The log folder shown on the Configuration tab (**Documents** by default) |
| A recording not saved yet | `%TEMP%\PCMLogger\Recordings` |
| Settings | `%APPDATA%\PCMLogger\settings.json` |
| Dashboards | `%APPDATA%\PCMLogger\Dashboards` |
| Profiles (`.LogProfile`) | Wherever you save them; the **Recent** list on the Parameters tab remembers them |
