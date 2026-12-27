## Overview

PCM Hammer and tools support reading, writing, and data logging with General Motors 98+ Black Box, P01, P04, P05, P08, P10, P11, P12, P59, E38, E98 and E54 Powertrain Control Modules (PCMs). E92 for read only.

```
+-----------+--------+-------+---------+----------+---------+-------+--------+-------------+---------+
|           |        |       | Clone   | Segment  | Recovery| Slave |        |             |         |
|PCM Type   | Logging| Read  | Write   | Write    | Write   | Write | Loader | Boot Sector | Kernel  |
+-----------+--------+-------+---------+----------+---------+-------+--------+-------------+---------+
|BlackBox   |        |       |         |          |         |       |        |             |         |
|4 Connector| Yes    | Yes   | Yes     | N/A      | ?       | N/A   | N/A    | Yes         | Assembly|
|P01        | Yes    | Yes   | Yes     | Yes      | Yes     | N/A   | N/A    | Yes         | Assembly|
|P04 (All)  | Yes    | Yes   | Yes     | N/A      | N/A     | N/A   | Yes    | Yes         | Assembly|
|P05a, P05b | Yes    | Yes   | Yes     | N/A      | ?       | N/A   | N/A    | No          | Assembly|
|P05c       | Yes    | Yes   | Yes     | N/A      | ?       | N/A   | N/A    | No          | Assembly|
|P08        | Yes    | Yes   | Yes     | Yes      | No      | N/A   | N/A    | Yes         | Assembly|
|P10        | Yes    | Yes   | Yes     | Yes      | Yes     | No    | N/A    | Yes         | Assembly|
|P11        | Yes    | Yes   | Yes     | Yes      | ?       | No    | N/A    | Yes         | Assembly|
|P12 (All)  | Yes    | Yes   | Yes     | Yes      | Yes     | No    | N/A    | No          | Assembly|
|P59        | Yes    | Yes   | Yes     | Yes      | Yes     | N/A   | N/A    | Yes         | Assembly|
|E38        | Yes    | Yes   | Yes     | No       | No      | No    | N/A    | Yes         | Assembly|
|E54        | Yes    | Yes   | Yes     | N/A      | No      | N/A   | N/A    | Yes         | Assembly|
|E39/E39a   | Yes    | Yes   | Yes     | Yes      | No      | Yes   | N/A    | No          | Assembly|
|E92        | Yes    | Yes   | No      | No       | No      | N/A   | N/A    | No          | Assembly|
|E98		| Yes	 | Yes   | ?	   | Yes	  | ?	    | N/A	| N/A	 | Yes		   | Assembly|
+-----------+--------+-------+---------+----------+---------+-------+--------+-------------+---------+
```

Yes means an operation is supported by the PCM, and tested in PCM Hammer.
No means an operation is possible in the PCM, or not supported.
N/A means the operation is not applicable (eg PCM does not have a slave cpu).

### Hardware
PCM Hammer recommends the OBD XPro GT interface. Buying with [this link](https://obdxpro.com/?ref=pcmhacking) helps support the project.

J2534 is supported. Quality and OEM interfaces generally work well. Cheap interfaces often do not. We can't test them all, so you will need to do your own searching for trusted reports of what is good.

Scantool OBDlink interfaces are VPW only (they cannot be used for CAN PCMs), and are not recommended. We often see issues specific to these interfaces and we cannot test the whole product range. We have seen soft bricks occuring on Black Box PCMs with these due to them being too slow and missing the OK response from the flash write. Be warned. Not Recommended.

### Usage

The PCM Hammer team recommends to flash PCMs on the bench and with a good power supply of around 12.5v to 14v. 
The required current is around 1 amp. Phone chargers and other cheap switch mode power supplies often cause
flash failure due to poor quality power.
Very thin power wires can cause voltage drop under load and cause problems.
Quality lab type power supplies, or charged car batteries with good floating voltages are recommended.

### Android Avalonia Bluetooth

On Android 8 and later, the Avalonia apps request companion-device association the first time a paired
Bluetooth adapter is used. Approve Android's dialog for that adapter; it must be powered and discoverable,
and Android may require Location Services to be enabled. PCM Hammer and PCM Logger are separate apps,
so each needs its own association. Android versions before 8 and devices without companion-device setup
connect without those background privileges. USB connections do not need an association.

During a read, write, or logging session, the foreground service also holds a partial wake lock until the
operation ends. This keeps the CPU awake and consumes battery; it does not keep the display on or guarantee
that Android, the Bluetooth hardware, or the adapter will maintain the connection. Test on the actual device
before relying on background operation for a flash.

## Installation

Go here: https://github.com/PcmHammer/PcmHammer/releases

The most recent release will be at the top of that page.
Winforms (Windows) version is the main release.
Windows CLI is available for automated or command line use where that is required.
Windows Uno and Android Uno are experimental and not recommended at this stage.

Click "Assets" (below the description of the release) and download the .zip file.   

Extract the contents of the zip file, and run PcmHammer.exe or PcmLogger.exe.

If you get an error about not having the right version of .NET, you need to download and install the .NET 4.6.2 runtime. You can get it [here](https://dotnet.microsoft.com/en-us/download/dotnet-framework/thank-you/net462-web-installer).

## Building

You will need Visual Studio 2019 or later, and the .NET 4.6.2 SDK. C# 2026 recommened.

You can get the .NET 4.6.2 SDK [here](https://go.microsoft.com/fwlink/?linkid=2099466)

## Links

[The GM section of pcmhacking.net](https://pcmhacking.net/forums/viewforum.php?f=42)

[Announcements on Facebook](https://www.facebook.com/PcmHammer)

[Universal Patcher](https://universalpatcher.net/)

## What do I need to edit bin files?

Most people use tunerpro. To do so you need to know the operating system id of your computer (OSID) and use that to find a matching XDF file which tells tunerpro what is in the XDF and how to edit it. XDFs can be found on pcmhacking.net and other places. Also check out [Universal Patcher](https://universalpatcher.net/) which does a lot more than just patching!

## What is a phz file?

/phz stands for PCM Hammer Zip. It is a zip file that can contain multiple bin files and is suited for more modern PCMs. It is required for PCMs that have slave CPUs, and will be required for vehicles that have PCM and TCM in the future when PCM Hammer gets TCM support. PCM Hammer can still read and write bins, and has import and export bin options. If you have a phz and need a bin for editing in a 3rd party program you can use the import and export bin features.

## License

PCM Hammer is open source under the [GNU GPL v3](LICENSE), **except for the kernels** (the software that runs on the PCM, in [Kernels](Kernels)). The kernels are not under an open-source license, even where their source is published. Anyone may use, change and share them with PCM Hammer free of charge, including for paid work such as tuning vehicles, and other free software may include and run PCM Hammer. Using the kernels without PCM Hammer, or in or by a commercial product or service, requires a paid commercial license. The one exception is the E98 kernel, which its author released under the GPL (version 3 only). [Kernels/LICENSE](Kernels/LICENSE) lists which license covers each kernel.