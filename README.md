<p align="center"><img src="assets/atalaya.svg" width="96" height="96" alt=""></p>

# Atalaya

**English** · [Español](README.es.md)

[![Linux tests](https://github.com/Arson123/atalaya/actions/workflows/linux.yml/badge.svg)](https://github.com/Arson123/atalaya/actions/workflows/linux.yml)
[![Release](https://img.shields.io/github/v/release/Arson123/atalaya?include_prereleases)](https://github.com/Arson123/atalaya/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Atalaya ("watchtower" in Spanish) continuously monitors a computer's hardware health, read-only. It explains every alert and **never reports as healthy a value it could not read**.

> **⚠️ Testing stage.** The first Windows 11 version works, but it has only been installed and tested on **one PC**. Its files are **not signed**, so Windows shows a SmartScreen warning, and Smart App Control or another security policy may block them. **Do you have an NVMe drive, an HDD, a laptop or Linux?** [Help us test it](https://github.com/Arson123/atalaya/issues).

<p align="center"><img src="assets/screenshot.png" width="720" alt="Atalaya window on Windows 11: the header says Revisa la RAM (check the RAM) because of 5 recent blue screens; disks, CPU, GPU and network are OK."></p>

The app and the code comments are in Spanish. Issues are welcome in English or Spanish.

## Quick start (Windows 11 x64)

1. Install smartmontools: `winget install --id smartmontools.smartmontools --exact`
2. Download `atalaya-<version>-win-x64.zip` and `SHA256SUMS.txt` from [Releases](https://github.com/Arson123/atalaya/releases) and [verify the download](#verify-the-download).
3. Unzip it, review [`install.ps1`](scripts/windows/install.ps1) and run it from that folder in PowerShell **as administrator**:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\install.ps1
   ```

4. Open **Atalaya** from the Start menu, without administrator rights.

Before installing, read [what the installation changes](#what-the-installation-changes).

## Contents

- [Project status](#project-status)
- [What it monitors](#what-it-monitors)
- [States and coverage](#states-and-coverage)
- [How RAM is evaluated](#how-ram-is-evaluated)
- [Architecture](#architecture)
- [Build and test](#build-and-test)
- [Install, update and uninstall](#install-update-and-uninstall)
- [Usage](#usage)
- [Configuration](#configuration)
- [Linux (in development)](#linux-in-development)
- [Servers: BMC over Redfish (in development)](#servers-bmc-over-redfish-in-development)
- [Central console (in development)](#central-console-in-development)
- [Integrations](#integrations)
- [Active tests (in development)](#active-tests-in-development)
- [Security and privacy](#security-and-privacy)
- [Limitations](#limitations)
- [Troubleshooting](#troubleshooting)
- [Roadmap](#roadmap)
- [Contributing](#contributing)
- [License](#license)

## Project status

A platform is listed as supported only **after Atalaya has been tested on real hardware**.

| Platform | Status |
|---|---|
| Windows 11 x64 | Testing, on a single PC |
| Linux | **In development:** the service can be [installed from source](#install-on-linux) and has been tested on GitHub virtual machines. The readers were also tested on [a real PC without installing Linux](#test-on-a-real-pc). The Linux app has only been tested without a real desktop |
| macOS | Planned; telemetry will be more limited |
| Servers with a BMC | **In development:** tested with sample data and with the DMTF simulator |
| Virtual machines | Hardware is not monitored; they show Unknown. Not yet tested on a real virtual machine |

**Tested on a real PC with Windows 11:**

- Reading two SATA SSDs, non-ECC RAM, the CPU, a non-ECC NVIDIA GPU and an Ethernet connection
- Installing with the command in this README, updating, and uninstalling both keeping the data and deleting it with `-DeleteData`
- Service permissions, restart after being force-closed, and reading as a standard user
- Window, notifications, starting in the tray at sign-in and a single app instance
- A real short SMART self-test started by the scheduled task, on both SSDs

**Not tested yet:**

- **Hardware:** NVMe, HDD, battery, ECC RAM, GPU with ECC, RAID or USB disks, and disks removed or connected in a different order
- **Usability:** a real screen reader
- **Security:** network access or access from another account, and an independent penetration test
- **Resource usage:** measurement over 168 active hours (in progress)
- **Installation:** a real failure during an update (recovery has only been simulated)

## What it monitors

The first Windows version includes:

| Component | Main data |
|---|---|
| ATA and NVMe disks | Errors, wear, spare capacity, temperature and self-test results |
| CPU | Hardware errors recorded by Windows (WHEA) and speed limits imposed by the firmware (event 37) |
| RAM | Modules, ECC if available, blue screens and Windows Memory Diagnostic results |
| NVIDIA GPU | Temperature, power, ECC errors, memory row remapping (including pending and failed) and clock throttle reasons |
| Battery | Current capacity versus design capacity, and cycles |
| Network | Link, speed, duplex and errors |
| Motherboard sensors | No reader in this version; they show Unknown |

It installs no drivers. **Active tests** (SMART self-tests) are disabled by default: see [Active tests](#active-tests-in-development).

## States and coverage

| Code | State | In the app | Meaning |
|---:|---|---|---|
| 0 | **OK** | Bien (Good) | The data that determines the state was read and is within limits |
| 1 | **Warning** | Atención (Attention) | There is a signal worth reviewing |
| 2 | **Critical** | Grave (Serious) | There is a serious signal that needs attention |
| 3 | **Unknown** | Sin datos (No data) | There is not enough reliable data to evaluate the state |

The app and its notifications use plain words; this README, the logs and the Prometheus metrics use the technical names. In the app, a component that only has data Atalaya cannot read shows as **Sin vigilancia** (not monitored).

To compute the state of each component and of the machine, the order is **Critical > Warning > Unknown > OK**. The codes do not express that priority. Every Warning or Critical shows the metric, value, threshold and source.

**Coverage** shows how many values were read out of all expected ones. It always appears next to the state.

### When an Unknown does not change the overall state

There are two exceptions. Both are visible and lower the coverage:

1. **Not supported:** it was confirmed that the hardware or the system does not provide the value, such as real-time error reporting on non-ECC RAM.
2. **No reader:** Atalaya cannot read that value yet, such as fans on Windows.

Read errors, missing permissions, timeouts and a missing `smartctl` **can change the state**. Neither a component nor the machine shows OK without valid data. These exceptions do not apply to virtual machines.

### RAID and redundancy

Atalaya reads Linux software RAID (`mdadm`, in `/sys/block/md*/md`) and Windows Storage Spaces (`MSFT_VirtualDisk` and `MSFT_VirtualDiskToPhysicalDisk`). Each volume appears under Disks as `raid.volume`, with the number of disks it can lose without losing data.

| Situation | Volume |
|---|---|
| Inactive or broken | **Critical** |
| Disks in Critical, and together with the unreadable ones they exceed what the volume can lose | **Critical** |
| A disk is missing, has disks in Critical without exceeding that limit, or one is in Warning | **Warning** |
| Its state or a disk's state cannot be read | **Unknown** |

A disk in Critical **still shows Critical and its alert is still sent**. But if all its volumes are still protected, it counts as Warning in the Disks summary and the machine summary, in the style of Redfish HealthRollup (RG-04). For example, in a healthy RAID 1, one disk in Critical leaves the machine in Warning.

- **Redundancy:** RAID 1, the number of disks minus 1; RAID 4 and 5, 1; RAID 6, 2; RAID 10, 1, the worst case. On Windows, the one the space reports (`PhysicalDiskRedundancy`), only if it is healthy: Windows does not say how many disks are missing.
- **Not read:** hardware RAID and Windows dynamic-disk mirrors.
- **Tests:** simulated data only. Not yet tested with a real RAID.

### Disks in standby

Atalaya avoids waking disks in standby, although this has not been checked with an HDD yet. It keeps the last reading for up to 24 hours, with its original date, and only uses it if it can identify the disk reliably. Without a recent reading, the disk shows Unknown until it wakes up.

### Primary and alternative sources

An **alternative** source can replace the primary one. A **complementary** source only adds information. If a value cannot be read and has no valid alternative, it shows Unknown, unless it is confirmed that the machine does not have that component.

| Data | Primary source | Alternative or complement | Without a valid value |
|---|---|---|---|
| SMART | `smartctl` | **Complement:** the state of `MSFT_PhysicalDisk`. It can flag a problem, but does not replace SMART data | Unknown, even if Windows considers the disk healthy |
| Disk in standby | `smartctl` | **Alternative:** the last reading, up to 24 hours, if the disk is identified reliably | Unknown |
| Disk identification | Model and serial number | **Alternative:** if the serial has another format, the model. Each reading counts for one disk only and is not kept if the disk goes to standby | Unknown |
| RAM ECC | SMBIOS error correction type | **Alternative:** comparing the total and data width of all modules | Unknown |
| Windows events | System log | **Complement:** the subscription notifies immediately. The history keeps events if the log is cleared, but does not replace it if it cannot be read | Unknown |
| GPU clock reduction | `nvmlDeviceGetCurrentClocksEventReasons` | **Alternative:** its previous name, `nvmlDeviceGetCurrentClocksThrottleReasons` | Unknown |
| Battery | `root\WMI` classes | **Complement:** `GetSystemPowerStatus` only confirms whether there is a battery. If the battery has no ID of its own, its port's ID is used | Unknown if there is a battery or it cannot be checked |
| Network | `MSFT_NetAdapter` and its statistics | None | Unknown |

## How RAM is evaluated

Non-ECC RAM does not report its errors to the system in real time. To evaluate these machines too, Atalaya combines module data, Windows signals and the result of the Windows Memory Diagnostic.

| State | Condition |
|---|---|
| **Critical** | The last diagnostic that produced a result found errors |
| **Warning** | Memory is missing, there are 2 or more blue screens in 90 days with no clean test after the last one, or there is a burst of corrected errors (WHEA 47) |
| **OK** | There is a clean test from the last 90 days and no other sign of a problem |
| **Unknown** | There is no test, or the last clean test has expired |

Windows states that the processor reports the serious WHEA 18 errors, so they appear under the **CPU** as Critical. Since the cause may be something else, the alert also recommends testing the RAM.

Periods and limits are configurable.

- A blue screen **does not prove** the RAM is failing; a driver can also cause it.
- A clean test **does not guarantee** the RAM is healthy. The app shows how many days have passed since the last test with a result.
- DDR5 on-die ECC is not equivalent to full ECC memory.
- Atalaya can recommend the Windows Memory Diagnostic (`mdsched.exe`), but **does not start it**. That test restarts the computer, so save your work before using it.

## Architecture

```text
SMART reader (dedicated account, in the Administrators group)
  |-- only runs smartctl with fixed commands
  |-- no network, receives no commands
  |
  | result in a protected folder
  v
Atalaya service (dedicated account, outside the Administrators group)
  |-- Windows events
  |-- one isolated process per reading
  |-- rules, SQLite history, alerts and JSON log
  |
  | read-only local channel
  v
Avalonia app (no administrator rights): window and tray icon
```

- If a reader hangs or fails, the others keep working. If Windows cannot close it, Atalaya does not start another one of the same kind until it ends, unless the service is restarted.
- If another program takes the local channel's name, the app shows Unknown, but monitoring continues.
- If the service does not respond or the data is old, the app shows Unknown, never the last OK.
- Each SMART report counts only once: repeating it is not another reading and cannot close an alert.
- The network, battery, GPU and disk rules, the history and the alerts are shared. The RAM, CPU and sensor rules are separate for Windows and Linux. Their readers start at the same time as the shared ones.

Technologies: C#, .NET 10 LTS, Avalonia 12 and SQLite. SMART data is read with [smartmontools](https://www.smartmontools.org/), which is installed separately and not distributed with Atalaya.

## Build and test

These steps build the code and run the tests. **They do not install Atalaya.**

You need:

- Windows 11 x64
- [Git](https://git-scm.com/)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)

1. Clone the repository:

   ```powershell
   git clone https://github.com/Arson123/atalaya.git Atalaya
   cd Atalaya
   ```

2. Build the code and run the tests:

   ```powershell
   dotnet build -c Release
   dotnet test -c Release
   ```

On Windows, the tests that only work on Linux are skipped.

On Linux you can build and test the shared core, the readers and the Linux service. You need Git and the .NET 10 SDK. Clone the repository and run this command from its folder, **without `root`**:

```bash
dotnet test tests/Atalaya.Core.Tests -c Release
```

On every push and pull request, GitHub runs these tests on Ubuntu 24.04 with [this workflow](.github/workflows/linux.yml). On another temporary machine it installs Atalaya and checks its accounts, permissions, channel, commands, restart and uninstallation with [`check-install.sh`](scripts/linux/check-install.sh). These are virtual machines, so **they cannot test real sensors**.

None of this needs administrator rights or smartmontools. Some tests read data from the machine, but they do not change its hardware or configuration.

## Install, update and uninstall

> **Before installing:** Atalaya's files are not signed. If Smart App Control or another policy blocks them, **do not turn the protection off just to try Atalaya**. On a work computer, ask whoever manages it first.

### What the installation changes

- Creates four services that start with Windows: `AtalayaCollector` (the main one), `AtalayaSmartReader` (the SMART reader), `AtalayaBmc` and `AtalayaUplink`. The last two do nothing until you configure a BMC or a central console.
- Each service uses its own account, with no password. **Only the SMART reader's account is added to the Administrators group**, because it needs it to read all the data.
- Creates the `\Atalaya\PruebasActivas` task, which runs every hour as SYSTEM. With active tests disabled, the default, it exits without doing anything.
- Copies the programs to `C:\Program Files\Atalaya` and stores the configuration and data in `C:\ProgramData\Atalaya`.
- Adds the app to the Start menu and sets it to open in the tray at sign-in, for all users.
- Registers the services in the Windows event log.

It installs no drivers.

### Verify the download

The packages in [Releases](https://github.com/Arson123/atalaya/releases) are built by GitHub from this repository's code, with [this workflow](.github/workflows/release.yml). Before unzipping:

```powershell
Get-FileHash .\atalaya-<version>-win-x64.zip -Algorithm SHA256   # must match SHA256SUMS.txt
gh attestation verify .\atalaya-<version>-win-x64.zip -R Arson123/atalaya   # optional, with GitHub CLI
```

`gh attestation verify` confirms that the ZIP came from this repository and that workflow, unchanged. It does not replace a signature: Windows will still show the SmartScreen warning.

### Install

1. Install smartmontools. Without it, disks show Unknown:

   ```powershell
   winget install --id smartmontools.smartmontools --exact
   ```

   Atalaya only uses `C:\Program Files\smartmontools\bin\smartctl.exe`. Before running it, it checks that a standard user cannot replace it. If that path contains a link, for example because you moved the folder, it does not run it and disks show Unknown.

2. **With the ZIP:** download it, [verify it](#verify-the-download), unzip it and go to step 4 from that folder. **From source:** [build it and run the tests](#build-and-test).

3. From source only: in the project folder, build the three programs:

   ```powershell
   dotnet publish src/Atalaya.Collector -c Release -r win-x64 --self-contained true -o publish/Collector
   dotnet publish src/Atalaya.SmartReader -c Release -r win-x64 --self-contained true -o publish/SmartReader
   dotnet publish src/Atalaya.App -c Release -r win-x64 --self-contained true -o publish/App
   ```

   They take about 400 MB because they include .NET.

4. Review [`install.ps1`](scripts/windows/install.ps1). Then open PowerShell **as administrator** in the project or ZIP folder and run it:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\install.ps1
   ```

   `Bypass` only applies to this run and does not change the PowerShell settings. If a policy in your organization blocks the script, do not try to get around it.

5. When it finishes, open **Atalaya** from the Start menu, without administrator rights.

### Update

1. **With the ZIP:** download the new one, unzip it to another folder and go to step 2. **From source:** in the project folder, pull the changes and delete the previously built programs:

   ```powershell
   git pull
   Remove-Item -Recurse -Force .\publish
   ```

2. If the new version adds required configuration fields, add them to your file. If they are missing, the services cannot start.

3. Repeat installation steps 3 to 5 (with the ZIP, steps 4 and 5).

The configuration, history and alerts are kept. If the update fails, the installer tries to restore the previous version and start the services.

### Uninstall

Open PowerShell **as administrator** in the project folder:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\uninstall.ps1
```

It removes the services, programs and shortcuts, and removes the reader's account from the Administrators group. **It keeps the configuration, history and logs** in `C:\ProgramData\Atalaya`.

To delete that data too, add `-DeleteData`. **This cannot be undone.**

smartmontools is not uninstalled. Each account that used the app may keep `%LOCALAPPDATA%\Atalaya\avisos.txt`, which only contains the number of the last notification shown.

## Usage

- **Window:** at the top, a sentence with the machine's state, such as "Revisa la RAM" (check the RAM) or "Todo bien" (all good), and how many values were read. On the left, the components, problems first; on the right, the selected component, with one card per value with a problem: its plain name, the value, the limit and the reason. **Detalle técnico** (technical detail), collapsed, shows each value's technical name, state, source, date and full reason, and can be copied. It follows the system's light or dark mode and can be used with the keyboard.
- **Tray:** when you close the window, the app stays in the tray to notify you. The icon is the Atalaya logo with a state badge, with its color and symbol (✓, !, ✕ or ?), and its tooltip states the state. If you choose **Salir** (Exit), the app stops showing notifications, but the services keep monitoring.
- **Notifications:** the app notifies new or worsening problems. It also notifies if a value stays Unknown for 3 readings, except for the two exceptions above. If several notifications are pending, it groups them into one.
- **First reading:** values that depend on changes in the disks show Unknown until the second SMART report, about 30 minutes later.

### Administrator commands

If you remove RAM or a disk on purpose, accept the change so that Atalaya stops expecting it. You can also check its resource usage. These commands do not modify the hardware. Run them in PowerShell **as administrator**:

```powershell
$atalaya = "$env:ProgramFiles\Atalaya\Collector\Atalaya.Collector.exe"
& $atalaya --accept-memory       # Accepts the current RAM modules
& $atalaya --missing-disks       # Shows the missing disks
& $atalaya --forget-disk "ID"    # Stops expecting a removed disk
& $atalaya --usage               # Shows this version's resource usage
```

`--usage` adds up the usage of the main service, the SMART reader, the readers and `smartctl`, even after they have exited. It does not count time while the computer is off or asleep. It does not include the app or the work WMI does in its own processes. If a service's measurement is missing, it says so and does not show the total. Accepting the result requires at least 168 hours, under 1 % average CPU and at most 200 MB of private memory.

`--missing-disks` shows serial numbers. Remove them before sharing the output. `--forget-disk` has not been tested with a really removed disk yet.

## Configuration

The defaults are in [`config/atalaya.json`](config/atalaya.json). The services use `C:\ProgramData\Atalaya\config\atalaya.json`, which only administrators can modify. Make a copy before editing it. Then restart the services in PowerShell **as administrator**:

```powershell
Restart-Service AtalayaSmartReader, AtalayaCollector
```

If a field is missing, unknown, repeated or has an invalid value, the whole file is rejected. The services cannot run and the app shows Unknown. The reason appears in the **Application** log of Event Viewer.

| Field | Default | Use |
|---|---:|---|
| `fastIntervalSeconds` | 60 | Seconds between fast readings, from 10 to 60 |
| `smartIntervalSeconds` | 1800 | Seconds between SMART readings, from 1800 to 86400 |
| `historyDays` | 90 | Days the history is kept; cannot be less than `alertWindowDays` or `crashWindowDays` |
| `alertWindowDays` | 30 | Days a growth or event is taken into account |
| `standbyMaxAgeHours` | 24 | Hours the last reading of a disk in standby is kept |
| `unknownAlertCycles` | 3 | Consecutive Unknown readings before notifying; the state changes immediately |
| `recoveryCycles` | 3 | Consecutive OK readings to close an alert. To notify about an Unknown again, the source must respond this many times in a row |
| `memoryTestValidDays` | 90 | Days a clean RAM test is valid |
| `crashWindowDays` | 90 | Days in which blue screens are counted |
| `thresholds` | See file | Limits for each metric |
| `modelThresholds` | Empty | Limits for specific models |
| `exportMetrics` | `false` | Writes the metrics file for Prometheus (see [Integrations](#integrations)) |
| `bmc` | No BMC | BMC read over Redfish (see [Servers](#servers-bmc-over-redfish-in-development)) |
| `expectedLinkMbps` | Empty | Expected speed, in Mbps, of each Ethernet adapter. If not set, the highest recorded one is used |

Each threshold needs an operator (`>`, `>=`, `<` or `<=`) and at least one limit: `warning` or `critical`. For example, to make a model warn earlier about wear:

```json
"modelThresholds": {
  "DISK-MODEL": {
    "nvme.percentage_used": { "operator": ">=", "warning": 80 }
  }
}
```

To set an adapter's speed, use its GUID. You can see it with `Get-NetAdapter | Select-Object Name, InterfaceGuid`. Do not publish your GUID:

```json
"expectedLinkMbps": {
  "{ADAPTER-GUID}": 1000
}
```

The configuration can be stricter than the manufacturer's limits, **but not more permissive**.

## Linux (in development)

**Testing stage.** The service has been installed and tested on Ubuntu 24.04 virtual machines. It was also installed, together with the app, on a real PC with Ubuntu 24.04 and GNOME, booted from a USB stick without installing Linux (see [Test on a real PC](#test-on-a-real-pc)). Only Ubuntu 24.04 on x64 has been tested.

### Install on Linux

You need `systemd`, Git and the .NET 10 SDK. Installing `smartmontools` and `rasdaemon` is also recommended; without them, disks and Machine Check errors show Unknown. Read the note about `rasdaemon` in [RAM and Machine Check errors](#ram-and-machine-check-errors) first.

```bash
sudo apt install smartmontools rasdaemon
git clone https://github.com/Arson123/atalaya.git Atalaya
cd Atalaya
dotnet publish src/Atalaya.Service.Linux -c Release -r linux-x64 --self-contained -o publish-linux
dotnet publish src/Atalaya.App.Linux -c Release -r linux-x64 --self-contained -o publish-linux/app
sudo bash scripts/linux/install.sh publish-linux
atalaya --status
```

- **Update:** publish the new version and run `install.sh` again. It keeps the configuration and history.
- **Uninstall:** `sudo bash scripts/linux/uninstall.sh` keeps the configuration, history and accounts. With `--delete-data` it deletes them too.
- **Commands:** `atalaya --status` and `atalaya --usage` work as a standard user. With `sudo`: `--memory-test passed|failed YYYY-MM-DD` (records a Memtest86+ or MemTest86 result), `--accept-memory`, `--missing-disks` and `--forget-disk <ID>`. These commands run with the service's account, so the history's permissions do not change.
- **Configuration:** `/etc/atalaya/atalaya.json`, which only `root` can modify. After editing it, restart the service with `sudo systemctl restart atalaya.service atalaya-reader.service`.
- **Log:** `journalctl -u atalaya.service -u atalaya-reader.service`.
- **App:** if you also publish `publish-linux/app`, `install.sh` installs it with an entry in the applications menu and starts it in the tray at sign-in, for all users. It is the same app as on Windows and needs no special permissions. Without the app, check the state with `atalaya --status`.

### The app on Linux

- **Supported desktop:** only **Ubuntu 24.04 with GNOME**, not yet tested on real hardware. Other desktops will be added once tested.
- **Tray:** uses StatusNotifierItem, which Ubuntu includes. In GNOME without the AppIndicator extension there is no icon, but the app keeps working: notifications still arrive and the window opens from the menu.
- **Notifications:** uses `notify-send` (package `libnotify-bin`, included in Ubuntu), without a shell, with fixed arguments and escaped text. If it is missing, the notification is not lost: it stays pending and shows in the window.
- **One copy per session:** if you open it again, the same window is shown. It uses a socket in `$XDG_RUNTIME_DIR`, which only your user can use.
- **Screen reader:** the window supports Orca through AT-SPI2. The current window has not been tested with Orca yet; the previous one was (see [Test on a real PC](#test-on-a-real-pc)).

| Part | Account | Permissions |
|---|---|---|
| `atalaya.service` | `atalaya` | **None.** Reads `/sys`, `/proc`, NVML, the reader's report and its history in `/var/lib/atalaya` |
| `atalaya-reader.service` | `atalaya-reader` | `CAP_SYS_RAWIO` (SATA SMART), `CAP_SYS_ADMIN` (NVMe health, according to the Linux source) and `CAP_DAC_READ_SEARCH` (SMBIOS table), plus the `systemd-journal` group (`rasdaemon` messages). It is not `root` |

- Both services use `systemd` hardening: no network, no privilege escalation, a read-only file system and no access to home folders. If they fail, `systemd` restarts them.
- The reader receives no commands and only runs `smartctl` if only `root` can modify it, as on Windows. Its report only contains data; the main service validates it and rejects it if it is old.
- **`CAP_SYS_ADMIN` and `CAP_DAC_READ_SEARCH` are broad permissions.** That is why only the reader gets them: without them, NVMe health and the RAM modules would show Unknown.
- The state is sent through `/run/atalaya/snapshot.sock`. **Any local user can read it**, as on Windows: it includes the state, the models and the disk identifiers. The service never reads what a client sends, and `atalaya --status` checks with the kernel that the socket belongs to the `atalaya` account.

### Other components on Linux

| Component | Source |
|---|---|
| Disks | `smartctl`, in the reader. The disk list and their ID (`model:serial`) come from udev. A disk without SMART data shows Unknown |
| Battery | `/sys/class/power_supply`. Batteries of other devices, such as a mouse, are not counted |
| Network | `/sys/class/net`, physical adapters only. The ID is its physical position, not the MAC address |
| NVIDIA GPU | NVML (`libnvidia-ml.so.1`), only if there is an NVIDIA GPU. Others show as not monitored |
| Virtual machine | Manufacturer and model from `/sys/class/dmi/id` |

### CPU and sensors

| Data | Result |
|---|---|
| Temperature at or above `crit` or `emergency`, or an alarm for those limits | **Critical** |
| Temperature at or above `max`, or a general or `max` alarm | **Warning** |
| CPU temperature at or above a limit configured for its model | **Warning** or **Critical** |
| Voltage at or above `crit`, at or below `lcrit`, or an alarm for those limits | **Critical** |
| Fan or voltage below `min` or above `max`, or a general alarm or an alarm for those limits | **Warning** |
| CPU thermal throttling in 3 or more readings within 1 hour | **Warning** |
| Sensor fault, or a value, limit or alarm that cannot be read or is invalid | **Unknown** |
| No limits or alarms, or all limits unset | Only the value is shown, **never OK** |

- **Limits and alarms:** those of the chip and, for the CPU temperature, also those configured for its model. The most serious result counts. An invalid value prevents OK, but does not hide an alarm or an exceeded limit. The exception is a sensor fault (`fault`): its value is discarded and only critical alarms count. For temperatures and fans, a limit of 0 means it is not set. For voltages, only if `min` and `max`, or `lcrit` and `crit`, are 0.
- **Alarms without configured limits:** if an alarm's limit is not set, the alarm is shown without changing the state, **even if it is critical**. The general alarm is treated the same, unless another limit is set. This rule changed after the test on a real PC: the RAM module sensors (`jc42`) had their limits at 0 °C and their alarms active.
- **Chips without a reliable address:** if several have the same name, such as the sensors of each RAM module, they are numbered (`(2)`, `(3)`…) so that none hides another. The number may change between boots.
- **CPU:** identified by chip and label, never by the `hwmon` or `temp` number. On Intel (`coretemp`), `Package id`, `Physical id` and `Core` are used; on AMD (`k10temp`), `Tdie` and `Tccd`. `Tctl` is not a real temperature, so it is shown as a control value. The other sensors of those chips are shown, but do not count as CPU temperature.
- **Limits per CPU model:** each processor has its own maximum, so there is no common limit. They are configured in `modelThresholds`, with the name Linux shows in `model name` in `/proc/cpuinfo` and the metric `cpu.temperature`. They only apply to real temperatures, never to `Tctl`. The configuration includes the Ryzen 7 3700X: **Warning** from 85 °C, our own proposal to warn with margin, and **Critical** from 95 °C, AMD's stated maximum. For another processor, look up its maximum on the manufacturer's website:

  ```json
  "modelThresholds": {
    "AMD Ryzen 7 3700X 8-Core Processor": {
      "cpu.temperature": { "operator": ">=", "warning": 85, "critical": 95 }
    }
  }
  ```

- **Nothing to evaluate:** if the CPU is recognized, but neither the chip nor the configuration gives limits for its temperature, that value shows as not supported and the message names the model and how to add them. If no CPU sensor is recognized, it shows as a failure, because the driver may be missing. The other sensors show as not supported if the list can be read but none can be evaluated. In all three cases the coverage drops, but **only the CPU failure changes the overall state to Unknown**, unless it is already Warning or Critical.
- **Missing sensors:** if a sensor with a reliable address disappears or loses its limits and alarms, it shows Unknown. It stops being expected after `historyDays`. Sensors without a reliable address, such as USB ones, are not compared with previous readings.
- **Throttling:** only Intel counters are read. The counters are not added up, because the package counter repeats on every CPU. Each reading with any increase counts once, and only readings of the same CPU and the same boot are compared. The alert considers the last `alertWindowDays` days.
- **Configuration:** the defaults are in [`config/atalaya.linux.json`](config/atalaya.linux.json). The throttling limit is `cpu.throttling.count_1h`. The Windows configuration does not change.

**Known limitations:**

- The voltage shown is the one the chip measures and **may not be the real one**, because the conversion depends on the motherboard.
- Some chips report the temperature in millivolts and Linux does not say which ones. In that case, the value shown is not a real temperature.
- Intel's critical alarm may stay active after the temperature drops, because the driver does not clear it.
- Ryzen CPUs do not provide the `max` limit, and only some provide `crit`. On older AMD CPUs, the sensor has no label and its value is relative. That is why it does not count as a real temperature, and the CPU temperature shows Unknown. Without limits configured for its model, a Ryzen cannot show OK either.
- If you turn a core off manually, Linux may remove its sensor and Atalaya will show it as Unknown. A disabled sensor also shows Unknown.

### RAM and Machine Check errors

| Data | Result |
|---|---|
| Uncorrected RAM error (EDAC `ue_count`) or uncorrected Machine Check error | **Critical** for `alertWindowDays` days |
| 10 or more corrected RAM errors in 24 hours, per module or without location | **Warning** for `alertWindowDays` days |
| 5 or more corrected Machine Check errors in 1 hour | **Warning** for `alertWindowDays` days |
| Modules or memory missing compared to the reference | **Warning** |
| No memory test in the last `memoryTestValidDays` days | **Unknown** |
| The last test with a result found errors | **Critical** until a later clean test |
| Unreadable counter, EDAC module or controller that disappears, Machine Check error of unknown severity, or `rasdaemon` not confirmed | **Unknown** |

- **EDAC:** Linux's RAM error counters. They only exist with ECC RAM and a compatible driver. If there is ECC, or it cannot be confirmed that there is none, and the counters are missing, it shows as a failure. If SMBIOS confirms there is no ECC, it states that there is no real-time detection.
- **Reboots:** EDAC counters start at 0 when their driver loads. That is why errors in the first reading and after a reboot count. If Atalaya was stopped, all new errors count in its next reading.
- **Location:** the module's label is shown. If it is a logical position (it contains `#`), "physical location unknown" is shown. **Atalaya does not guess which slot matches each counter.** Before replacing a module, check the label against the motherboard manual.
- **Corrected error limit:** 10 in 24 hours is the default of [`mcelog`](https://github.com/andikleen/mcelog/blob/master/mcelog.conf), designed for 2009–2010 server DDR3. It can be changed with `memory.ce_24h`. The other limits are `memory.ue`, `cpu.mce.uncorrected` and `cpu.mce.corrected_1h`.
- **Memory tests:** Linux does not receive the result of Memtest86+ or MemTest86. An administrator must record it manually with `sudo atalaya --memory-test`, and the app shows that it was recorded that way. **Atalaya cannot check that the result is true.**
- **Machine Check errors:** `rasdaemon`'s messages in the system journal are read, not its database: according to its 0.8.0 source, locking it can make it lose errors. Only messages the system marks as coming from `rasdaemon.service`, from `root` and from its output count. The error's status code is used, not its description. They appear under the CPU because the processor reports them, although the cause may be something else, such as the RAM. They are not assigned to any module.
- **`rasdaemon` must be active** and its current boot must state that it receives Machine Check errors. Otherwise it shows as a failure. Atalaya does not install it or change its configuration.

> **⚠️ Before installing `rasdaemon`:** depending on its configuration, it may stop using RAM areas with errors. The sample configuration of its 0.8.0 version uses `PAGE_CE_ACTION="soft"`. Check your distribution package's configuration.

**RAM and Machine Check limitations:**

- A serious error can stop the machine before it is saved, for example with `panic_on_ue`.
- If the system journal is not stored on disk, it is lost on reboot. With many messages, `systemd` may also drop some.
- Modules are identified by their EDAC position. If you replace one, its alert may remain until `alertWindowDays` days pass.

### Test on a real PC

On 2026-12-02, Ubuntu 24.04.5.1 (Linux 7.0) was booted from a USB stick, without installing it, on a PC with an ASUS PRIME X570-P motherboard, a Ryzen 7 3700X and two non-ECC DDR4 modules. The readers and rules were run, and `rasdaemon` was installed only in that session.

- **CPU:** `Tctl` was read as a control value and `Tccd1` as a temperature. The chip gives no limits, so that model's limits were added: with them, the CPU showed OK. Linux does not provide throttling counters on AMD.
- **Disks:** Linux shows the SATA SSDs as `scsi` and, with that type, `smartctl` did not read SMART. They are now read with `-d sat,auto`, and both SSDs were read as `root`, with the reader's account and inside the service. The boot USB stick shows Unknown, because `smartctl` does not detect it.
- **Service and app:** all `check-install.sh` checks passed. The window, the top bar icon, notifications, single instance, keyboard and Orca worked in GNOME. Peak usage: 91 MB the service and 29 MB the reader.
- **RAM:** SMBIOS reported both modules and no ECC, and Linux created no EDAC counters. `rasdaemon` confirmed that it receives Machine Check errors; there were none.
- **Fixed bugs:** the RAM module sensors showed Critical because their limits were 0 °C, and one hid the other. Also, a `rasdaemon` startup message counted as a Machine Check error of unknown severity.
- **Not tested:** the motherboard sensors (fans and voltages) did not appear, because Linux did not load their driver, and no option was changed to force it. ECC RAM, real errors, Intel, NVMe, HDD and battery were not tested either. The GPU showed Unknown, because the session used the free `nouveau` driver, which does not include NVML.

These rules are based on the Linux 6.8 documentation and source: [`hwmon`](https://www.kernel.org/doc/html/v6.8/hwmon/sysfs-interface.html), [`coretemp`](https://www.kernel.org/doc/html/v6.8/hwmon/coretemp.html), [`k10temp`](https://www.kernel.org/doc/html/v6.8/hwmon/k10temp.html), [throttling](https://github.com/torvalds/linux/blob/v6.8/drivers/thermal/intel/therm_throt.c) and [EDAC](https://www.kernel.org/doc/html/v6.8/admin-guide/ras.html); and on the [`rasdaemon` source](https://github.com/mchehab/rasdaemon) 0.8.0 and 1.0.1.

## Servers: BMC over Redfish (in development)

**Testing stage.** Only tested with sample data and with the [official DMTF simulator](https://github.com/DMTF/Redfish-Mockup-Server), not with a real server.

On a server, Atalaya can read the BMC (iDRAC, iLO, XCC…) over Redfish: the state (`Status.State`, `Health` and `HealthRollup`) of systems, chassis, processors, memory, drives, power supplies, fans and sensors, and the event log. If the BMC has no `PowerSubsystem` or `ThermalSubsystem`, `Power` and `Thermal`, their previous versions, are used.

### Configure

1. Check the BMC certificate's fingerprint. This command connects without sending credentials:

   ```
   sudo atalaya --show-bmc-certificate https://192.0.2.10
   ```

   On Windows, as administrator: `"C:\Program Files\Atalaya\Collector\Atalaya.Collector.exe" --show-bmc-certificate https://192.0.2.10`. Compare it with the one the BMC's interface shows.

2. Save the BMC. Only `https` with an IP address is accepted:

   ```
   sudo atalaya --set-bmc https://192.0.2.10 AB:CD:…
   ```

3. Save the user name and password. They are prompted without echo and **never accepted as arguments**:

   ```
   sudo atalaya --set-bmc-credential
   ```

To stop reading it: `--forget-bmc` and `--forget-bmc-credential`. In the configuration, `bmc.intervalSeconds` (300 by default, between 60 and 3600) sets how often it is read.

### Security

- **A separate service** (`atalaya-bmc` on Linux, `AtalayaBmc` on Windows), with no special permissions, is the only part of Atalaya with network access and the only one that receives the password. It leaves a report that the main service validates; the main service still has no network.
- **The password is never in the configuration, logs, report or app.**
  - On Linux it is encrypted with `systemd-creds` (TPM2 if present and the machine key), and systemd only hands it to `atalaya-bmc`.
  - On Windows it is encrypted with machine DPAPI, in a file only Administrators, SYSTEM and `AtalayaBmc` can read. **Limit:** machine DPAPI lets any process that can read the file decrypt it; its permissions protect it.
- **Certificate:** only the one with the configured fingerprint is accepted. If it changes, for example after a BMC firmware update, Atalaya does not connect, does not send the password and shows Unknown.
- **Network:** HTTPS only, no redirects, only `/redfish/v1` paths of the same BMC, with 10 s per request, 1 MB per response and at most 2,000 resources and 1,000 log entries per reading. On Linux, systemd blocks the service's network except for the BMC's IP. **On Windows it is not restricted**, because that would require changing the firewall.
- **Basic authentication** on every request. A BMC with it disabled, like some recent iDRACs, shows Unknown with "credentials rejected".

### Rules

| Data | Result |
|---|---|
| `Health` or `HealthRollup` = `Critical` | **Critical** |
| `Health` = `Warning` | **Warning** |
| `Health` = `OK` and the resource enabled | OK |
| Empty slot (`State` = `Absent`) | Not expected |
| Resource off, in standby or in testing | Shown, **never OK** |
| `Health` missing or unknown | **Unknown** |
| BMC not responding, different fingerprint, rejected credentials or incomplete reading | **Unknown**, with the reason; the already known resources too |
| `Critical` events in the log in the last `alertWindowDays` days | **Warning**, to review it (`bmc.log.critical_count`). An old event does not indicate a current failure. Events with a future date do not count |

Each value appears in its component: processors under CPU, memory under RAM, drives under Disks (with the same ID as SMART), fans and sensors under Sensors, and power supplies, systems, chassis and the log under **Alimentación** (Power). With no BMC configured, nothing new appears.

### Servers: operating system data (RF-SRV-04)

The BMC sees the hardware even if the system is down; the operating system sees what the BMC does not. Atalaya combines them without duplicating alerts:

| Tool | What it provides | How it fits |
|---|---|---|
| BMC (Redfish) | Each component's state according to the server | Read by the BMC service (see above) |
| `rasdaemon` | RAM and processor errors (Machine Check) | Atalaya already reads them on Linux |
| `node_exporter` | System usage: CPU, memory, disk and network | Complements Atalaya and publishes its metrics (see [Integrations](#integrations)) |
| `smartctl_exporter` | SMART for Prometheus | Atalaya does not use it as a source: it already reads SMART with `smartctl`, with no extra connection. They can coexist |

**No duplicate alerts:**

- **In Atalaya:** if a disk already has an active SMART alert, the BMC does not create another alert for the same disk with equal or lower severity, and vice versa. Its reading is still shown in the app. If it is more serious, it does alert. Two different problems from the same source still alert separately.
- **In Alertmanager:** the example includes a rule that silences `smartctl_exporter` disk alerts when Atalaya has already alerted for the same machine. It needs a common machine label, such as `host`, in both sources. **Not tested with a running Alertmanager.**

## Central console (in development)

**Testing stage.** Only tested with the console and one machine on the same temporary GitHub Ubuntu machine, not with a real fleet over a network.

Each machine can send its state to an organization's central console, which allows analyzing the fleet by **model, firmware and batch** (RNF-HIS-03).

```text
Machine: main service ─local channel─> atalaya-uplink ──HTTPS + token──> atalaya-console (Linux) ──> SQLite
```

- **No port is opened on the machines:** each machine sends its state; the console never asks or **sends commands** (RNF-ARQ-04).
- **Each machine authenticates** with its own token of 32 random bytes. The console **only stores its SHA-256**, compares it in constant time and can revoke it (RNF-SEG-06).
- **The machine checks the console** with its certificate's pinned fingerprint: if it does not match, it does not send the token.
- **The sending service** (`atalaya-uplink` on Linux, `AtalayaUplink` on Windows) has no special permissions, reads the state through the local channel, like the app, and is the only one holding the token, encrypted like the BMC password. On Linux, its network only reaches the console's IP.
- **What is sent:** the same state the app sees, with the hardware identifiers and the firmware of the disks (`smartctl`) and of the BMC resources (Redfish). **It does not include** the machine's name or the user's: the console uses the name the administrator gives it.

### Install the console (Linux)

```
dotnet publish src/Atalaya.Console -c Release -r linux-x64 --self-contained -o publicado-consola
sudo bash scripts/linux/install-console.sh publicado-consola
sudo atalaya-console --create-certificate 192.0.2.20      # the IP the machines will connect to
sudo systemctl start atalaya-console
sudo atalaya-console --add-agent server-1 --lote purchase-2026-03   # shows the token only once
```

The console listens on port 8443 on all addresses (`/etc/atalaya-console/console.json`). **Protect it with your organization's firewall**: only the machines should be able to connect.

### Configure each machine

```
sudo atalaya --show-certificate https://192.0.2.20:8443   # compare the fingerprint with the console's
sudo atalaya --set-console https://192.0.2.20:8443 AB:CD:…
sudo atalaya --set-console-token                           # prompts for the token without echo
```

On Windows, the same commands with `Atalaya.Collector.exe`, as administrator. To stop sending: `--forget-console`.

### Query the fleet

| Command | Use |
|---|---|
| `atalaya-console --list-agents` | Machines, batch, state, coverage and last report |
| `atalaya-console --report --by model` | Units (disks, modules, GPUs…) of each model, with their states |
| `atalaya-console --report --by firmware` | The same, split by firmware version |
| `atalaya-console --report --by lote` | Machines in each batch and their states |
| `atalaya-console --revoke-agent <name>` | Revokes a machine's token |

All accept `--format text|csv|json`. **A machine with no reports in the last 10 minutes shows "sin datos" (no data), never OK.**

**Limits:**

- **No queue:** if the console is down, the states of that period are lost. Each machine keeps monitoring and alerting on its own.
- **Stolen token:** it would allow sending fake data for that machine, but not reading anything or giving commands; revoke it.
- The console keeps each machine's latest state; the history is on each machine.
- On Windows, the sending service's network is not restricted. The console only runs on Linux.

## Integrations

**Testing stage.** The rules and sample configuration are checked with the official Prometheus tools, but have not been tested with an organization's Prometheus, Alertmanager, Zabbix or SIEM.

Atalaya **does not use the network** for this: it writes a file and lets the organization's tools collect it.

### Prometheus and Alertmanager

1. Set `"exportMetrics": true` in the configuration. On each cycle, Atalaya writes `atalaya.prom`:
   - **Linux:** `/run/atalaya/atalaya.prom`, in memory. Configure node_exporter with `--collector.textfile.directory=/run/atalaya`.
   - **Windows:** `C:\ProgramData\Atalaya\metrics\atalaya.prom`, which only Administrators and SYSTEM can read. Configure windows_exporter with `--collector.textfile.directories=C:\ProgramData\Atalaya\metrics`.
2. Add the rules in [`deploy/prometheus/atalaya-rules.yml`](deploy/prometheus/atalaya-rules.yml) to Prometheus.
3. Configure Alertmanager as in [`deploy/prometheus/alertmanager-example.yml`](deploy/prometheus/alertmanager-example.yml), with your receivers (PagerDuty, email, tickets…).

| Metric | Content |
|---|---|
| `atalaya_machine_status` and `atalaya_component_status{component}` | State: 0 OK, 1 Warning, 2 Critical, 3 Unknown (RG-01) |
| `atalaya_reading_status{component,metric}` | Worst state of each metric in its component |
| `atalaya_coverage_read` and `atalaya_coverage_expected` | Coverage (RG-05) |
| `atalaya_last_update_timestamp_seconds` | Date of the data |
| `atalaya_info{version}` | Version |

**It does not include serial numbers or other hardware IDs**, nor the not-supported or no-reader values, which are known limitations.

| Alert | Condition | Routing (RNF-LOG-03) |
|---|---|---|
| `AtalayaCritical` | Some reading in Critical for 1 minute | **On-call** |
| `AtalayaWarning` | Some reading in Warning for 5 minutes | Support |
| `AtalayaUnknown` | Some reading in Unknown for 5 minutes. It does not confirm a failure, but needs a look | Support |
| `AtalayaSinDatos` | Atalaya has not updated its data for more than 10 minutes | Support |

The wait (`for:`) avoids alerting on a single cycle, and Alertmanager groups alerts and does not repeat them (RNF-LOG-02). **Limits:**

- Without Prometheus and Alertmanager there is no severity-based routing; the app still notifies on the machine itself.
- If the file disappears, for example with the service stopped on Linux, `AtalayaSinDatos` does not fire. To detect it, use `node_textfile_mtime_seconds` or an `absent()` rule for each machine.

### Zabbix

Create an "HTTP agent" item that reads `/metrics` from node_exporter or windows_exporter and apply the "Prometheus pattern" preprocessing to the `atalaya_*` metrics. **Not tested with a real Zabbix.**

### SIEM

Atalaya already writes a **JSON Lines** log with every state change, one file per day (`atalaya-YYYYMMDD.jsonl`):

- **Linux:** `/var/lib/atalaya/logs`. Only `root` and the `atalaya` account can read it.
- **Windows:** `C:\ProgramData\Atalaya\data\logs`. Only Administrators, SYSTEM and the service can read it.

Each line includes the component, stable ID, metric, value, limit and its source, state, data source, date and version (RNF-LOG-01). The SIEM agent (Elastic Agent, Splunk Universal Forwarder, Wazuh…) can collect that folder. **These logs do include hardware IDs**: keep that in mind before sending them off the machine.

### Vendor consoles

Atalaya does not reimplement Dell SupportAssist, HPE or Lenovo XClarity (RNF-LOG-05): they remain in charge of warranty, firmware and support cases. The BMC is read directly over Redfish (see [Servers](#servers-bmc-over-redfish-in-development)). **Not yet tested alongside a real console.**

## Active tests (in development)

The catalog has SMART self-tests, the offline memory diagnostic and, on Linux, the GPU diagnostic with DCGM. The short SMART self-test has been run for real on one PC with two SATA SSDs. The rest have only been tested with simulated programs and on the GitHub virtual machine.

An active test makes the hardware work, for example a SMART self-test. That is why Atalaya treats them separately:

- **Disabled by default** (RF-ACT-01). It requires `"enabled": true` **and** the test listed in `allowed`:

  ```json
  "activeTests": {
    "enabled": false,
    "allowed": [],
    "maintenanceWindow": { "days": ["saturday"], "start": "02:00", "end": "05:00" }
  }
  ```

  The window uses the machine's local time and can cross midnight, for example from `23:00` to `03:00`.
- **Only an administrator requests them:** `sudo atalaya --run-test <test> [target]` on Linux, or `Atalaya.Collector.exe --run-test <test> [target]` as administrator on Windows. The command itself runs it: **no service receives commands** and the app stays read-only.
- **Before starting**, the estimated duration, impact and risk are shown, and you must type «sí» (yes) (RF-ACT-02). Without a terminal to confirm, it is rejected. Outside the maintenance window, a warning is shown before asking for confirmation.
- **Scheduled:** with `--scheduled`, they only run inside the window; outside it, they are skipped and recorded as skipped. For SMART self-tests, the system already schedules them: see [SMART self-tests](#smart-self-tests).
- **Cancel** (RF-ACT-03): Ctrl+C during the test, or `--cancel-test <test> [target]` from another terminal. Both also stop the test in the hardware.
- **Only one at a time** per machine.
- **They never modify data** (RF-ACT-05): the catalog cannot contain tests that write to disks, and an automated test checks it.
- **Log** (RF-ACT-08): every request, including rejected ones, is recorded in `/var/lib/atalaya/active-tests.jsonl` or `%ProgramData%\Atalaya\data\active-tests.jsonl`, as JSON Lines. It includes the test, target, **the system account that requested it** (or "programada", scheduled), dates, duration and result: `Passed`, `Failed`, `Cancelled`, `Skipped`, `Rejected`, `Error` or `StartedOffline`. Only administrators and the service can read it.

### SMART self-tests

| Test | What it does | Duration |
|---|---|---|
| `smart.short` | Short self-test: each disk checks its components and part of its surface | The one each disk reports; usually under 10 minutes |
| `smart.long` | Extended self-test: each disk reads its whole surface | The one each disk reports: from tens of minutes to several hours |

- **Read-only:** the disk does not change any data. They run with `smartctl -t short` or `-t long`, on all disks at once, or only on the given one, which must be in the `smartctl --scan` list.
- **Which disks support them:** most SATA and NVMe disks. Some USB adapters and RAID controllers do not; those disks show "does not support self-tests", which does not count as a failure. If no disk supports them, the result is `Error`.
- **While they run**, disks do not go to standby and are somewhat slower. A self-test that takes more than twice the expected time, plus 5 minutes, is stopped and recorded as `Error`.
- **NVMe:** `smartctl` does not report how long the NVMe extended self-test takes, so 2 hours is assumed.
- **Result:** `Failed` if any disk finds errors, with each disk's name, model and result (no serial numbers). The app also shows it in the next SMART report, because it already reads each disk's self-test log.
- **Scheduled:** the extended one every 30 days and the short one every 7. The extended one also counts as short. Just enable and allow them:

  ```json
  "activeTests": {
    "enabled": true,
    "allowed": ["smart.short", "smart.long"],
    "maintenanceWindow": { "days": ["saturday"], "start": "02:00", "end": "05:00" }
  }
  ```

  Every hour, the `atalaya-active-tests.timer` timer (Linux) or the `\Atalaya\PruebasActivas` task (Windows, as SYSTEM) runs `--run-scheduled-tests`. It only starts a self-test if:
  1. it is inside the maintenance window;
  2. the machine is plugged in: on battery without a charger, it does not start;
  3. it is due: a cancelled attempt is retried in the next window, and a passed, failed or errored one waits for its turn;
  4. it fits in what is left of the window, according to the slowest disk. If it does not fit, it is recorded as `Skipped`.

  If it is still running when the window ends, it is stopped on the disk and recorded as `Cancelled`. While nothing is due, it writes nothing to the log.

### Offline memory diagnostic

`--offline-diagnostic memory [--case <text>]`, as administrator (RF-ACT-07). It tests the RAM outside the operating system, so the machine restarts and cannot be used while it runs.

- **Only with a reason:** symptoms or an open support case. Symptoms are a RAM value in Warning or Critical (blue screens, WHEA 47, EDAC errors, missing modules or a test with errors) and serious CPU errors (WHEA 18 or an uncorrected Machine Check). They are read from the service, through the same channel as the app. If the service does not respond, `--case` is required.
- **Support case:** up to 64 characters, without line breaks, for example `--case INC-2026-0042`. It is recorded in the log.
- **Authorization:** like the other tests, with `"allowed": ["memory.offline"]` and the «sí» confirmation. **It is never scheduled.**
- **Windows:** opens the Windows Memory Diagnostic, which asks whether to restart now or at the next boot. Atalaya reads the result afterwards, as usual.
- **Linux:** restarts nothing. It explains how to boot Memtest86+ from the boot menu and how to record the result with `sudo atalaya --memory-test`.
- **Log:** `StartedOffline`, with the symptoms or the case. Atalaya does not see the end of the diagnostic.

### GPU diagnostic with DCGM (Linux only)

For NVIDIA data center GPUs, with [DCGM](https://docs.nvidia.com/datacenter/dcgm/latest/user-guide/dcgm-diagnostics.html) installed (`/usr/bin/dcgmi`) and its `nv-hostengine` service running (RF-ACT-06). Atalaya does not install DCGM. On GeForce GPUs, DCGM has limited features.

| Test | What it does | Duration, according to NVIDIA |
|---|---|---|
| `gpu.dcgm.1` | Quick: software, driver and configuration | A few seconds |
| `gpu.dcgm.2` | Medium: also short PCIe, memory and compute tests | About 2 minutes |
| `gpu.dcgm.3` | Long: also memory, compute and power stress tests | About 15 minutes |

- **Usage:** `sudo atalaya --run-test gpu.dcgm.2 [GPU]`, where `GPU` is its number (0, 1…). Without a number, all are tested. It runs `dcgmi diag -r <level> -j`. **It is never scheduled**, and it must be allowed in `allowed`.
- **Levels 2 and 3:** take over the whole GPU. They only start if NVML confirms the GPU has no compute or graphics processes. If it has some, or this cannot be checked, they are rejected (`Rejected`).
- **Result:** `Failed` if any DCGM test fails, with its name. Tests with warnings or skipped are noted. If `dcgmi` is missing, does not respond or its result cannot be understood, it is `Error`, never `Passed`. Only the test names are stored: DCGM's messages may include serial numbers.
- **Cancel:** Ctrl+C or `--cancel-test gpu.dcgm.2` stop the diagnostic in `nv-hostengine`, as `dcgmi` does.

## Security and privacy

- **Read-only:** the app cannot send commands to the service or the hardware. Before accepting the data, it checks that the channel belongs to the service's account.
- **Least privilege:** the app and the main service run without administrator rights. In tests with two SATA SSDs, `smartctl` only read all the data as administrator. That is why a small, separate reader uses its own account in the Administrators group. It receives no commands, does not use the network and only runs `smartctl` with fixed commands.
- **No open ports:** it uses a local channel protected with Windows permissions.
- **Protected files:** a standard user cannot open the configuration, history, logs or SMART reports.
- **Visible identifiers:** users signed in to the machine can receive the service's summary, which includes hardware identifiers, such as serial numbers.
- **No drivers, its own or third-party:** WinRing0 is forbidden.
- **Local data:** by default, Atalaya sends no data to other machines. The history and logs include hardware identifiers, but no personal data, file contents or memory dumps.
- **Active tests:** their log stores the name of the system account that requested each one, because RF-ACT-08 requires it. It does not leave the machine.
- **Central console (optional):** if configured, the machine's state, **with its hardware identifiers and firmware**, is sent to the organization's console, encrypted with TLS and with the machine's token. The machine's name and the user's are not sent. See [Central console](#central-console-in-development).

To report a vulnerability, see [SECURITY.md](SECURITY.md). Before sharing logs, screenshots or `smartctl` output, **remove serial numbers, WWN, UUID, GUID, MAC addresses and user names**.

## Limitations

Atalaya can reduce surprises, but **it cannot predict every failure**. OK is not a guarantee: keep backups and use redundancy where needed.

- **SMART:** it is a statistical signal. According to studies by [Google](https://www.usenix.org/legacy/events/fast07/tech/full_papers/pinheiro/pinheiro_html/index.html) and [Backblaze](https://www.backblaze.com/blog/what-smart-stats-indicate-hard-drive-failures/), a significant share of disk failures happens without prior warning: between 23 % and over 50 %, depending on the study.
- **SMART attributes 187 and 188:** reported almost only by Seagate disks.
- **NVMe `percentage_used`:** a manufacturer estimate. Going over 100 % does not imply an imminent failure.
- **macOS:** the plans rely on community tools, not Apple documentation.

Also, in this Windows version:

- The CPU temperature is not shown. Only the speed limits the firmware reports to Windows are flagged (event 37 of `Kernel-Processor-Power`, [KB 4043839](https://support.microsoft.com/help/4043839)): **Warning** with 3 or more episodes in 1 hour (`cpu.firmware_limit.count_1h`), for `alertWindowDays` days. Events arriving less than 60 s apart, one per logical processor, count as one episode. The event does not say whether it was due to heat, power or configuration, such as a power plan that does not use 100 % of the processor. If the processor slows itself down, for example on reaching its maximum temperature, Windows may not record it, so throttling remains "no reader". Earlier configurations without this limit use 3.
- Motherboard fans, voltages and temperatures are not read. Some motherboards only offer them through direct hardware access (for example, ASUS's `ASUSHW` WMI class), which Atalaya does not use because it requires writing to the chip's registers.
- There is only a reader for NVIDIA GPUs.
- WHEA 18 and 19 errors appear under the CPU because the processor reports them, although the cause may be another component.
- For the SMART attributes it monitors, Atalaya only accepts known names and values it can check. Values that combine three counters are only accepted in attributes 5 and 188, if `smartctl`'s number and text match. The rest show Unknown, unless it is confirmed that the disk does not use the attribute.
- On NVIDIA Ada or later GPUs, temperature limits may stop being available. NVIDIA recommends another function to read them, which Atalaya does not include yet.
- The app must stay in the tray to show notifications.

## Troubleshooting

| Problem | What to do |
|---|---|
| `dotnet` is not recognized | Install the .NET 10 SDK and open a new terminal |
| `dotnet --list-sdks` shows no version 10 | Install the **SDK**, not just the runtime |
| Windows shows error `0x800711C7` | An application control policy, such as Smart App Control, blocked a file. Atalaya's files are not signed yet. Ask whoever manages the computer and **do not turn the protection off just to try Atalaya** |
| The app shows "No hay datos recientes" (no recent data) | Run `Get-Service Atalaya*`. The four services should show `Running`. If not, check the **Application** log in Event Viewer |
| Disks show Unknown | Select **Discos** (Disks) in the app to see the reason. The second report may be missing, a disk may be in standby, or `smartctl` may be missing or unprotected |
| RAM shows Unknown | Select **RAM** to see the reason. If a valid test is missing, save your work and open `mdsched.exe`, which restarts the computer |
| RAM shows Warning because of blue screens | That does not prove the RAM is failing. Run a memory test and check the drivers too |
| The installer says `Atalaya.new` or `Atalaya.old` exists | A previous installation was interrupted. **Do not delete those folders without reviewing them**: `Atalaya.old` may contain the last working version |
| The installer rejects `C:\ProgramData\Atalaya` | That folder or one of its subfolders is not normal or belongs to another account. Find out who created it before continuing |

## Roadmap

1. Shared core and Windows (**testing**)
2. Linux (**in development**)
3. macOS
4. Servers with a BMC and a central console (**in development**)
5. Active tests, always with authorization and the option to cancel them (**in development**)

The files still need to be signed. Until then, downloadable versions are pre-releases and Windows shows the SmartScreen warning.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Reports from other hardware are especially welcome: NVMe, HDD, laptops, ECC RAM and Linux.

## License

Atalaya is distributed under the [MIT license](LICENSE).
